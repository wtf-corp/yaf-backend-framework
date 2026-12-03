using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Application.Authorization;

/// <summary>
/// The default <see cref="IPermissionEvaluator"/>. A system principal holds every permission and an anonymous one none, without a lookup.
/// A privileged permission is asked of the source every time, and a failed lookup denies at once. Any other check is answered from the
/// <see cref="PrivilegeCache"/> within <see cref="PrivilegeCacheOptions.Lifetime"/>; when a lookup fails, from an entry no older than the
/// lifetime and <see cref="PrivilegeCacheOptions.StaleOnError"/>, otherwise it denies. Without a registered source every check denies.
/// </summary>
internal sealed class PermissionEvaluator(PrivilegeCache cache, ICapabilityProvider capabilities, IEnumerable<IPrivilegeSource> sources)
    : IPermissionEvaluator
{
    private readonly IPrivilegeSource? _source = sources.LastOrDefault();

    public async ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(feature);
        ArgumentNullException.ThrowIfNull(permission);
        if (principal.Kind is PrincipalKind.System or PrincipalKind.Anonymous)
        {
            return principal.Kind == PrincipalKind.System;
        }

        var grants = capabilities.Find(feature, permission)?.Privileged == true
            ? await LookUpAsync(principal, tenant, ct).ConfigureAwait(false)
            : await CachedAsync(principal, tenant, ct).ConfigureAwait(false);
        return grants?.Contains(new PermissionGrant(feature, permission)) == true;
    }

    public async ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Kind is PrincipalKind.System or PrincipalKind.Anonymous)
        {
            return principal.Kind == PrincipalKind.System;
        }

        var grants = await CachedAsync(principal, tenant, ct).ConfigureAwait(false);
        return grants?.Count > 0;
    }

    // The grants of a fresh entry, else of a lookup, else of an entry within the stale window; null denies.
    private async ValueTask<IReadOnlySet<PermissionGrant>?> CachedAsync(Principal principal, TenantId tenant, CancellationToken ct)
    {
        var entry = cache.Get(principal, tenant);
        if (entry?.Age < cache.Options.Lifetime)
        {
            return entry.Value.Grants;
        }

        if (await LookUpAsync(principal, tenant, ct).ConfigureAwait(false) is { } grants)
        {
            cache.Set(principal, tenant, grants);
            return grants;
        }

        return entry?.Age <= cache.Options.Lifetime + cache.Options.StaleOnError ? entry.Value.Grants : null;
    }

    // The source's answer, or null when no source is registered or the lookup fails: a failure denies (09 §1 S2).
    private async ValueTask<IReadOnlySet<PermissionGrant>?> LookUpAsync(Principal principal, TenantId tenant, CancellationToken ct)
    {
        if (_source is null)
        {
            return null;
        }

        try
        {
            return await _source.GetPermissionsAsync(principal, tenant, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
