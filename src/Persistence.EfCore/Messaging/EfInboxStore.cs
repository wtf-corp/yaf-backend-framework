using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Consuming;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// Records a handled message in <c>yaf_inbox</c> in the transaction of the unit of work open on the context (<c>06</c> §4 step 4). The row
/// goes through the change tracker, so <c>TenantInterceptor</c> gives it the tenant of the execution context. It is inserted behind a
/// savepoint: a unique violation on its key rolls back to the savepoint only, so the handler's transaction goes on, and reads as a duplicate.
/// </summary>
/// <param name="db">The unit-of-work context; it implements <see cref="IInboxDbContext"/>.</param>
/// <param name="timeProvider">Gives the time the message was handled.</param>
internal sealed class EfInboxStore(YafDbContext db, TimeProvider timeProvider) : IInboxStore
{
    private const string Savepoint = "yaf_inbox";

    // SQLSTATE of a unique violation (PostgreSQL unique_violation).
    private const string UniqueViolation = "23505";

    public async ValueTask<bool> TryRecordAsync(string consumer, MessageId messageId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(consumer);
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException(
                $"The inbox row of {consumer} cannot be recorded: no unit of work is active on {db.GetType().Name}. Record it in the handler's unit of work.");
        if (!transaction.SupportsSavepoints)
        {
            throw new InvalidOperationException(
                $"The inbox needs savepoints, and the transaction of {db.GetType().Name} does not support them.");
        }

        var row = new InboxRow { Consumer = consumer, MessageId = messageId.Value, HandledAt = timeProvider.GetUtcNow() };
        await transaction.CreateSavepointAsync(Savepoint, ct).ConfigureAwait(false);
        var entry = ((IInboxDbContext)db).Inbox.Add(row);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is DbException { SqlState: UniqueViolation } && exception.Entries.Any(failed => failed.Entity == row))
        {
            entry.State = EntityState.Detached;
            await transaction.RollbackToSavepointAsync(Savepoint, ct).ConfigureAwait(false);
            return false;
        }

        entry.State = EntityState.Detached;
        await transaction.ReleaseSavepointAsync(Savepoint, ct).ConfigureAwait(false);
        return true;
    }
}
