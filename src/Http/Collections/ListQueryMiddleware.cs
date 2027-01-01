using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using YAF.Core.Results;
using YAF.Http.Authentication;
using YAF.Http.Authorization;

namespace YAF.Http.Collections;

// 08 §1 and §3 Collections (Q6): the last step before binding. On an endpoint declared with [ListQuery], a query name other than limit,
// after, sort and the declared filters is refused, then a sort field outside the declared ones, then a filter or after given more than
// once and a limit that is not a number. What passes is set as the ListQuery feature, which the endpoint binds. A large limit is left to
// the cursor, which clamps it. The tenant's query parameter is accepted too (plan 0041, D1) where TenantResolution has already refused any
// value but the request's own tenant. On a [CrossTenant] endpoint it compares nothing, so the parameter stays refused: accepted, it would
// be ignored and the list would answer as if it had filtered by that tenant.
internal sealed class ListQueryMiddleware(RequestDelegate next, IProblemDetailsMapper mapper, IOptions<TenantResolutionOptions> tenants)
{
    private const string LimitName = "limit";
    private const string AfterName = "after";
    private const string SortName = "sort";

    public Task InvokeAsync(HttpContext context)
    {
        var metadata = context.GetEndpoint()?.Metadata;
        if (metadata?.GetMetadata<ListQueryAttribute>() is not { } declaration)
        {
            return next(context);
        }

        var tenantName = metadata.GetMetadata<CrossTenantAttribute>() is null ? tenants.Value.RouteParameter : null;
        var query = context.Request.Query;
        var after = query[AfterName];
        var repeated = after.Count > 1;
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, values) in query)
        {
            if (Declared(declaration.Filters, name) is { } filter)
            {
                filters[filter] = values.ToString();
                repeated |= values.Count > 1;
            }
            else if (!Is(name, LimitName) && !Is(name, AfterName) && !Is(name, SortName) && !Is(name, tenantName))
            {
                return WriteAsync(context, HttpErrors.UnknownQueryParameter);
            }
        }

        var sort = new List<(string Field, bool Descending)>();
        foreach (var value in query[SortName])
        {
            foreach (var part in (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var descending = part[0] == '-';
                if (Declared(declaration.Sort, descending ? part[1..] : part) is not { } field)
                {
                    return WriteAsync(context, HttpErrors.UnknownSortField);
                }

                sort.Add((field, descending));
            }
        }

        if (repeated)
        {
            return WriteAsync(context, HttpErrors.MalformedRequest);
        }

        int? limit = null;
        if (query.TryGetValue(LimitName, out var limits))
        {
            if (limits.Count != 1 || !int.TryParse(limits[0], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            {
                return WriteAsync(context, HttpErrors.MalformedRequest);
            }

            limit = parsed;
        }

        context.Features.Set(new ListQuery(StringValues.IsNullOrEmpty(after) ? null : after.ToString(), limit, sort, filters));
        return next(context);
    }

    private static bool Is(string name, string? expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

    // The declared spelling of a name, or null when it is not declared.
    private static string? Declared(string[] declared, string name) => Array.Find(declared, candidate => Is(candidate, name));

    private Task WriteAsync(HttpContext context, ErrorDescriptor error) =>
        TypedResults.Problem(mapper.Map([error.ToError()], context)).ExecuteAsync(context);
}
