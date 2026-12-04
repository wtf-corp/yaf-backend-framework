using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CountSessionsAcrossTenants;

/// <summary>
/// Counts the sessions of every tenant: an operator's report, which reads across tenants inside an elevation (04 §7). It requires YAF's
/// privileged permission <c>yaf.cross-tenant</c> in the caller's tenant.
/// </summary>
#region query
[RequiresPermission("yaf", "cross-tenant")]
public sealed record CountSessionsAcrossTenantsQuery : IQuery<Result<CountSessionsAcrossTenantsResponse>>;
#endregion
