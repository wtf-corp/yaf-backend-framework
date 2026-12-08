using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;

namespace YAF.Persistence.EfCore.Protection;

// 05 §6 (Per-subject keys); 09 §6 (key wrapping); plan 0023, T24 and Q7. The data key of a data subject in a tenant: 32 random bytes, stored
// in yaf_subject_keys wrapped by the key ring's encryption purpose, with the associated data "subject-key" ‖ key id ‖ tenant id (the ids as
// 16 bytes each in RFC 9562 order), so a wrapped key copied to another row or tenant does not unwrap. The keys of a batch are read in one
// query; the missing ones are inserted with one statement in the context's transaction and read again, so a rolled-back save leaves no key
// and a key inserted concurrently by another save wins. A key that does not unwrap throws (fail closed). Neither a key nor a wrapped key is
// logged. Registered scoped for a context that implements ISubjectKeysDbContext, as the key ring is.
// T25 and Q1: a key read from the table is kept in the instance's SubjectKeyCache, and a cached key is used without a query; a key this store
// created is not cached, since its transaction may still roll back. DestroyAsync evicts the key here at once; other instances stop using it
// when their entry expires.
// T33: re-encryption re-wraps the keys not under the current encryption key, in batches by id, each in a transaction of its own: a key is
// unwrapped and wrapped again with the same bytes and associated data, so the values under it stay readable, and written with a guarded
// update that changes it only while it still holds the wrapped key read and is not destroyed. A destroyed key is never read or unwrapped.
internal sealed class SubjectKeyStore<TContext>(
    TContext context, IKeyRing keyRing, SubjectKeyCache<TContext> cache, ISecurityEventRecorder recorder, TimeProvider timeProvider)
    : ISubjectKeys
    where TContext : YafDbContext
{
    private const int KeyBytes = 32;
    private const int RewrapBatchSize = 500;
    private static readonly byte[] s_associatedDataPrefix = Encoding.UTF8.GetBytes("subject-key");
    private readonly HashSet<DataSubjectId> _created = [];

    // Gets the data key of each subject in the tenant, creating the missing ones in the context's current transaction, for a write. A command
    // outside a transaction is read-only, so creating a key without one fails. Plan 0025, T4: when it throws, the keys gathered before are
    // zeroed, as UnwrapLiveAsync does.
    public async Task<IReadOnlyDictionary<DataSubjectId, SubjectKey>> ResolveAsync(
        TenantId tenant, IReadOnlyCollection<DataSubjectId> subjects, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        var keys = new Dictionary<DataSubjectId, SubjectKey>();
        var resolved = false;
        try
        {
            await GatherAsync(tenant, subjects, keys, ct).ConfigureAwait(false);
            resolved = true;
            return keys;
        }
        finally
        {
            if (!resolved)
            {
                foreach (var key in keys.Values)
                {
                    CryptographicOperations.ZeroMemory(key.Key);
                }
            }
        }
    }

    // Gathers the subjects' keys into keys: from the cache, from the table, and created for the missing ones.
    private async Task GatherAsync(
        TenantId tenant, IReadOnlyCollection<DataSubjectId> subjects, Dictionary<DataSubjectId, SubjectKey> keys, CancellationToken ct)
    {
        foreach (var subject in subjects.Distinct())
        {
            if (cache.TryGet(tenant, subject, out var cached))
            {
                keys[subject] = cached;
            }
        }

        var ids = subjects.Where(subject => !keys.ContainsKey(subject)).Select(subject => subject.Value).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        foreach (var (subject, key) in Unwrap(await ReadAsync(tenant, ids, ct).ConfigureAwait(false), tenant, keys))
        {
            if (!_created.Contains(subject))
            {
                cache.Add(tenant, subject, key with { Key = (byte[])key.Key.Clone() });
            }
        }

        var missing = ids.Where(id => !keys.ContainsKey(DataSubjectId.From(id))).ToArray();
        if (missing.Length > 0)
        {
            await InsertAsync(tenant, missing, ct).ConfigureAwait(false);
            _created.UnionWith(missing.Select(DataSubjectId.From));
            Unwrap(await ReadAsync(tenant, missing, ct).ConfigureAwait(false), tenant, keys);
        }
    }

    // Plan 0024, T9: unwraps the live keys of the tenant with the ids, by id, for a read. It never inserts: an id that is not a live key, also
    // one destroyed since the caller looked it up, is not in the result. A key read is cached as ResolveAsync caches it. When an unwrap
    // throws, the keys unwrapped before it are zeroed.
    public async Task<IReadOnlyDictionary<Guid, SubjectKey>> UnwrapLiveAsync(TenantId tenant, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Guid[] keyIds = [.. ids.Distinct()];
        var rows = await context.Set<SubjectKeyRow>()
            .AsNoTracking()
            .Where(row => row.TenantId == tenant.Value && keyIds.Contains(row.Id) && row.DestroyedAt == null)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var keys = new Dictionary<Guid, SubjectKey>();
        var unwrapped = false;
        try
        {
            foreach (var row in rows)
            {
                var key = new SubjectKey(row.Id, keyRing.Unprotect(KeyPurposes.Encryption, row.WrappedKey, AssociatedData(row.Id, tenant)));
                keys[row.Id] = key;
                if (!_created.Contains(DataSubjectId.From(row.SubjectId)))
                {
                    cache.Add(tenant, DataSubjectId.From(row.SubjectId), key with { Key = (byte[])key.Key.Clone() });
                }
            }

            unwrapped = true;
            return keys;
        }
        finally
        {
            if (!unwrapped)
            {
                foreach (var key in keys.Values)
                {
                    CryptographicOperations.ZeroMemory(key.Key);
                }
            }
        }
    }

    // Destroys the subject's key in the execution context's tenant, in the context's current transaction if it has one.
    public async Task DestroyAsync(DataSubjectId subject, CancellationToken ct)
    {
        var tenant = context.CurrentTenantId is { } id
            ? TenantId.From(id)
            : throw new InvalidOperationException("A subject key cannot be destroyed: the execution context has no tenant.");
        var now = timeProvider.GetUtcNow();
        await context.Set<SubjectKeyRow>()
            .Where(row => row.TenantId == tenant.Value && row.SubjectId == subject.Value && row.DestroyedAt == null)
            .ExecuteUpdateAsync(row => row.SetProperty(r => r.DestroyedAt, now).SetProperty(r => r.WrappedKey, string.Empty), ct)
            .ConfigureAwait(false);
        cache.Evict(tenant, subject);
        recorder.Record(new SecurityEvent
        {
            Type = SecurityEventTypes.CryptoSubjectKeyDestroyed,
            Severity = SecurityEventSeverity.Information,
            Outcome = SecurityEventOutcome.Success,
            Tenant = tenant,
            Resource = typeof(TContext).Name,
        });
    }

    // Re-wraps every key of the tenants the query filter lets through that is not under the current encryption key.
    public async Task RewrapAsync(CancellationToken ct)
    {
        var strategy = context.Database.CreateExecutionStrategy();
        for (var after = Guid.Empty; ;)
        {
            var (read, last) = await strategy.ExecuteAsync(
                after, async (_, from, token) => await RewrapBatchAsync(from, token).ConfigureAwait(false), null, ct).ConfigureAwait(false);
            if (read < RewrapBatchSize)
            {
                return;
            }

            after = last;
        }
    }

    // Counts the keys not under the current encryption key.
    public Task<int> CountNotRewrappedAsync(CancellationToken ct) => NotRewrapped().CountAsync(ct);

    // Re-wraps the next batch of keys after the id, in a transaction of its own; returns the number of keys read and the last id.
    private async Task<(int Read, Guid Last)> RewrapBatchAsync(Guid after, CancellationToken ct)
    {
        var transaction = await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var rows = await NotRewrapped().Where(row => row.Id > after).OrderBy(row => row.Id).Take(RewrapBatchSize).ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (var row in rows)
            {
                var associatedData = AssociatedData(row.Id, TenantId.From(row.TenantId));
                var key = keyRing.Unprotect(KeyPurposes.Encryption, row.WrappedKey, associatedData);
                string wrapped;
                try
                {
                    wrapped = keyRing.Protect(KeyPurposes.Encryption, key, associatedData);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                }

                await context.Set<SubjectKeyRow>()
                    .Where(current => current.Id == row.Id && current.WrappedKey == row.WrappedKey && current.DestroyedAt == null)
                    .ExecuteUpdateAsync(current => current.SetProperty(r => r.WrappedKey, wrapped), ct)
                    .ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return (rows.Count, rows.Count > 0 ? rows[^1].Id : after);
        }
    }

    private IQueryable<SubjectKeyRow> NotRewrapped()
    {
        var current = "yaf1:" + keyRing.CurrentKeyId(KeyPurposes.Encryption) + ":";
        return context.Set<SubjectKeyRow>().AsNoTracking().Where(row => row.DestroyedAt == null && !row.WrappedKey.StartsWith(current));
    }

    private Task<List<SubjectKeyRow>> ReadAsync(TenantId tenant, Guid[] subjects, CancellationToken ct)
        => context.Set<SubjectKeyRow>()
            .AsNoTracking()
            .Where(row => row.TenantId == tenant.Value && subjects.Contains(row.SubjectId) && row.DestroyedAt == null)
            .ToListAsync(ct);

    // One statement for every missing subject; a subject whose key another transaction inserted meanwhile keeps that key.
    private async Task InsertAsync(TenantId tenant, Guid[] subjects, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var ids = new Guid[subjects.Length];
        var wrapped = new string[subjects.Length];
        var key = new byte[KeyBytes];
        try
        {
            for (var i = 0; i < subjects.Length; i++)
            {
                ids[i] = Guid.CreateVersion7(now);
                RandomNumberGenerator.Fill(key);
                wrapped[i] = keyRing.Protect(KeyPurposes.Encryption, key, AssociatedData(ids[i], tenant));
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var entityType = context.Model.FindEntityType(typeof(SubjectKeyRow))!;
        var table = context.GetService<ISqlGenerationHelper>().DelimitIdentifier(entityType.GetTableName()!, entityType.GetSchema());
        var sql = "INSERT INTO " + table + " (id, tenant_id, subject_id, wrapped_key, created_at) "
            + "SELECT k.id, {0}, k.subject_id, k.wrapped_key, {1} FROM unnest({2}, {3}, {4}) AS k(id, subject_id, wrapped_key) "
            + "ON CONFLICT (tenant_id, subject_id) WHERE destroyed_at IS NULL DO NOTHING";
        await context.Database.ExecuteSqlRawAsync(sql, [tenant.Value, now, ids, subjects, wrapped], ct).ConfigureAwait(false);
    }

    // Unwraps the rows' keys into keys; returns them by subject.
    private List<(DataSubjectId Subject, SubjectKey Key)> Unwrap(
        List<SubjectKeyRow> rows, TenantId tenant, Dictionary<DataSubjectId, SubjectKey> keys)
    {
        List<(DataSubjectId, SubjectKey)> unwrapped = [];
        foreach (var row in rows)
        {
            var key = new SubjectKey(row.Id, keyRing.Unprotect(KeyPurposes.Encryption, row.WrappedKey, AssociatedData(row.Id, tenant)));
            keys[DataSubjectId.From(row.SubjectId)] = key;
            unwrapped.Add((DataSubjectId.From(row.SubjectId), key));
        }

        return unwrapped;
    }

    private static byte[] AssociatedData(Guid id, TenantId tenant)
    {
        var data = new byte[s_associatedDataPrefix.Length + 32];
        s_associatedDataPrefix.CopyTo(data, 0);
        id.TryWriteBytes(data.AsSpan(s_associatedDataPrefix.Length, 16), bigEndian: true, out _);
        tenant.Value.TryWriteBytes(data.AsSpan(s_associatedDataPrefix.Length + 16, 16), bigEndian: true, out _);
        return data;
    }
}

// A subject's data key: its id, which a value encrypted with it names as s.<id>, and the 32 clear bytes.
internal sealed record SubjectKey(Guid Id, byte[] Key);
