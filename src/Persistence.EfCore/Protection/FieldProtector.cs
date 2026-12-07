using System.Security.Cryptography;
using System.Text;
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
internal sealed class FieldProtector<TContext>(
    IKeyRing keyRing, ICryptoSuite cryptoSuite, ILookupHasher lookupHasher, SubjectKeyStore<TContext>? subjectKeys = null) : IFieldProtector
    where TContext : YafDbContext
{
    public async Task ProtectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var keys = await ResolveSubjectKeysAsync(rows, ct).ConfigureAwait(false);
        try
        {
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

    // T27 adds reading; until then nothing reads protected values through this protector, and asking it to fails closed.
    public Task UnprotectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct)
        => throw new NotSupportedException("Unprotecting is not supported yet.");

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

    private string SealWithSubjectKey(SubjectKey key, byte[] clear, byte[] associatedData)
        => cryptoSuite.Seal(key.Key, "s." + key.Id.ToString("N"), clear, associatedData);

    // The subject keys of every field the batch will seal with one, in one lookup per tenant.
    private async Task<Dictionary<TenantId, IReadOnlyDictionary<DataSubjectId, SubjectKey>>> ResolveSubjectKeysAsync(
        IReadOnlyList<ProtectedRow> rows, CancellationToken ct)
    {
        var keys = new Dictionary<TenantId, IReadOnlyDictionary<DataSubjectId, SubjectKey>>();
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

        return keys;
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
