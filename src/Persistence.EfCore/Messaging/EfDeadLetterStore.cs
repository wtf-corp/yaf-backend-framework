using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Infrastructure.Messaging.Consuming;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// Stores a dead letter in <c>yaf_inbox_dead</c> (<c>06</c> §6), in a transaction of its own inside the context's execution strategy, in the
/// scope it is called in; it elevates nothing. A dead letter with a tenant goes through the change tracker, so <c>TenantInterceptor</c>
/// checks its tenant against the scope's. One without a tenant is written with the empty tenant id by one parameterised <c>INSERT</c>,
/// outside the change tracker, because the interceptor refuses a tracked row without a tenant also inside an elevation, and that rule stays;
/// row-level security lets the insert pass only in an elevated scope (plan 0027, owner's option (a) of 2026-12-09).
/// </summary>
/// <remarks>
/// The envelope is read as UTF-8, a sequence that is not UTF-8 as U+FFFD; a NUL, which a PostgreSQL <c>text</c> cannot hold, is stored as
/// U+FFFD too.
/// </remarks>
/// <param name="db">The unit-of-work context; it implements <see cref="IInboxDbContext"/>.</param>
internal sealed class EfDeadLetterStore(YafDbContext db) : IDeadLetterStore
{
    public async ValueTask AddAsync(DeadLetteredMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        var row = new InboxDeadRow
        {
            Id = Guid.CreateVersion7(message.DeadAt),
            TenantId = message.TenantId?.Value ?? Guid.Empty,
            Consumer = message.Consumer,
            MessageId = message.MessageId?.Value,
            Type = message.Type,
            Reason = message.Reason,
            Envelope = Encoding.UTF8.GetString(message.Envelope.Span).Replace('\0', '�'),
            DeliveryCount = message.DeliveryCount,
            DeadAt = message.DeadAt,
        };
        await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await (message.TenantId is null ? InsertTenantlessAsync(row, token) : SaveTrackedAsync(row, token)).ConfigureAwait(false);
                    await transaction.CommitAsync(token).ConfigureAwait(false);
                }
            },
            ct).ConfigureAwait(false);
    }

    private async Task SaveTrackedAsync(InboxDeadRow row, CancellationToken ct)
    {
        var entry = ((IInboxDbContext)db).InboxDead.Add(row);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            entry.State = EntityState.Detached;
        }
    }

    // One statement, every value a parameter; only the table's name, from the model, is in the text.
    private Task<int> InsertTenantlessAsync(InboxDeadRow row, CancellationToken ct)
    {
        var entityType = db.Model.FindEntityType(typeof(InboxDeadRow))!;
        var table = db.GetService<ISqlGenerationHelper>().DelimitIdentifier(entityType.GetTableName()!, entityType.GetSchema());
        var sql = "INSERT INTO " + table
            + " (id, tenant_id, consumer, message_id, type, reason, envelope, delivery_count, dead_at) "
            + "VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6}, {7}, {8})";
        return db.Database.ExecuteSqlRawAsync(
            sql, [row.Id, row.TenantId, row.Consumer, row.MessageId, row.Type, row.Reason, row.Envelope, row.DeliveryCount, row.DeadAt], ct);
    }
}
