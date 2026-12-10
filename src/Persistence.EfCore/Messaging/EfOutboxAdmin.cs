using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// Releases and discards parked rows of <c>yaf_outbox</c> for an operator (<c>06</c> §3.1 "Parked rows and order"; plan 0027, Q5). It reads
/// and writes through the scope's context, so the tenant filter and row-level security decide which rows the caller sees; a row it cannot see
/// is not found. Each change is one conditional statement, in the transaction open on the context or else in one of its own, so that a row
/// changed by someone else meanwhile is refused as not parked.
/// </summary>
/// <param name="db">The unit-of-work context; it implements <see cref="IOutboxDbContext"/>.</param>
/// <param name="recorder">Records <c>outbox.discarded</c>.</param>
/// <param name="context">Gives the operator, who is the actor of <c>outbox.discarded</c>.</param>
/// <param name="timeProvider">Gives the time a row is released or discarded.</param>
internal sealed class EfOutboxAdmin(YafDbContext db, ISecurityEventRecorder recorder, IExecutionContextAccessor context, TimeProvider timeProvider)
    : IOutboxAdmin
{
    // A row an operator may act on: parked at the attempt limit, and neither published nor discarded since.
    private static readonly Expression<Func<OutboxRow, bool>> s_parked =
        row => row.ParkedAt != null && row.DiscardedAt == null && row.PublishedAt == null;

    private DbSet<OutboxRow> Outbox => ((IOutboxDbContext)db).Outbox;

    public async ValueTask<Result> ReleaseAsync(MessageId messageId, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        return (await ChangeAsync(
            messageId,
            row => row.SetProperty(r => r.ParkedAt, (DateTimeOffset?)null).SetProperty(r => r.Attempts, 0).SetProperty(r => r.NotBefore, now),
            ct).ConfigureAwait(false)).Result;
    }

    public async ValueTask<Result> DiscardAsync(MessageId messageId, string reason, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        DateTimeOffset? now = timeProvider.GetUtcNow();
        var (result, row) = await ChangeAsync(messageId, row => row.SetProperty(r => r.DiscardedAt, now), ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            recorder.Record(new SecurityEvent
            {
                Type = SecurityEventTypes.OutboxDiscarded,
                Severity = SecurityEventSeverity.Warning,
                Outcome = SecurityEventOutcome.Success,
                Tenant = TenantId.From(row!.TenantId),
                Actor = context.Current.Actor,
                Resource = row.Type,
                Reason = reason,
                Data = messageId,
            });
        }

        return result;
    }

    // Finds the row the caller can see, refuses one that is not parked, and changes it only while it is still parked.
    private async Task<(Result Result, OutboxRow? Row)> ChangeAsync(
        MessageId messageId, Action<UpdateSettersBuilder<OutboxRow>> set, CancellationToken ct)
    {
        var row = await Outbox.AsNoTracking().SingleOrDefaultAsync(r => r.Id == messageId.Value, ct).ConfigureAwait(false);
        if (row is null)
        {
            return (Result.Failure(OutboxErrors.NotFound.ToError()), null);
        }

        var changed = await WriteAsync(
            token => Outbox.Where(r => r.Id == messageId.Value).Where(s_parked).ExecuteUpdateAsync(set, token), ct).ConfigureAwait(false);
        return changed == 1 ? (Result.Success(), row) : (Result.Failure(OutboxErrors.NotParked.ToError()), row);
    }

    // One write in the transaction open on the context, or in one of its own inside the context's execution strategy.
    private async Task<int> WriteAsync(Func<CancellationToken, Task<int>> write, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            return await write(ct).ConfigureAwait(false);
        }

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    var changed = await write(token).ConfigureAwait(false);
                    await transaction.CommitAsync(token).ConfigureAwait(false);
                    return changed;
                }
            },
            ct).ConfigureAwait(false);
    }
}
