using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Http.Authorization;
using YAF.Persistence.EfCore;
using Xunit;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The authorization inventory suite (<c>15</c> §5; <c>09</c> §4 item 10; <c>08</c> §2): lists every route endpoint of the factory's app
/// with its access, compares the list with the approved file <c>authorization.approved.txt</c> next to the derived suite, and fails on an
/// endpoint that declares no access and on one whose access differs from its request's marker.
/// </summary>
/// <remarks>
/// <para>
/// One line per endpoint and HTTP method (<c>ANY</c> for an endpoint that names none), sorted by route and method:
/// <c>&lt;method&gt; &lt;route&gt; &lt;access&gt; &lt;permission&gt; &lt;request&gt;</c>, with <c>-</c> for no permission or no request. The access is what
/// the endpoint's metadata requires at the edge: <c>anonymous</c> (<see cref="IAllowAnonymous"/>), <c>permission</c>
/// (<see cref="RequirePermissionAttribute"/>, the permissions as <c>feature.permission</c>), <c>authenticated</c> (a policy that requires
/// an authenticated caller and nothing else, as <c>[UserScoped]</c> derives), <c>policy</c> (ASP.NET Core's own authorization metadata) or
/// <c>undeclared</c>. The request is the full name of the type the endpoint dispatches, as <c>MapYaf*&lt;TRequest&gt;</c> and
/// <c>.Dispatches&lt;TRequest&gt;()</c> record it.
/// </para>
/// <para>
/// When the inventory changes on purpose, read the lines the failure lists, replace the approved file with the received file beside it, and
/// commit it with the change. The approved file is found through the source path of the derived suite, so its test project sets
/// <c>&lt;DeterministicSourcePaths&gt;false&lt;/DeterministicSourcePaths&gt;</c>.
/// </para>
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogAuthorizationInventory(CatalogApiHost host) : AuthorizationInventory&lt;Program, CatalogDbContext&gt;(host), IClassFixture&lt;CatalogApiHost&gt;;
/// </code>
/// </example>
public abstract class AuthorizationInventory<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private const string Undeclared = "undeclared";

    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;
    private readonly string _callerFilePath;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose endpoints are listed.</param>
    /// <param name="callerFilePath">Supplied by the compiler: the file of the derived suite, next to which the approved file sits. Do not pass it.</param>
    protected AuthorizationInventory(YafWebApplicationFactory<TEntryPoint, TDbContext> factory, [CallerFilePath] string callerFilePath = "")
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
        _callerFilePath = callerFilePath;
    }

    /// <summary>The inventory equals <c>authorization.approved.txt</c> next to the derived suite.</summary>
    [Fact]
    public void InventoryMatchesTheApprovedFile() =>
        Approvals.Verify(string.Join('\n', Endpoints().Select(endpoint => endpoint.Line)), "authorization", _callerFilePath);

    /// <summary>Every endpoint dispatches a request or declares its access.</summary>
    [Fact]
    public void EveryEndpointDeclaresItsAccess() =>
        Fail(Endpoints()
            .Where(endpoint => endpoint.Request is null && endpoint.Access.Level == Undeclared)
            .Select(endpoint => $"{endpoint.Method} {endpoint.Route} dispatches no request and declares no access."));

    /// <summary>The access of every endpoint that dispatches a request is the access its request's marker declares.</summary>
    [Fact]
    public void EveryEndpointMatchesItsRequestMarker() =>
        Fail(Endpoints()
            .Where(endpoint => endpoint.Request is not null)
            .Select(endpoint => (Endpoint: endpoint, Declared: Declared(endpoint.Request!)))
            .Where(pair => pair.Endpoint.Access != pair.Declared)
            .Select(pair => $"{pair.Endpoint.Method} {pair.Endpoint.Route} is '{pair.Endpoint.Access}', but its request "
                + $"{pair.Endpoint.Request!.FullName} declares '{pair.Declared}'."));

    private List<Entry> Endpoints() =>
    [
        .. _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"])
                .Select(method => new Entry(
                    method,
                    endpoint.RoutePattern.RawText ?? string.Empty,
                    Edge(endpoint.Metadata),
                    endpoint.Metadata.GetMetadata<DispatchedRequest>()?.RequestType)))
            .OrderBy(entry => entry.Route, StringComparer.Ordinal)
            .ThenBy(entry => entry.Method, StringComparer.Ordinal),
    ];

    // In ASP.NET Core's order: IAllowAnonymous skips every check; otherwise the endpoint's requirements apply together.
    private static Access Edge(EndpointMetadataCollection metadata)
    {
        var permissions = metadata.GetOrderedMetadata<RequirePermissionAttribute>()
            .Select(permission => $"{permission.Feature}.{permission.Permission}")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        if (metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return new("anonymous", "-");
        }

        if (permissions.Count > 0)
        {
            return new("permission", string.Join(',', permissions));
        }

        if (metadata.GetOrderedMetadata<AuthorizationPolicy>().Any(static policy => policy.Requirements.Count > 0
            && policy.Requirements.All(static requirement => requirement is DenyAnonymousAuthorizationRequirement)))
        {
            return new("authenticated", "-");
        }

        return metadata.GetMetadata<IAuthorizeData>() is not null || metadata.GetMetadata<IAuthorizationRequirementData>() is not null
            ? new("policy", "-")
            : new(Undeclared, "-");
    }

    private static Access Declared(Type request) => RequestAccess.Of(request).Marker switch
    {
        RequiresPermissionAttribute marker => new("permission", $"{marker.Feature}.{marker.Permission}"),
        UserScopedAttribute => new("authenticated", "-"),
        AllowAnonymousRequestAttribute => new("anonymous", "-"),
        _ => new(Undeclared, "-"),
    };

    private static void Fail(IEnumerable<string> failures)
    {
        var lines = failures.ToList();
        if (lines.Count > 0)
        {
            throw new YafAssertionException(string.Join('\n', lines));
        }
    }

    private sealed record Access(string Level, string Permission)
    {
        public override string ToString() => $"{Level} {Permission}";
    }

    private sealed record Entry(string Method, string Route, Access Access, Type? Request)
    {
        public string Line => $"{Method} {Route} {Access} {Request?.FullName ?? "-"}";
    }
}
