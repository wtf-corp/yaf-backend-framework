using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.Specifications;
using YAF.Persistence.EfCore.Paging;
using YAF.Persistence.EfCore.Specifications;

namespace YAF.Persistence.EfCore;

/// <summary>
/// The base of a repository that loads an aggregate for change, stores its snapshot through the data class and tracks every aggregate it
/// loads, adds, updates or removes for the unit of work. It never saves: the unit of work flushes, versions the root rows and commits.
/// </summary>
/// <remarks>
/// Derive one <see langword="internal sealed"/> repository per aggregate that implements the application's repository interface. The
/// version an update or removal expects is the one the change tracker holds for the root row, never the aggregate's own.
/// </remarks>
/// <typeparam name="TAggregate">The aggregate root.</typeparam>
/// <typeparam name="TId">The aggregate's typed id.</typeparam>
/// <typeparam name="TData">The aggregate's data class, mapped by the context.</typeparam>
/// <typeparam name="TMemento">The aggregate's memento interface, which <typeparamref name="TData"/> implements.</typeparam>
/// <param name="db">The context of the scope.</param>
/// <param name="tracker">The tracker of the scope, which the unit of work reads.</param>
/// <example>
/// <code language="csharp">
/// internal sealed class SessionRepository(CatalogDbContext db, IAggregateTracker tracker)
///     : AggregateRepository&lt;Session, SessionId, SessionData, Session.IMemento&gt;(db, tracker), ISessionRepository
/// {
///     protected override IQueryable&lt;SessionData&gt; WithChildren(IQueryable&lt;SessionData&gt; source) => source.Include(x => x.SeatRows);
/// }
/// </code>
/// </example>
public abstract class AggregateRepository<TAggregate, TId, TData, TMemento>(YafDbContext db, IAggregateTracker tracker)
    where TAggregate : AggregateRoot<TId, TAggregate, TMemento>, IOriginator<TAggregate, TMemento>
    where TId : struct, ITypedId<TId>
    where TData : class, TMemento, new()
    where TMemento : IEntityMemento, IVersionedMemento
{
    private readonly YafDbContext _db = db ?? throw new ArgumentNullException(nameof(db));
    private readonly IAggregateTracker _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
    private readonly Dictionary<TId, (TData Data, TAggregate Aggregate)> _loaded = [];

    /// <summary>Returns the aggregate stored with <paramref name="id"/>, loaded for change with its children, and tracks it.</summary>
    /// <param name="id">The aggregate's id.</param>
    /// <param name="ct">Cancels the query.</param>
    /// <returns>
    /// The aggregate, the same instance on every call in the scope; <see langword="null"/> when none is stored or the scope removed it.
    /// </returns>
    public async ValueTask<TAggregate?> FindAsync(TId id, CancellationToken ct)
    {
        if (TryGetRemembered(id, out var loaded))
        {
            return loaded.Aggregate;
        }

        // The query resolves to the data object the context tracks, also one this scope marked for deletion: that aggregate is gone.
        var data = await LoadAsync(id, ct).ConfigureAwait(false);
        return data is null || _db.Entry(data).State is EntityState.Deleted ? null : Remember(data, TAggregate.Restore(data));
    }

    /// <summary>Attaches a new data object with the snapshot of <paramref name="aggregate"/> to the context, and tracks the aggregate.</summary>
    /// <param name="aggregate">A new aggregate.</param>
    /// <param name="ct">Not used: nothing is read or written until the unit of work flushes.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="aggregate"/> is <see langword="null"/>.</exception>
    public ValueTask AddAsync(TAggregate aggregate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(aggregate);
        var data = new TData();
        aggregate.Snapshot(data);
        _db.Add(data);
        Remember(data, aggregate);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Writes the snapshot of <paramref name="aggregate"/> onto the data object the scope loaded (or loads it now), marks the root row for a
    /// new version, also when only a child changed, and tracks the aggregate.
    /// </summary>
    /// <param name="aggregate">An aggregate loaded for change.</param>
    /// <param name="ct">Cancels the query when the data object is loaded now.</param>
    /// <returns>A task that completes when the snapshot is written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="aggregate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ConcurrencyConflictException">The aggregate's version is not the one the store read, or the root is gone.</exception>
    public async ValueTask UpdateAsync(TAggregate aggregate, CancellationToken ct)
    {
        var data = await ForChangeAsync(aggregate, ct).ConfigureAwait(false);
        aggregate.Snapshot(data);
        var entry = _db.Entry(data);
        if (entry.State is not EntityState.Added)
        {
            entry.Property<Guid>(nameof(IVersionedMemento.Version)).IsModified = true;
        }

        Remember(data, aggregate);
    }

    /// <summary>Marks the data object of <paramref name="aggregate"/> for deletion, with its children, and tracks the aggregate.</summary>
    /// <param name="aggregate">An aggregate loaded for change.</param>
    /// <param name="ct">Cancels the query when the data object is loaded now.</param>
    /// <returns>A task that completes when the data object is marked.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="aggregate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ConcurrencyConflictException">The aggregate's version is not the one the store read, or the root is gone.</exception>
    public async ValueTask RemoveAsync(TAggregate aggregate, CancellationToken ct)
    {
        var data = await ForChangeAsync(aggregate, ct).ConfigureAwait(false);
        _db.Remove(data);
        _loaded.Remove(aggregate.Id);
        _tracker.Track(aggregate);
    }

    /// <summary>
    /// Returns one page of the aggregates that meet <paramref name="specification"/>, ordered by id, loaded for change with their children,
    /// and tracks them.
    /// </summary>
    /// <param name="specification">The condition, translated with <see cref="SpecificationTranslator"/>.</param>
    /// <param name="page">The page. Its limit is clamped to [1, <see cref="PagingOptions.MaxLimit"/>] and a negative offset to zero.</param>
    /// <param name="ct">Cancels the query.</param>
    /// <returns>
    /// The aggregates of the page; an aggregate the scope loaded already is the same instance. One the scope removed is left out, so the page
    /// can hold fewer than its limit until the unit of work saves.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="specification"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The specification reads a member that is not a public property of the data class.</exception>
    protected async ValueTask<IReadOnlyList<TAggregate>> ListAsync(Specification<TMemento> specification, Page page, CancellationToken ct)
    {
        var filter = SpecificationTranslator.Translate<TMemento, TData>(specification);
        var clamped = page.Clamp(Paging);
        var rows = await WithChildren(_db.Set<TData>())
            .Where(filter)
            .OrderBy(data => EF.Property<Guid>(data, nameof(IEntityMemento.Id)))
            .Skip(clamped.Offset)
            .Take(clamped.Limit)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        // A row this scope removed is still in the store until the unit of work saves; its tracked data object is marked for deletion.
        return [.. rows.Where(data => _db.Entry(data).State is not EntityState.Deleted)
            .Select(data => TryGetRemembered(TId.From(data.Id), out var loaded)
                ? loaded.Aggregate
                : Remember(data, TAggregate.Restore(data)))];
    }

    /// <summary>Returns whether the store holds an aggregate that meets <paramref name="specification"/>, without loading or tracking one.</summary>
    /// <param name="specification">The condition, translated with <see cref="SpecificationTranslator"/>.</param>
    /// <param name="ct">Cancels the query.</param>
    /// <returns><see langword="true"/> when at least one stored aggregate meets the condition.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="specification"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The specification reads a member that is not a public property of the data class.</exception>
    protected async ValueTask<bool> AnyAsync(Specification<TMemento> specification, CancellationToken ct)
        => await _db.Set<TData>().AnyAsync(SpecificationTranslator.Translate<TMemento, TData>(specification), ct).ConfigureAwait(false);

    /// <summary>Adds the aggregate's children to a query of its data class, with <c>Include</c>.</summary>
    /// <param name="source">The query of the data class.</param>
    /// <returns>The query that also loads every child of the aggregate.</returns>
    protected abstract IQueryable<TData> WithChildren(IQueryable<TData> source);

    // The constructor takes no options (05 §3), so they come from the application's services the context was created with; an application
    // that registered none pages with the defaults.
    private PagingOptions Paging
        => _db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider
            ?.GetService<IOptions<PagingOptions>>()?.Value ?? new PagingOptions();

    private Task<TData?> LoadAsync(TId id, CancellationToken ct)
    {
        var key = id.Value;
        return WithChildren(_db.Set<TData>()).FirstOrDefaultAsync(data => EF.Property<Guid>(data, nameof(IEntityMemento.Id)) == key, ct);
    }

    // The expected version is the original the change tracker holds for the root row, never the aggregate's own (deviation 11).
    private async ValueTask<TData> ForChangeAsync(TAggregate aggregate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(aggregate);
        var data = TryGetRemembered(aggregate.Id, out var loaded)
            ? loaded.Data
            : await LoadAsync(aggregate.Id, ct).ConfigureAwait(false) ?? throw new ConcurrencyConflictException();
        return _db.Entry(data).Property<Guid>(nameof(IVersionedMemento.Version)).OriginalValue == aggregate.Version.Value
            ? data
            : throw new ConcurrencyConflictException();
    }

    // A data object the context no longer tracks, after a retried unit of work cleared the change tracker, is forgotten, so that the
    // aggregate is loaded again rather than the one the failed attempt changed (05 §5).
    private bool TryGetRemembered(TId id, out (TData Data, TAggregate Aggregate) loaded)
    {
        if (_loaded.TryGetValue(id, out loaded) && _db.Entry(loaded.Data).State is not EntityState.Detached)
        {
            return true;
        }

        _loaded.Remove(id);
        return false;
    }

    private TAggregate Remember(TData data, TAggregate aggregate)
    {
        _loaded[aggregate.Id] = (data, aggregate);
        _tracker.Track(aggregate);
        return aggregate;
    }
}
