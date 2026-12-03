namespace YAF.Http.Authorization;

/// <summary>
/// Marks an endpoint whose route or query may name a tenant other than the tenant of the request (<c>08</c> §3). It only switches off that
/// equality check and shows in the authorization inventory; it grants nothing. The handler still sees only the request's tenant unless it
/// opens a cross-tenant elevation, which has its own permission and is recorded.
/// </summary>
/// <example>
/// <code language="csharp">
/// [CrossTenant]
/// private static Task&lt;IResult&gt; CountSessionsAsync(IDispatcher dispatcher, HttpContext httpContext) => …;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
public sealed class CrossTenantAttribute : Attribute;
