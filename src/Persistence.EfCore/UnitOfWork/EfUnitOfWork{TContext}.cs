using System.Data;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;

namespace YAF.Persistence.EfCore.UnitOfWork;

/// <summary>
/// Runs a command's work in one read-committed transaction of <typeparamref name="TContext"/>, inside the store's execution strategy
/// (<c>04</c> §6, <c>05</c> §5): the work, then rounds of save, version sync, dequeue and publish until a round raises no event, then the
/// commit, then, when the transaction wrote a row of <c>yaf_outbox</c>, one best-effort <see cref="IOutboxSignal.Notify"/>, and when it wrote
/// a row of <c>yaf_jobs</c>, one best-effort <see cref="IJobSignal.Notify"/> (<c>07</c> §1.1). A failed
/// result of the work or of a domain event handler rolls back and is returned; events still raised after <see cref="MaxRounds"/> rounds
/// roll back with <see cref="ApplicationErrors.DomainEventDepthExceeded"/>. A store conflict on save is thrown as
/// <see cref="ConcurrencyConflictException"/>.
/// </summary>
/// <remarks>
/// A command dispatched while a transaction is open on the context, such as from an entry point's unit of work, joins that transaction: it
/// runs the work and its rounds, and neither begins, commits, rolls back, retries nor signals; the unit of work that opened the transaction
/// decides, and signals for the rows of the joined run too. A host without messaging has no outbox signal, one without jobs no job signal.
/// A job row is never tracked: the scope's <see cref="EfJobStore"/> counts the rows it wrote, and an attempt signals when that count grew
/// between the start of its transaction and its commit, so neither an earlier command of the scope nor an earlier attempt leaves one behind.
/// Each attempt marks its transaction on the context as the unit of work's, the only one a row of the outbox or of the jobs is written in.
/// A retried attempt first clears the context's change tracker and the aggregate tracker. Runs in an activity <c>yaf.uow</c> of source
/// <c>YAF.Persistence.EfCore</c> with <c>yaf.uow.retries</c>, <c>yaf.uow.domain_events</c> and, when there is an execution context, its
/// <c>yaf.correlation_id</c> and <c>yaf.tenant_id</c>, and counts retries in
/// <c>yaf.uow.retries</c> (<c>12</c> §4–5).
/// </remarks>
/// <typeparam name="TContext">The unit-of-work context of the service.</typeparam>
internal sealed class EfUnitOfWork<TContext> : IUnitOfWork
    where TContext : YafDbContext
{
    /// <summary>The number of rounds of domain events a unit of work dispatches at most.</summary>
    public const int MaxRounds = 10;

    private readonly TContext _db;
    private readonly IAggregateTracker _tracker;
    private readonly IDomainEventPublisher _publisher;
    private readonly ILogger<EfUnitOfWork<TContext>> _logger;
    private readonly YafActivity _yafActivity;
    private readonly IExecutionContextAccessor _accessor;
    private readonly Meter _meter;
    private readonly Counter<long> _retries;
    private readonly IOutboxSignal? _signal;
    private readonly IJobSignal? _jobSignal;
    private readonly EfJobStore? _jobs;

    public EfUnitOfWork(
        TContext db,
        IAggregateTracker tracker,
        IDomainEventPublisher publisher,
        ILogger<EfUnitOfWork<TContext>> logger,
        IMeterFactory meterFactory,
        YafActivity yafActivity,
        IExecutionContextAccessor accessor,
        IOutboxSignal? signal = null,
        IJobSignal? jobSignal = null,
        IJobStore? jobs = null)
    {
        _db = db;
        _tracker = tracker;
        _publisher = publisher;
        _logger = logger;
        _yafActivity = yafActivity;
        _accessor = accessor;
        _signal = signal;
        _jobSignal = jobSignal;
        _jobs = jobs as EfJobStore;
        _meter = UnitOfWorkTelemetry.CreateMeter(meterFactory);
        _retries = _meter.CreateCounter<long>(
            TelemetryCatalog.UnitOfWorkRetriesMetric, description: "Units of work retried after a transient store failure.");
    }

    public async ValueTask<TResult> ExecuteAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
        where TResult : IResult
    {
        ArgumentNullException.ThrowIfNull(work);
        using var activity = UnitOfWorkTelemetry.Source.StartActivity(TelemetryCatalog.UnitOfWorkSpan, ActivityKind.Internal);
        if (activity is not null)
        {
            TagContext();
        }

        var attempt = new Attempt();
        try
        {
            var result = _db.Database.CurrentTransaction is null
                ? await _db.Database.CreateExecutionStrategy()
                    .ExecuteAsync(token => RunAttemptAsync(work, attempt, token), ct)
                    .ConfigureAwait(false)
                : await RunJoinedAsync(work, attempt, ct).ConfigureAwait(false);
            if (result.Errors.Any(error => error.Kind is ErrorKind.Failure or ErrorKind.Unavailable))
            {
                activity?.SetStatus(ActivityStatusCode.Error);
            }

            return result;
        }
        catch (DbUpdateConcurrencyException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            throw new ConcurrencyConflictException("An aggregate was changed by someone else since it was read.", exception);
        }
        catch
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        finally
        {
            activity?.SetTag("yaf.uow.retries", attempt.Number - 1);
            activity?.SetTag("yaf.uow.domain_events", attempt.DomainEvents);
        }
    }

    // Tags the span with the correlation id and the tenant of the execution context, as Internal values; without a context, with neither.
    private void TagContext()
    {
        IExecutionContext context;
        try
        {
            context = _accessor.Current;
        }
        catch (MissingExecutionContextException)
        {
            return;
        }

        _yafActivity.SetTag("yaf.correlation_id", context.CorrelationId.ToString(), YafTaxonomy.Internal);
        if (context.TenantId is { } tenant)
        {
            _yafActivity.SetTag("yaf.tenant_id", tenant.ToString(), YafTaxonomy.Internal);
        }
    }

    // The aggregate's id, read from the Id of its Entity base, which is the Id of its root row.
    private static Guid IdOf(IAggregateRoot aggregate)
    {
        for (var type = aggregate.GetType(); type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Entity<,,>))
            {
                return ((ITypedId)type.GetProperty(nameof(Entity<,,>.Id))!.GetValue(aggregate)!).Value;
            }
        }

        throw new InvalidOperationException($"{aggregate.GetType().FullName} does not derive from AggregateRoot.");
    }

    private async Task<TResult> RunAttemptAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, Attempt attempt, CancellationToken ct)
        where TResult : IResult
    {
        if (++attempt.Number > 1)
        {
            _db.ChangeTracker.Clear();
            _tracker.Clear();
            attempt.DomainEvents = 0;
            _retries.Add(1);
            UnitOfWorkTelemetry.Log.Retry(_logger, attempt.Number);
        }

        // The rows this transaction writes, the joined runs' included, are those tracked at the commit beyond the ones tracked before it.
        var outboxRows = _signal is null ? 0 : EfOutboxStore.TrackedRows(_db);
        var jobRows = _jobs?.Written ?? 0;

        // Disposing the transaction without a commit rolls it back, also when the work or a save throws.
        var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            _db.UnitOfWorkTransaction = transaction;
            var result = await RunRoundsAsync(work, attempt, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                if (_signal is not null && EfOutboxStore.TrackedRows(_db) > outboxRows)
                {
                    Signal(_signal.Notify);
                }

                if (_jobSignal is not null && _jobs?.Written > jobRows)
                {
                    Signal(_jobSignal.Notify);
                }
            }
            else
            {
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
            }

            return result;
        }
    }

    // One attempt in the transaction already open on the context: no begin, commit, rollback or retry.
    private Task<TResult> RunJoinedAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, Attempt attempt, CancellationToken ct)
        where TResult : IResult
    {
        attempt.Number = 1;
        return RunRoundsAsync(work, attempt, ct);
    }

    // The work, then rounds of flush and dispatch; returns the work's result, or the failure that ends the rounds.
    private async Task<TResult> RunRoundsAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, Attempt attempt, CancellationToken ct)
        where TResult : IResult
    {
        var result = await work(ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result;
        }

        for (var round = 0; ; round++)
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            SyncVersions();
            var domainEvents = _tracker.DequeueDomainEvents();
            if (domainEvents.Count == 0)
            {
                break;
            }

            if (round == MaxRounds)
            {
                UnitOfWorkTelemetry.Log.DepthExceeded(_logger, MaxRounds);
                return ResultFactory.Failure<TResult>([ApplicationErrors.DomainEventDepthExceeded.With(("Limit", MaxRounds))]);
            }

            attempt.DomainEvents += domainEvents.Count;
            var published = await _publisher.PublishAsync(domainEvents, ct).ConfigureAwait(false);
            if (published.IsFailure)
            {
                return ResultFactory.Failure<TResult>(published.Errors);
            }
        }

        return result;
    }

    // Wakes the relay or the runners, best effort: the commit has happened, and one that is not woken finds the rows at its next poll.
    private static void Signal(Action notify)
    {
        try
        {
            notify();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Notify must not throw (IOutboxSignal, IJobSignal); one that does is ignored rather than failing a command that has committed.
        }
    }

    // Gives every tracked aggregate the version its root row has after the flush; a removed aggregate has no row left.
    private void SyncVersions()
    {
        var versions = _db.ChangeTracker.Entries<AggregateData>().ToDictionary(entry => entry.Entity.Id, entry => entry.Entity.Version);
        foreach (var aggregate in _tracker.Tracked)
        {
            if (aggregate is IAggregateStateSync sync && versions.TryGetValue(IdOf(aggregate), out var version))
            {
                sync.SyncVersion(AggregateVersion.From(version));
            }
        }
    }

    // What the attempts of one execution share: the number of the current attempt and the events it dispatched.
    private sealed class Attempt
    {
        public int Number { get; set; }

        public int DomainEvents { get; set; }
    }
}
