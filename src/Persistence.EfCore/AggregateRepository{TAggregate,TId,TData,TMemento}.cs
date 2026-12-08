using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Security.Protection;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.Specifications;
using YAF.Infrastructure.Cryptography;
using YAF.Persistence.EfCore.Paging;
using YAF.Persistence.EfCore.Specifications;
using YAF.Persistence.EfCore.Tenancy;

namespace YAF.Persistence.EfCore;

/// <summary>
/// The base of a repository that loads an aggregate for change, stores its snapshot through the data class and tracks every aggregate it
/// loads, adds, updates or removes for the unit of work. It never saves: the unit of work flushes, versions the root rows and commits.
/// </summary>
/// <remarks>
/// <para>
/// Derive one <see langword="internal sealed"/> repository per aggregate that implements the application's repository interface. The
/// version an update or removal expects is the one the change tracker holds for the root row, never the aggregate's own.
/// </para>
/// <para>
/// A graph with protected fields (<see cref="IProtectedData"/>, <c>05</c> §6) is protected on add and update, right after the snapshot,
/// and unprotected on load, before the restore, each in one batch, by the <see cref="IFieldProtector"/> of the application's services. A
/// field whose value is unchanged since the scope loaded or protected it keeps its stored text, so the save records no change for it. A
/// graph with protected fields in a context that has no protector throws rather than store a value in clear. The values of a data class marked
/// <see cref="SharedAcrossTenantsAttribute"/> that declares <see cref="SharedAcrossTenantsAttribute.ProtectedData"/> belong to no tenant: they
/// are protected and read with the empty tenant id, a fixed filler in place of the row's tenant.
/// </para>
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
    // A shared class that declares protected data has no tenant: the empty tenant id fills the tenant part of the associated data (05 §6).
    private static readonly bool s_sharedProtectedData = typeof(TData).GetCustomAttribute<SharedAcrossTenantsAttribute>() is { ProtectedData: true };

    private readonly YafDbContext _db = db ?? throw new ArgumentNullException(nameof(db));
    private readonly IAggregateTracker _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
    private readonly Dictionary<TId, (TData Data, TAggregate Aggregate)> _loaded = [];

    // The clear bytes of each protected field of a data object as its stored text holds them, from the scope's last load or protection.
    private readonly Dictionary<IProtectedData, byte[]?[]> _originals = new(ReferenceEqualityComparer.Instance);
    private IFieldProtector? _protector;

    /// <summary>Returns the aggregate stored with <paramref name="id"/>, loaded for change with its children, and tracks it.</summary>
    /// <param name="id">The aggregate's id.</param>
    /// <param name="ct">Cancels the queries.</param>
    /// <returns>
    /// The aggregate, the same instance on every call in the scope; <see langword="null"/> when none is stored or the scope removed it.
    /// </returns>
    /// <exception cref="System.Security.Cryptography.CryptographicException">A protected value does not decrypt.</exception>
    /// <exception cref="InvalidOperationException">The graph has protected fields and the context has no <see cref="IFieldProtector"/>.</exception>
    public async ValueTask<TAggregate?> FindAsync(TId id, CancellationToken ct)
    {
        if (TryGetRemembered(id, out var loaded))
        {
            return loaded.Aggregate;
        }

        // The query resolves to the data object the context tracks, also one this scope marked for deletion: that aggregate is gone.
        var data = await LoadAsync(id, ct).ConfigureAwait(false);
        if (data is null || _db.Entry(data).State is EntityState.Deleted)
        {
            return null;
        }

        await UnprotectAsync([data], ct).ConfigureAwait(false);
        return Remember(data, TAggregate.Restore(data));
    }

    /// <summary>Attaches a new data object with the snapshot of <paramref name="aggregate"/> to the context, and tracks the aggregate.</summary>
    /// <param name="aggregate">A new aggregate.</param>
    /// <param name="ct">Cancels the lookup of subject keys for protected fields; nothing else is read or written until the unit of work
    /// flushes.</param>
    /// <returns>A task that completes when the data object is attached.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="aggregate"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The graph has protected fields and the context has no <see cref="IFieldProtector"/>; the
    /// data object is not attached.</exception>
    public async ValueTask AddAsync(TAggregate aggregate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(aggregate);
        var data = new TData();
        aggregate.Snapshot(data);
        await ProtectAsync(data, ct).ConfigureAwait(false);
        _db.Add(data);
        Remember(data, aggregate);
    }

    /// <summary>
    /// Writes the snapshot of <paramref name="aggregate"/> onto the data object the scope loaded (or loads it now), marks the root row for a
    /// new version, also when only a child changed, and tracks the aggregate.
    /// </summary>
    /// <param name="aggregate">An aggregate loaded for change.</param>
    /// <param name="ct">Cancels the query when the data object is loaded now, and the lookup of subject keys.</param>
    /// <returns>A task that completes when the snapshot is written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="aggregate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ConcurrencyConflictException">The aggregate's version is not the one the store read, or the root is gone.</exception>
    /// <exception cref="InvalidOperationException">The graph has protected fields and the context has no <see cref="IFieldProtector"/>.</exception>
    public async ValueTask UpdateAsync(TAggregate aggregate, CancellationToken ct)
    {
        var data = await ForChangeAsync(aggregate, ct).ConfigureAwait(false);
        aggregate.Snapshot(data);
        await ProtectAsync(data, ct).ConfigureAwait(false);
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
    /// <param name="ct">Cancels the queries.</param>
    /// <returns>
    /// The aggregates of the page; an aggregate the scope loaded already is the same instance. One the scope removed is left out, so the page
    /// can hold fewer than its limit until the unit of work saves.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="specification"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">
    /// The specification reads a member that is not a public property of the data class, or uses a protected member other than in an
    /// equality of a <c>[Searchable]</c> member with a constant or a captured value, which is compared through its hash column.
    /// </exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">A protected value does not decrypt.</exception>
    /// <exception cref="InvalidOperationException">The graph has protected fields and the context has no <see cref="IFieldProtector"/>.</exception>
    protected async ValueTask<IReadOnlyList<TAggregate>> ListAsync(Specification<TMemento> specification, Page page, CancellationToken ct)
    {
        var filter = Translate(specification);
        var clamped = page.Clamp(Paging);
        var rows = await WithChildren(_db.Set<TData>())
            .Where(filter)
            .OrderBy(data => EF.Property<Guid>(data, nameof(IEntityMemento.Id)))
            .Skip(clamped.Offset)
            .Take(clamped.Limit)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        // A row this scope removed is still in the store until the unit of work saves; its tracked data object is marked for deletion.
        var kept = rows.Where(data => _db.Entry(data).State is not EntityState.Deleted).ToList();
        await UnprotectAsync([.. kept.Where(data => !TryGetRemembered(TId.From(data.Id), out _))], ct).ConfigureAwait(false);
        return [.. kept.Select(data => TryGetRemembered(TId.From(data.Id), out var loaded)
            ? loaded.Aggregate
            : Remember(data, TAggregate.Restore(data)))];
    }

    /// <summary>Returns whether the store holds an aggregate that meets <paramref name="specification"/>, without loading or tracking one.</summary>
    /// <param name="specification">The condition, translated with <see cref="SpecificationTranslator"/>.</param>
    /// <param name="ct">Cancels the query.</param>
    /// <returns><see langword="true"/> when at least one stored aggregate meets the condition.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="specification"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">
    /// The specification reads a member that is not a public property of the data class, or uses a protected member other than in an
    /// equality of a <c>[Searchable]</c> member with a constant or a captured value, which is compared through its hash column.
    /// </exception>
    protected async ValueTask<bool> AnyAsync(Specification<TMemento> specification, CancellationToken ct)
        => await _db.Set<TData>().AnyAsync(Translate(specification), ct).ConfigureAwait(false);

    /// <summary>Adds the aggregate's children to a query of its data class, with <c>Include</c>.</summary>
    /// <param name="source">The query of the data class.</param>
    /// <returns>The query that also loads every child of the aggregate.</returns>
    protected abstract IQueryable<TData> WithChildren(IQueryable<TData> source);

    // The constructor takes no options (05 §3), so they come from the application's services the context was created with; an application
    // that registered none pages with the defaults.
    private PagingOptions Paging => ApplicationServices?.GetService<IOptions<PagingOptions>>()?.Value ?? new PagingOptions();

    private IServiceProvider? ApplicationServices
        => _db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;

    // Required, never optional, once a graph has protected fields: without it the values would be stored in clear (05 §6). Protection
    // registers it for a context whose sets reach a data class with protected fields; a graph without any asks for none.
    private IFieldProtector Protector => _protector ??= ApplicationServices?.GetService<IFieldProtector>()
        ?? throw new InvalidOperationException(
            $"{typeof(TData).Name} has protected fields, but {_db.GetType().Name} has no {nameof(IFieldProtector)}, and its values are never "
            + "stored in clear. A context gets one when one of its DbSet properties reaches a data class with protected fields.");

    // An equality on a [Searchable] member is compared through its hash column with the candidates of the lookup hasher, which the
    // application's services give a data class with protected fields; a context without one translates with the overload that refuses it
    // (05 §3, §6). The hasher is asked for nothing unless the specification compares a [Searchable] member.
    private Expression<Func<TData, bool>> Translate(Specification<TMemento> specification)
        => typeof(IProtectedData).IsAssignableFrom(typeof(TData)) && ApplicationServices?.GetService<ILookupHasher>() is { } lookupHasher
            ? SpecificationTranslator.Translate<TMemento, TData>(specification, lookupHasher)
            : SpecificationTranslator.Translate<TMemento, TData>(specification);

    // Protects the graph of the data object in one batch. The tenant is the root's: the stored one of a loaded row, the execution context's
    // for a new one, which the tenant interceptor then writes (05 §4); the empty one for a shared class that declares protected data. A field unchanged since the scope loaded or protected it keeps its text.
    private async Task ProtectAsync(TData data, CancellationToken ct)
    {
        var graph = ProtectedGraph(data);
        if (graph.Count == 0)
        {
            return;
        }

        var tenant = TenantOf(data);
        await Protector.ProtectAsync([.. graph.Select(item => new ProtectedRow(item, tenant, _originals.GetValueOrDefault(item)))], ct)
            .ConfigureAwait(false);
        KeepOriginals(graph);
    }

    // Unprotects the graphs of the loaded data objects in one batch, each under the tenant stored on its root.
    private async Task UnprotectAsync(IReadOnlyList<TData> loaded, CancellationToken ct)
    {
        var rows = loaded.SelectMany(data => ProtectedGraph(data).Select(item => new ProtectedRow(item, TenantOf(data)))).ToList();
        if (rows.Count == 0)
        {
            return;
        }

        await Protector.UnprotectAsync(rows, ct).ConfigureAwait(false);
        KeepOriginals([.. rows.Select(row => row.Data)]);
    }

    // Keeps the clear bytes of each field as the originals of the next protection. A value stored before its field was protected has no
    // "yaf1:" prefix and is read as stored; its object keeps no originals, so that the next save protects it whole (05 §6).
    private void KeepOriginals(IReadOnlyList<IProtectedData> graph)
    {
        foreach (var item in graph)
        {
            var fields = Enumerable.Range(0, item.ProtectedFields.Count).ToList();
            if (fields.Exists(field => item.GetStored(field) is { } stored && !stored.StartsWith("yaf1:", StringComparison.Ordinal)))
            {
                _originals.Remove(item);
            }
            else
            {
                _originals[item] = [.. fields.Select(item.GetClear)];
            }
        }
    }

    // The data objects of the graph that have protected fields: the root and its children, through the navigations to dependents.
    private List<IProtectedData> ProtectedGraph(TData root)
    {
        var found = new List<IProtectedData>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<object>([root]);
        while (pending.TryPop(out var item))
        {
            if (!seen.Add(item))
            {
                continue;
            }

            if (item is IProtectedData protectedData)
            {
                found.Add(protectedData);
            }

            foreach (var navigation in _db.Model.FindEntityType(item.GetType())?.GetNavigations() ?? [])
            {
                var value = navigation.IsOnDependent ? null : navigation.GetGetter().GetClrValueUsingContainingEntity(item);
                foreach (var child in value as IEnumerable<object> ?? (value is null ? [] : [value]))
                {
                    pending.Push(child);
                }
            }
        }

        return found;
    }

    // The root's tenant: the empty one of a shared class that declares protected data, the stored one of a tracked row, otherwise the
    // execution context's.
    private TenantId TenantOf(TData data)
    {
        if (s_sharedProtectedData)
        {
            return TenantId.From(Guid.Empty);
        }

        var entry = _db.Entry(data);
        var stored = entry.State is EntityState.Detached ? Guid.Empty : entry.Property<Guid>(TenantFilters.TenantId).CurrentValue;
        return stored != Guid.Empty ? TenantId.From(stored)
            : _db.CurrentTenantId is { } current ? TenantId.From(current)
            : throw new InvalidOperationException($"{typeof(TData).Name} cannot be protected: the execution context has no tenant.");
    }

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
