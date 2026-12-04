using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CountSessionsAcrossTenants;

/// <summary>
/// Counts the sessions inside a cross-tenant elevation, which records its start and end with the reason and ends when it is disposed
/// (04 §7). A caller who may not elevate gets <c>core.authorization.forbidden</c> from the pipeline's exception boundary.
/// </summary>
#region elevation
internal sealed class CountSessionsAcrossTenantsHandler(ITenantElevation elevation, ISessionReadModel sessions)
    : IRequestHandler<CountSessionsAcrossTenantsQuery, Result<CountSessionsAcrossTenantsResponse>>
{
    public async ValueTask<Result<CountSessionsAcrossTenantsResponse>> HandleAsync(CountSessionsAcrossTenantsQuery request, CancellationToken ct)
    {
        int count;
        var crossTenant = await elevation.CrossTenantAsync("operator report: count the sessions of every tenant", ct).ConfigureAwait(false);
        await using (crossTenant.ConfigureAwait(false))
        {
            count = await sessions.CountAsync(ct).ConfigureAwait(false);
        }

        return new CountSessionsAcrossTenantsResponse(count);
    }
}
#endregion
