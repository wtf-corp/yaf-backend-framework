using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Testing.Integration.Auth;

/// <summary>
/// The privilege source of the test host (<c>15</c> §3.2): the grants a test made with <see cref="TestAuthUser.With(Permission[])"/>, per
/// user and tenant, as an <see cref="IPrivilegeSource"/>. Get it from <see cref="TestAuth.Privileges"/>.
/// </summary>
/// <remarks>
/// A principal that is not a user, or a user without a grant in the tenant, holds nothing. Grants and revocations take effect on the next
/// lookup; whether the app sees them then depends on its privilege cache. Safe to use from several threads.
/// </remarks>
public sealed class TestPrivilegeSource : IPrivilegeSource
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(UserId User, TenantId Tenant), HashSet<PermissionGrant>> _grants = [];
    private int _lookups;

    internal TestPrivilegeSource()
    {
    }

    /// <summary>Gets how many times the source was asked, including the lookups that threw because of <see cref="Failing"/>.</summary>
    public int Lookups => Volatile.Read(ref _lookups);

    /// <summary>
    /// Gets or sets a value indicating whether every lookup throws <see cref="InvalidOperationException"/>, as a source that cannot answer
    /// does, so that a test can prove the check then denies. The default is <see langword="false"/>.
    /// </summary>
    public bool Failing { get; set; }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException"><see cref="Failing"/> is <see langword="true"/>.</exception>
    public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        Interlocked.Increment(ref _lookups);
        if (Failing)
        {
            return ValueTask.FromException<IReadOnlySet<PermissionGrant>>(new InvalidOperationException("The test privilege source is set to fail."));
        }

        lock (_lock)
        {
            IReadOnlySet<PermissionGrant> granted = principal.UserId is { } user && _grants.TryGetValue((user, tenant), out var grants)
                ? new HashSet<PermissionGrant>(grants)
                : new HashSet<PermissionGrant>();
            return ValueTask.FromResult(granted);
        }
    }

    internal void Grant(UserId user, TenantId tenant, IEnumerable<PermissionGrant> grants)
    {
        lock (_lock)
        {
            if (!_grants.TryGetValue((user, tenant), out var held))
            {
                held = [];
                _grants[(user, tenant)] = held;
            }

            held.UnionWith(grants);
        }
    }

    internal void Revoke(UserId user, TenantId tenant, IEnumerable<PermissionGrant> grants)
    {
        lock (_lock)
        {
            if (_grants.TryGetValue((user, tenant), out var held))
            {
                held.ExceptWith(grants);
            }
        }
    }
}
