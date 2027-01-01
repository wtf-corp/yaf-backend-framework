namespace YAF.Http.Collections;

/// <summary>
/// Declares an endpoint a list and the query it accepts (<c>08</c> §3 Collections): <c>limit</c>, <c>after</c>, <c>sort</c> and the
/// <see cref="Filters"/>. Before the endpoint binds, <c>UseYafHttp</c> refuses any other query name with
/// <see cref="HttpErrors.UnknownQueryParameter"/>, a sort field outside <see cref="Sort"/> with <see cref="HttpErrors.UnknownSortField"/>
/// and a <c>limit</c> that is not a number, or a filter or <c>after</c> given more than once, with
/// <see cref="HttpErrors.MalformedRequest"/>. The endpoint binds what it accepted as <see cref="ListQuery"/>. An endpoint without this
/// attribute is not checked. The list also accepts the query parameter that <see cref="Authentication.TenantResolutionOptions.RouteParameter"/>
/// names (<c>tenantId</c> by default), which can only hold the request's own tenant, and leaves it out of <see cref="ListQuery.Filters"/>.
/// A list with <see cref="Authorization.CrossTenantAttribute"/> refuses it as any other name, because nothing compares it with that tenant.
/// </summary>
/// <remarks>Names are compared without regard to case, as the platform binds query parameters.</remarks>
/// <example>
/// <code language="csharp">
/// [ListQuery(Sort = ["title", "startsAt"], Filters = ["status"])]                       // a controller action
/// app.MapGet("/sessions", (ListQuery query, ...) => ...)
///     .WithMetadata(new ListQueryAttribute { Sort = ["title", "startsAt"], Filters = ["status"] });  // a minimal API route
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class ListQueryAttribute : Attribute
{
    /// <summary>Gets or sets the fields the list can be sorted by, as <c>sort=field,-other</c> names them. The default is none.</summary>
    public string[] Sort { get; init; } = [];

    /// <summary>Gets or sets the query names of the list's filters. The default is none.</summary>
    public string[] Filters { get; init; } = [];
}
