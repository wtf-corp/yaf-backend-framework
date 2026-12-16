using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Processes;

namespace YAF.Persistence.EfCore.PostgreSql.Processes;

/// <summary>
/// The statements of <c>yaf_process_state</c> on PostgreSQL (<c>04</c> §9; ADR-0013; plan 0032, research §3), on the context's connection and
/// in its transaction. A process is created with <c>INSERT … ON CONFLICT DO NOTHING</c>: a second writer of the same key waits on the unique
/// index for the first one's transaction, and a conflict raises no error that would abort its own. It is read with
/// <c>SELECT … FOR UPDATE</c>, which waits for the row's lock and then reads what its holder committed, as the transaction is READ COMMITTED.
/// Registered by <c>AddYafPostgres</c> for a context that implements <see cref="IProcessDbContext"/>.
/// </summary>
/// <param name="db">The scope's unit-of-work context.</param>
internal sealed class ForUpdateProcessLocks(YafDbContext db) : IProcessStateLocks
{
    public async Task<bool> TryInsertAsync(ProcessStateRow row, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);

        // One statement, every value a parameter; only the table's name, from the model, is in the text.
        var sql = "INSERT INTO " + Table() + " (id, tenant_id, process_type, correlation_key, data, status, version, created_at, updated_at)"
            + " VALUES ({0}, {1}, {2}, {3}, CAST({4} AS jsonb), {5}, {6}, {7}, {8}) ON CONFLICT DO NOTHING";
        object[] parameters =
        [
            row.Id, row.TenantId, row.ProcessType, row.CorrelationKey, row.Data, row.Status, row.Version, row.CreatedAt, row.UpdatedAt,
        ];
        return await db.Database.ExecuteSqlRawAsync(sql, parameters, ct).ConfigureAwait(false) == 1;
    }

    public async Task<ProcessStateRow?> LockAsync(TenantId tenant, string type, string key, CancellationToken ct)
    {
        // The tenant is in the statement itself: the context's filter around it, like the policy, also admits the additional tenants and,
        // inside an elevation, every tenant.
        var sql = "SELECT * FROM " + Table() + " WHERE tenant_id = {0} AND process_type = {1} AND correlation_key = {2} FOR UPDATE";
        object[] parameters = [tenant.Value, type, key];
        return await db.Set<ProcessStateRow>().FromSqlRaw(sql, parameters).AsNoTracking().SingleOrDefaultAsync(ct).ConfigureAwait(false);
    }

    private string Table()
    {
        var entityType = db.Model.FindEntityType(typeof(ProcessStateRow))!;
        return db.GetService<ISqlGenerationHelper>().DelimitIdentifier(entityType.GetTableName()!, entityType.GetSchema());
    }
}
