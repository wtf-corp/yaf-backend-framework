using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Application.Authorization;

/// <summary>
/// The grants of each principal in each tenant, as the <see cref="IPrivilegeSource"/> last returned them, with the time they were
/// stored. One instance per service provider; at most <see cref="PrivilegeCacheOptions.MaxEntries"/> entries, the one stored first goes.
/// </summary>
internal sealed class PrivilegeCache(IOptions<PrivilegeCacheOptions> options, TimeProvider timeProvider) : IPrivilegeCacheInvalidator
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Key, LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _order = [];

    public PrivilegeCacheOptions Options { get; } = options.Value;

    /// <summary>Gets the stored grants of <paramref name="principal"/> in <paramref name="tenant"/> and their age, or null.</summary>
    public (IReadOnlySet<PermissionGrant> Grants, TimeSpan Age)? Get(Principal principal, TenantId tenant)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(Key.Of(principal, tenant), out var node)
                ? (node.Value.Grants, timeProvider.GetUtcNow() - node.Value.Stored)
                : null;
        }
    }

    /// <summary>Stores <paramref name="grants"/> as the grants of <paramref name="principal"/> in <paramref name="tenant"/> now.</summary>
    public void Set(Principal principal, TenantId tenant, IReadOnlySet<PermissionGrant> grants)
    {
        var key = Key.Of(principal, tenant);
        lock (_lock)
        {
            Remove(key);
            while (_entries.Count >= Options.MaxEntries && _order.First is { } oldest)
            {
                Remove(oldest.Value.Key);
            }

            _entries[key] = _order.AddLast(new Entry(key, grants, timeProvider.GetUtcNow()));
        }
    }

    public void Evict(UserId userId)
    {
        lock (_lock)
        {
            foreach (var key in _entries.Keys.Where(key => key.UserId == userId).ToList())
            {
                Remove(key);
            }
        }
    }

    private void Remove(Key key)
    {
        if (_entries.Remove(key, out var node))
        {
            _order.Remove(node);
        }
    }

    private readonly record struct Key(PrincipalKind Kind, UserId? UserId, string? Name, TenantId Tenant)
    {
        public static Key Of(Principal principal, TenantId tenant) => new(principal.Kind, principal.UserId, principal.Name, tenant);
    }

    private sealed record Entry(Key Key, IReadOnlySet<PermissionGrant> Grants, DateTimeOffset Stored);
}
