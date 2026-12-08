using System.Diagnostics.Metrics;
using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Cryptography;
using YAF.Persistence.EfCore.Tenancy;

namespace YAF.Persistence.EfCore.Protection;

// 05 §6 (Rotation, clear text before classification); ADR-0011; plan 0023, T32 and Q2. A pass runs in a scope of its own as the system
// principal, in one standing cross-tenant elevation (reason re-encryption), over every entity type of the context whose data class has
// protected fields, in batches of 500 by id. A value needs rewriting when it was stored before its member was protected (no yaf1: prefix),
// when its ring key is not the current encryption key, or when its lookup hash is missing or not under the current lookup key; a value under
// a subject key is left to the re-wrapping of the subject keys (T33), which follows in the same elevation and whose keys not yet re-wrapped
// count as left. The rows of a batch that need it are unprotected and protected again by the field protector, with the fields that need no
// rewriting given as their originals, so only the others get new text. Each changed row
// is written with a guarded update in the batch's transaction, which changes it only while it still holds the text the pass read, so a
// concurrent write wins. A value under a destroyed subject key reads as erased and keeps its text; its lookup hash is cleared. The pass
// ends with the count of what is left, in the same elevation. Neither values nor keys are logged. Registered as a singleton that takes no
// scoped service.
//
// Reporting (12 §5, §6; 09 §8; T34). Every pass reports what it leaves by purpose: a value not encrypted under the current encryption key
// and a subject key not wrapped under it count for encryption, a hash not under the current lookup key for lookup. Each goes to the gauge
// yaf.crypto.reencrypt.remaining{purpose} and to log event 2009, and the total is kept for the readiness check. A pass that rewrote at least
// one value of a purpose and leaves none records crypto.key_rotated for it: the old key of that ring may then be removed. Soft-
// deleted rows are visited and counted too.
//
// The rows of a shared class that declares protected data have no tenant: they are read and rewritten with the empty tenant id, as the
// repository writes them (05 §6; plan 0024, T30).
internal sealed partial class ReEncryption<TContext>(IServiceScopeFactory scopes, IMeterFactory meterFactory, ILogger<ReEncryption<TContext>> logger)
    : IReEncryption
    where TContext : YafDbContext
{
    private const int BatchSize = 500;
    private const string Origin = "re-encryption";
    private const string Prefix = "yaf1:";
    private const string SubjectKeyIdPrefix = "s.";

    private static readonly MethodInfo s_load =
        typeof(ReEncryption<TContext>).GetMethod(nameof(LoadAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly Gauge<long> _remaining = meterFactory
        .Create(new MeterOptions(TelemetryCatalog.InfrastructureSource)
        {
            Version = typeof(IKeyRing).Assembly.GetName().Version?.ToString(),
            TelemetrySchemaUrl = TelemetryCatalog.SchemaUrl,
        })
        .CreateGauge<long>(TelemetryCatalog.CryptoReEncryptRemainingMetric, description: "Protected values not under the current key, by purpose.");

    private long _lastRemaining;

    // The total the last pass of this instance left; zero before the first.
    public long LastRemaining() => Interlocked.Read(ref _lastRemaining);

    public Task<long> RunAsync(CancellationToken ct) => PassAsync(rewrite: true, ct);

    public Task<long> CountRemainingAsync(CancellationToken ct) => PassAsync(rewrite: false, ct);

    private async Task<long> PassAsync(bool rewrite, CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            var seed = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
            using (services.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
            {
                var elevation = await services.GetRequiredService<ITenantElevation>().CrossTenantAsync(Origin, ct).ConfigureAwait(false);
                await using (elevation.ConfigureAwait(false))
                {
                    var pass = new Pass(
                        services.GetRequiredService<TContext>(),
                        services.GetRequiredService<IFieldProtector>(),
                        services.GetRequiredService<IKeyRing>(),
                        services.GetRequiredService<ICryptoSuite>());
                    var subjectKeys = services.GetService<SubjectKeyStore<TContext>>();
                    var entityTypes = pass.Db.Model.GetEntityTypes()
                        .Where(entityType => typeof(IProtectedData).IsAssignableFrom(entityType.ClrType) && entityType.GetTableName() is not null)
                        .OrderBy(entityType => entityType.Name, StringComparer.Ordinal)
                        .ToList();
                    var notRewrapped = 0L;
                    if (rewrite)
                    {
                        foreach (var entityType in entityTypes)
                        {
                            await pass.RewriteAsync(entityType, ct).ConfigureAwait(false);
                        }

                        if (subjectKeys is not null)
                        {
                            notRewrapped = await subjectKeys.CountNotRewrappedAsync(ct).ConfigureAwait(false);
                            await subjectKeys.RewrapAsync(ct).ConfigureAwait(false);
                        }
                    }

                    long left = subjectKeys is null ? 0 : await subjectKeys.CountNotRewrappedAsync(ct).ConfigureAwait(false);
                    var remaining = new Tally(left, 0, left);
                    foreach (var entityType in entityTypes)
                    {
                        remaining += await pass.CountAsync(entityType, ct).ConfigureAwait(false);
                    }

                    var rewritten = pass.Rewritten + new Tally(Math.Max(0, notRewrapped - left), 0, 0);
                    Report(remaining, rewritten, services.GetRequiredService<ISecurityEventRecorder>());
                    return remaining.Total;
                }
            }
        }
    }

    private void Report(Tally remaining, Tally rewritten, ISecurityEventRecorder recorder)
    {
        foreach (var (purpose, left, done) in new[]
        {
            (KeyPurposes.Encryption, remaining.Encryption, rewritten.Encryption),
            (KeyPurposes.Lookup, remaining.Lookup, rewritten.Lookup),
        })
        {
            _remaining.Record(left, new KeyValuePair<string, object?>("purpose", purpose));
            Log.Remaining(logger, typeof(TContext).Name, purpose, left);
            if (done > 0 && left == 0)
            {
                recorder.Record(new SecurityEvent
                {
                    Type = SecurityEventTypes.CryptoKeyRotated,
                    Severity = SecurityEventSeverity.Information,
                    Outcome = SecurityEventOutcome.Success,
                    Resource = purpose,
                    Reason = $"Every value of {typeof(TContext).Name} is under the current {purpose} key; the older keys of the ring may be removed.",
                });
            }
        }

        Interlocked.Exchange(ref _lastRemaining, remaining.Total);
    }

    // The rows of a batch of the entity type, ordered by id, tracked or not, soft-deleted ones included, so that an old key can be removed;
    // the tenant filter applies, open in the elevation.
    private static async Task<IReadOnlyList<IProtectedData>> LoadAsync<TData>(
        TContext db, string key, int offset, bool tracked, CancellationToken ct)
        where TData : class, IProtectedData
    {
        var rows = db.Set<TData>().IncludingSoftDeleted();
        var query = tracked ? rows.AsTracking() : rows.AsNoTracking();
        return await query.OrderBy(data => EF.Property<Guid>(data, key)).Skip(offset).Take(BatchSize).ToListAsync(ct).ConfigureAwait(false);
    }

    private sealed class Pass(TContext db, IFieldProtector protector, IKeyRing keyRing, ICryptoSuite cryptoSuite)
    {
        private readonly string _encryptionKey = keyRing.CurrentKeyId(KeyPurposes.Encryption);
        private readonly string _lookupKey = keyRing.CurrentKeyId(KeyPurposes.Lookup) + ":";

        public TContext Db => db;

        // The values this pass rewrote, by purpose.
        public Tally Rewritten { get; private set; }

        public async Task RewriteAsync(IEntityType entityType, CancellationToken ct)
        {
            var strategy = db.Database.CreateExecutionStrategy();
            for (var offset = 0; ; offset += BatchSize)
            {
                var read = await strategy.ExecuteAsync(
                    (EntityType: entityType, Offset: offset),
                    async (_, batch, token) => await RewriteBatchAsync(batch.EntityType, batch.Offset, token).ConfigureAwait(false),
                    null,
                    ct).ConfigureAwait(false);
                if (read < BatchSize)
                {
                    return;
                }
            }
        }

        public async Task<Tally> CountAsync(IEntityType entityType, CancellationToken ct)
        {
            var count = default(Tally);
            for (var offset = 0; ; offset += BatchSize)
            {
                var rows = await LoadBatchAsync(entityType, offset, tracked: false, ct).ConfigureAwait(false);
                count = rows.Aggregate(count, (sum, data) => sum + TallyOf(data, Enumerable.Range(0, data.ProtectedFields.Count)));
                if (rows.Count < BatchSize)
                {
                    return count;
                }
            }
        }

        // Rewrites the rows of one batch that need it, in a transaction of its own; returns the number of rows read.
        private async Task<int> RewriteBatchAsync(IEntityType entityType, int offset, CancellationToken ct)
        {
            db.ChangeTracker.Clear();
            var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var rows = await LoadBatchAsync(entityType, offset, tracked: true, ct).ConfigureAwait(false);
                var pending = rows
                    .Select(data => (Data: data, Fields: Enumerable.Range(0, data.ProtectedFields.Count).Where(field => NeedsRewriting(data, field)).ToHashSet()))
                    .Where(row => row.Fields.Count > 0)
                    .ToList();

                // Tallied before the protector rewrites the rows' text and hashes, after which no field of them is pending any more.
                var tallies = pending.ToDictionary(row => (object)row.Data, row => TallyOf(row.Data, row.Fields), ReferenceEqualityComparer.Instance);
                if (pending.Count > 0)
                {
                    List<ProtectedRow> unprotect = [.. pending.Select(row => new ProtectedRow(row.Data, TenantOf(row.Data)))];
                    await protector.UnprotectAsync(unprotect, ct).ConfigureAwait(false);
                    foreach (var (data, field) in pending.SelectMany(row => row.Fields.Select(field => (row.Data, field))).Where(Erased).ToList())
                    {
                        data.SetHash(field, null);
                    }

                    await protector.ProtectAsync([.. unprotect.Zip(pending, (row, item) => row with { Originals = Originals(item.Data, item.Fields) })], ct)
                        .ConfigureAwait(false);
                    db.ChangeTracker.DetectChanges();
                    var written = default(Tally);
                    foreach (var entry in db.ChangeTracker.Entries().Where(entry => entry.State == EntityState.Modified).ToList())
                    {
                        if (await UpdateIfUnchangedAsync(entry, ct).ConfigureAwait(false) > 0
                            && tallies.TryGetValue(entry.Entity, out var tally))
                        {
                            written += tally;
                        }
                    }

                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    Rewritten += written;
                }
                else
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }

                db.ChangeTracker.Clear();
                return rows.Count;
            }
        }

        // Writes the modified columns of the row only while each still holds the text the pass read; returns the number of rows written.
        private async Task<int> UpdateIfUnchangedAsync(EntityEntry entry, CancellationToken ct)
        {
            var entityType = entry.Metadata;
            var table = StoreObjectIdentifier.Table(entityType.GetTableName()!, entityType.GetSchema());
            var helper = db.GetService<ISqlGenerationHelper>();
            var key = entry.Property(entityType.FindPrimaryKey()!.Properties[0].Name);
            List<object> parameters = [];
            var set = new StringBuilder();
            var where = new StringBuilder().Append(helper.DelimitIdentifier(key.Metadata.GetColumnName(table)!)).Append(" = {0}");
            parameters.Add(key.CurrentValue!);
            foreach (var property in entry.Properties.Where(property => property.IsModified))
            {
                var column = helper.DelimitIdentifier(property.Metadata.GetColumnName(table)!);
                set.Append(set.Length == 0 ? string.Empty : ", ").Append(column).Append(" = {").Append(parameters.Count).Append('}');
                parameters.Add(property.CurrentValue!);
                if (property.OriginalValue is null)
                {
                    where.Append(" AND ").Append(column).Append(" IS NULL");
                }
                else
                {
                    where.Append(" AND ").Append(column).Append(" = {").Append(parameters.Count).Append('}');
                    parameters.Add(property.OriginalValue);
                }
            }

            var sql = "UPDATE " + helper.DelimitIdentifier(table.Name, table.Schema) + " SET " + set + " WHERE " + where;
            return await db.Database.ExecuteSqlRawAsync(sql, parameters, ct).ConfigureAwait(false);
        }

        private Task<IReadOnlyList<IProtectedData>> LoadBatchAsync(IEntityType entityType, int offset, bool tracked, CancellationToken ct)
            => (Task<IReadOnlyList<IProtectedData>>)s_load.MakeGenericMethod(entityType.ClrType)
                .Invoke(null, [db, entityType.FindPrimaryKey()!.Properties[0].Name, offset, tracked, ct])!;

        private TenantId TenantOf(IProtectedData data) => data.GetType().GetCustomAttribute<SharedAcrossTenantsAttribute>() is { ProtectedData: true }
            ? TenantId.From(Guid.Empty)
            : TenantId.From((Guid)db.Entry(data).Property(TenantFilters.TenantId).CurrentValue!);

        // The clear value of each field that needs no rewriting, so the protector keeps its text; null for the others, which it protects
        // again. A field that read as erased has no clear value and keeps its text too.
        private static byte[]?[] Originals(IProtectedData data, HashSet<int> fields)
            => [.. Enumerable.Range(0, data.ProtectedFields.Count).Select(field => fields.Contains(field) ? null : data.GetClear(field))];

        private bool NeedsRewriting(IProtectedData data, int field) => Pending(data, field) is (true, _) or (_, true);

        // The fields of the row that need rewriting, by purpose; a field that needs both counts once in the total.
        private Tally TallyOf(IProtectedData data, IEnumerable<int> fields) => fields
            .Select(field => Pending(data, field))
            .Aggregate(default(Tally), (sum, pending) => sum + new Tally(
                pending.Encryption ? 1 : 0, pending.Lookup ? 1 : 0, pending.Encryption || pending.Lookup ? 1 : 0));

        // Whether the stored value is not encrypted under the current encryption key (a value stored in clear counts here), and whether its
        // hash is not under the current lookup key.
        private (bool Encryption, bool Lookup) Pending(IProtectedData data, int field)
        {
            if (data.GetStored(field) is not { } stored)
            {
                return (false, false);
            }

            if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return (true, false);
            }

            var keyId = cryptoSuite.KeyIdOf(stored);
            var underSubjectKey = keyId.StartsWith(SubjectKeyIdPrefix, StringComparison.Ordinal);

            // A value under a subject key without a hash read as erased, and its hash was cleared.
            var hash = data.GetHash(field);
            return (
                !underSubjectKey && keyId != _encryptionKey,
                data.ProtectedFields[field].Searchable && (hash is null ? !underSubjectKey : !hash.StartsWith(_lookupKey, StringComparison.Ordinal)));
        }

        // A searchable field whose stored value read as erased: its hash, the lookup of erased data, is cleared, since it cannot be rewritten.
        private static bool Erased((IProtectedData Data, int Field) item)
            => item.Data.ProtectedFields[item.Field].Searchable && item.Data.GetStored(item.Field) is not null && item.Data.GetClear(item.Field) is null;
    }

    // Counts by purpose, and the total of distinct values.
    private readonly record struct Tally(long Encryption, long Lookup, long Total)
    {
        public static Tally operator +(Tally left, Tally right)
            => new(left.Encryption + right.Encryption, left.Lookup + right.Lookup, left.Total + right.Total);
    }

    // Log event 2009: what a pass left, by purpose; names and a count, never a value or a key.
    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.ReEncryptionRemaining, EventName = nameof(TelemetryCatalog.ReEncryptionRemaining), Level = LogLevel.Information,
            Message = "Re-encryption of {Context} leaves {Remaining} values not under the current {Purpose} key")]
        public static partial void Remaining(ILogger logger, string context, string purpose, long remaining);
    }
}
