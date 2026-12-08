using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Infrastructure.Cryptography;

namespace YAF.Persistence.EfCore.Protection;

// 05 §6; 09 §6; ADR-0011; plan 0023, T26 and Q8. Protects a whole graph in one batch: collects the rows, resolves the subject keys of each
// tenant in one lookup, then encrypts each field. A KeyRing field is sealed under the current key of the encryption ring, a SubjectKey field
// with its row's subject key under the key id s.<subject key id>. The associated data is the UTF-8 field id, one zero byte, the row id and
// the tenant id as 16 bytes each in RFC 9562 order, so a value copied to another field, row or tenant does not open. A searchable field
// also gets its lookup hash. A field whose clear bytes equal its original keeps its stored text and hash, so the save records no change for
// it. Clear values and keys are never logged; the subject keys are zeroed once the batch is protected. Registered scoped, as the key ring
// is; the subject key store exists only for a context that implements ISubjectKeysDbContext.
// T27: unprotecting reads each value under the key its text names. A value without the yaf1: prefix was stored before its field was
// protected and is read as stored. A subject key is taken from the instance's cache when it is the one the value names; the others the batch
// names are looked up in one query per tenant, by id and also among the destroyed ones, and only the live ones are unwrapped, by id, so a
// read creates no key (plan 0024, T9). A value under a destroyed key, also one destroyed between the lookup and the unwrap, yields the
// member's default and marks its object erased; a value whose key the tenant does not have, whose subject key id is not in the format, or
// that does not open under its associated data, throws and records crypto.decrypt_failed (fail closed): its text is never returned in its
// place. The keys unwrapped are zeroed when the batch is read, also when it throws.
// Plan 0024, T30: a row of a shared class that declares protected data comes with the empty tenant id, which fills the tenant part of
// the associated data as it is (05 §6, as amended on 2026-12-08); crypto.decrypt_failed then names no tenant, so no event claims the
// all-zero tenant.
internal sealed class FieldProtector<TContext>(
    IKeyRing keyRing,
    ICryptoSuite cryptoSuite,
    ILookupHasher lookupHasher,
    TContext context,
    ISecurityEventRecorder recorder,
    SubjectKeyStore<TContext>? subjectKeys = null,
    SubjectKeyCache<TContext>? subjectKeyCache = null) : IFieldProtector
    where TContext : YafDbContext
{
    private const string Prefix = "yaf1:";
    private const string SubjectKeyIdPrefix = "s.";

    public async Task ProtectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var keys = new Dictionary<TenantId, IReadOnlyDictionary<DataSubjectId, SubjectKey>>();
        try
        {
            await ResolveSubjectKeysAsync(rows, keys, ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                Protect(row, keys);
            }
        }
        finally
        {
            foreach (var key in keys.Values.SelectMany(tenantKeys => tenantKeys.Values))
            {
                CryptographicOperations.ZeroMemory(key.Key);
            }
        }
    }

    public async Task UnprotectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var keys = new Dictionary<(TenantId, Guid), SubjectKey>();
        try
        {
            var destroyed = await ReadSubjectKeysAsync(rows, keys, ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                Unprotect(row, keys, destroyed);
            }
        }
        finally
        {
            foreach (var key in keys.Values)
            {
                CryptographicOperations.ZeroMemory(key.Key);
            }
        }
    }

    private void Protect(ProtectedRow row, Dictionary<TenantId, IReadOnlyDictionary<DataSubjectId, SubjectKey>> keys)
    {
        var data = row.Data;
        for (var field = 0; field < data.ProtectedFields.Count; field++)
        {
            var clear = data.GetClear(field);
            if (!Changed(row, field, clear))
            {
                continue;
            }

            var descriptor = data.ProtectedFields[field];
            if (clear is null)
            {
                data.SetStored(field, null);
            }
            else
            {
                var associatedData = AssociatedData(descriptor.FieldId, data.RowId, row.Tenant);
                data.SetStored(field, descriptor.Protection == FieldProtection.SubjectKey
                    ? SealWithSubjectKey(keys[row.Tenant][Subject(data)], clear, associatedData)
                    : keyRing.Protect(KeyPurposes.Encryption, clear, associatedData));
            }

            if (descriptor.Searchable)
            {
                data.SetHash(field, clear is null ? null : lookupHasher.Hash(Encoding.UTF8.GetString(clear)));
            }
        }
    }

    private void Unprotect(ProtectedRow row, Dictionary<(TenantId, Guid), SubjectKey> keys, HashSet<(TenantId, Guid)> destroyed)
    {
        var data = row.Data;
        for (var field = 0; field < data.ProtectedFields.Count; field++)
        {
            var stored = data.GetStored(field);
            if (stored is null || !stored.StartsWith(Prefix, StringComparison.Ordinal))
            {
                data.SetClear(field, stored is null ? null : Encoding.UTF8.GetBytes(stored));
                continue;
            }

            var fieldId = data.ProtectedFields[field].FieldId;
            var associatedData = AssociatedData(fieldId, data.RowId, row.Tenant);
            if (!NamesSubjectKey(stored, out var subjectKeyId))
            {
                data.SetClear(field, keyRing.Unprotect(KeyPurposes.Encryption, stored, associatedData));
            }
            else if (subjectKeyId is not { } keyId)
            {
                throw DecryptFailed(row.Tenant, fieldId, "The subject key id is not in the format.");
            }
            else if (keys.TryGetValue((row.Tenant, keyId), out var key))
            {
                data.SetClear(field, OpenWithSubjectKey(key, stored, associatedData, row.Tenant, fieldId));
            }
            else if (destroyed.Contains((row.Tenant, keyId)))
            {
                data.SetClear(field, null);
                data.MarkErased();
            }
            else
            {
                throw DecryptFailed(row.Tenant, fieldId, $"The subject key s.{keyId:N} is not a key of the tenant.");
            }
        }
    }

    private byte[] OpenWithSubjectKey(SubjectKey key, string stored, byte[] associatedData, TenantId tenant, string fieldId)
    {
        try
        {
            return cryptoSuite.Open(key.Key, stored, associatedData);
        }
        catch (CryptographicException)
        {
            throw DecryptFailed(tenant, fieldId, $"The value under the subject key s.{key.Id:N} did not authenticate.");
        }
    }

    private CryptographicException DecryptFailed(TenantId tenant, string fieldId, string reason)
    {
        recorder.Record(new SecurityEvent
        {
            Type = SecurityEventTypes.CryptoDecryptFailed,
            Severity = SecurityEventSeverity.Critical,
            Outcome = SecurityEventOutcome.Failure,
            Tenant = tenant.Value == Guid.Empty ? null : tenant,
            Resource = fieldId,
            Reason = reason,
        });
        return new CryptographicException($"A value of {fieldId} does not open. {reason}");
    }

    // Adds to keys the subject keys the stored values of the batch name, by tenant and key id, as they are gathered, so the caller zeroes them
    // also when this throws; returns the ids of the destroyed ones. A key the cache holds for the row's subject is used when it is the one
    // named; the others are looked up in one query per tenant, which also sees destroyed keys, and only the live ones are unwrapped, by id,
    // so no key is created (plan 0024, T9). A live key gone by the time it is unwrapped was destroyed meanwhile and counts as destroyed.
    private async Task<HashSet<(TenantId, Guid)>> ReadSubjectKeysAsync(
        IReadOnlyList<ProtectedRow> rows, Dictionary<(TenantId, Guid), SubjectKey> keys, CancellationToken ct)
    {
        var destroyed = new HashSet<(TenantId, Guid)>();
        var uncached = new List<(TenantId Tenant, Guid Id)>();
        foreach (var (tenant, subject, id) in rows.SelectMany(NamedSubjectKeys).Distinct())
        {
            if (keys.ContainsKey((tenant, id)))
            {
                continue;
            }

            if (CachedKey(tenant, subject, id) is { } cached)
            {
                keys[(tenant, id)] = cached;
            }
            else
            {
                uncached.Add((tenant, id));
            }
        }

        foreach (var tenant in uncached.Distinct().GroupBy(key => key.Tenant, key => key.Id))
        {
            var store = subjectKeys ?? throw new InvalidOperationException(
                $"{typeof(TContext).Name} has a value under a subject key but does not implement {nameof(ISubjectKeysDbContext)}.");
            var ids = tenant.ToArray();
            var found = await context.Set<SubjectKeyRow>()
                .AsNoTracking()
                .Where(row => row.TenantId == tenant.Key.Value && ids.Contains(row.Id))
                .Select(row => new { row.Id, Destroyed = row.DestroyedAt != null })
                .ToListAsync(ct)
                .ConfigureAwait(false);
            destroyed.UnionWith(found.Where(row => row.Destroyed).Select(row => (tenant.Key, row.Id)));
            Guid[] live = [.. found.Where(row => !row.Destroyed).Select(row => row.Id)];
            if (live.Length == 0)
            {
                continue;
            }

            var unwrapped = await store.UnwrapLiveAsync(tenant.Key, live, ct).ConfigureAwait(false);
            foreach (var key in unwrapped.Values)
            {
                keys[(tenant.Key, key.Id)] = key;
            }

            destroyed.UnionWith(live.Where(id => !unwrapped.ContainsKey(id)).Select(id => (tenant.Key, id)));
        }

        return destroyed;
    }

    // A copy of the subject's key from the cache when it is the key named; null otherwise.
    private SubjectKey? CachedKey(TenantId tenant, DataSubjectId? subject, Guid id)
    {
        if (subject is not { } dataSubject || subjectKeyCache is null || !subjectKeyCache.TryGet(tenant, dataSubject, out var key))
        {
            return null;
        }

        if (key.Id == id)
        {
            return key;
        }

        CryptographicOperations.ZeroMemory(key.Key);
        return null;
    }

    // The tenant, the data subject and the subject key id of each value of the row under a subject key.
    private IEnumerable<(TenantId Tenant, DataSubjectId? Subject, Guid Id)> NamedSubjectKeys(ProtectedRow row)
        => Enumerable.Range(0, row.Data.ProtectedFields.Count)
            .Select(field => row.Data.GetStored(field) is { } stored && stored.StartsWith(Prefix, StringComparison.Ordinal)
                && NamesSubjectKey(stored, out var id) ? id : null)
            .OfType<Guid>()
            .Select(id => (row.Tenant, row.Data.DataSubject, id));

    // Whether a stored value names a subject key, and its id: null when the id is not in the format, which Unprotect takes as a decrypt
    // failure (plan 0024, T9). A value under a ring key, or one not in the format, names none; the ring refuses the latter.
    private bool NamesSubjectKey(string stored, out Guid? id)
    {
        id = null;
        string keyId;
        try
        {
            keyId = cryptoSuite.KeyIdOf(stored);
        }
        catch (CryptographicException)
        {
            return false;
        }

        if (!keyId.StartsWith(SubjectKeyIdPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (Guid.TryParseExact(keyId.AsSpan(SubjectKeyIdPrefix.Length), "N", out var parsed))
        {
            id = parsed;
        }

        return true;
    }

    private string SealWithSubjectKey(SubjectKey key, byte[] clear, byte[] associatedData)
        => cryptoSuite.Seal(key.Key, SubjectKeyIdPrefix + key.Id.ToString("N"), clear, associatedData);

    // Adds to keys the subject keys of every field the batch will seal with one, in one lookup per tenant.
    private async Task ResolveSubjectKeysAsync(
        IReadOnlyList<ProtectedRow> rows, Dictionary<TenantId, IReadOnlyDictionary<DataSubjectId, SubjectKey>> keys, CancellationToken ct)
    {
        var subjectsByTenant = rows
            .Where(row => Enumerable.Range(0, row.Data.ProtectedFields.Count).Any(field =>
                row.Data.ProtectedFields[field].Protection == FieldProtection.SubjectKey
                && row.Data.GetClear(field) is { } clear
                && Changed(row, field, clear)))
            .GroupBy(row => row.Tenant, row => Subject(row.Data));
        foreach (var tenant in subjectsByTenant)
        {
            var store = subjectKeys ?? throw new InvalidOperationException(
                $"{typeof(TContext).Name} has a field protected with a subject key but does not implement {nameof(ISubjectKeysDbContext)}.");
            keys[tenant.Key] = await store.ResolveAsync(tenant.Key, [.. tenant.Distinct()], ct).ConfigureAwait(false);
        }
    }

    // Whether the field differs from its original; a row without originals is protected whole.
    private static bool Changed(ProtectedRow row, int field, byte[]? clear)
    {
        if (row.Originals is not { } originals)
        {
            return true;
        }

        var original = originals[field];
        return clear is null || original is null ? clear is not null || original is not null : !CryptographicOperations.FixedTimeEquals(clear, original);
    }

    private static DataSubjectId Subject(IProtectedData data) => data.DataSubject ?? throw new InvalidOperationException(
        $"{data.GetType().Name} has a field protected with a subject key but no data subject.");

    private static byte[] AssociatedData(string fieldId, Guid rowId, TenantId tenant)
    {
        var data = new byte[Encoding.UTF8.GetByteCount(fieldId) + 33];
        var length = Encoding.UTF8.GetBytes(fieldId, data);
        rowId.TryWriteBytes(data.AsSpan(length + 1, 16), bigEndian: true, out _);
        tenant.Value.TryWriteBytes(data.AsSpan(length + 17, 16), bigEndian: true, out _);
        return data;
    }
}
