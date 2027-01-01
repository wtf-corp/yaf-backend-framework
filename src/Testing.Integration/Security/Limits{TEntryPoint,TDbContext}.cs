using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using Xunit.v3;
using YAF.Application.Authorization;
using YAF.Core.Ids;
using YAF.Http;
using YAF.Http.Authentication;
using YAF.Http.Collections;
using YAF.Persistence.EfCore;
using YAF.Testing.Integration.Auth;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The limits suite (<c>15</c> §5; <c>08</c> §3, §6): a body above the request body limit, JSON nested past the maximum depth and a body
/// with a member no request has are refused with <c>400</c> and <c>core.request.malformed</c>; a huge page size on a list is clamped or
/// refused.
/// </summary>
/// <remarks>
/// The body cases go to an endpoint of the factory's app that accepts <c>application/json</c>, a <c>POST</c> one where there is one, with
/// its first HTTP method. It is found from the <see cref="IAcceptsMetadata"/> of the app's routes, or, for a controller action without
/// <c>[Consumes]</c>, which has none, from a parameter bound from the body. An app with no such endpoint fails these cases. The deep
/// document is arrays nested 64 levels, twice the depth of <c>08</c> §3.
/// <para>
/// The oversized body is one byte above the endpoint's <c>[RequestSizeLimit]</c>, or <c>Http:MaxRequestBodyBytes</c> without one, and
/// declares its length. A control goes first: <c>{}</c> padded with spaces to exactly the limit. When the control is answered <c>400</c>
/// with <c>core.request.malformed</c>, the endpoint refuses the body itself, with the code of the limit, so the limit cannot be seen and the
/// case is reported as skipped.
/// </para>
/// <para>
/// The page size case runs in a host of its own with <c>Paging:MaxLimit</c> at 2. <see cref="SeedListAsync"/> creates three rows of the
/// caller's list, then <c>limit</c> with <see cref="int.MaxValue"/> goes to the app's first endpoint declared with
/// <see cref="ListQueryAttribute"/>, requested with <c>GET</c>: it passes with <c>400</c> and <c>core.request.malformed</c>, or with a page
/// whose <c>items</c> are at most two. In an app with no such endpoint, or a suite that does not override <see cref="SeedListAsync"/>, it is
/// reported as skipped.
/// </para>
/// <para>
/// The requests are sent by a user who holds, in a tenant of their own, every permission the app's endpoints need, so that a request
/// reaches its endpoint. Route values are filled as <see cref="TransportSecurity{TEntryPoint, TDbContext}"/> fills them.
/// </para>
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogLimits(CatalogApiHost host) : Limits&lt;Program, CatalogDbContext&gt;(host), IClassFixture&lt;CatalogApiHost&gt;;
/// </code>
/// </example>
public abstract class Limits<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private const int Depth = 64;
    private const int MaxLimit = 2;
    private const string RouteValue = "00000000-0000-7000-8000-000000000001";

    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app the requests are sent to.</param>
    protected Limits(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>A body one byte above the limit, with its length declared, is <c>400</c> with <c>core.request.malformed</c>. Skipped when the
    /// endpoint already refuses so a body of exactly the limit.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AnOversizedBodyIsRefused() => AnOversizedBodyIsRefusedAsync();

    private async Task AnOversizedBodyIsRefusedAsync()
    {
        var endpoint = BodyEndpoint();
        var limit = endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>() is { } own
            ? own.MaxRequestBodySize ?? throw new YafAssertionException($"{endpoint.DisplayName} sets no request body limit.")
            : _factory.Services.GetRequiredService<IOptions<HttpOptions>>().Value.MaxRequestBodyBytes;

        var size = checked((int)limit);
        var control = await SendAsync(endpoint, "{}".PadRight(size)).ConfigureAwait(false);
        if (IsMalformed(control))
        {
            throw new InvalidOperationException(
                $"{DynamicSkipToken.Value}{control.Request} refuses the body {{}} itself: padded to exactly the limit of {limit} bytes it is " +
                $"already 400 with {HttpErrors.MalformedRequest.Code}, so the limit cannot be seen.");
        }

        await RefusedAsync(endpoint, "{}".PadRight(size + 1), $"a body of {limit + 1} bytes").ConfigureAwait(false);
    }

    /// <summary>A document of arrays nested 64 levels is <c>400</c> with <c>core.request.malformed</c>.</summary>
    /// <remarks>The case asserts the refusal only. The arrays are at the top level, so for an object body the refusal may come from the type
    /// mismatch rather than from the depth limit; a suite that knows no request type cannot tell the two apart. The depth limit itself is
    /// proved by <c>StrictJsonTests.Depth33_IsMalformed</c> and <c>Depth32_Binds</c> of <c>YAF.Http</c>'s tests and by the parity suite.</remarks>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task DeepJsonIsRefused() =>
        RefusedAsync(BodyEndpoint(), new string('[', Depth) + new string(']', Depth), $"arrays nested {Depth} levels");

    /// <summary>A body with a member that no request has is <c>400</c> with <c>core.request.malformed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AnUnknownMemberIsRefused() => RefusedAsync(BodyEndpoint(), """{"yafLimitsUnknownMember":1}""", "an unknown member");

    /// <summary>With <c>Paging:MaxLimit</c> at 2 and three rows seeded by <see cref="SeedListAsync"/>, <c>limit</c> with
    /// <see cref="int.MaxValue"/> on a list is <c>400</c> with <c>core.request.malformed</c>, or a page of at most two items. Skipped in an app
    /// with no endpoint declared with <see cref="ListQueryAttribute"/>, and when <see cref="SeedListAsync"/> seeds nothing.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AHugePageSizeIsClampedOrRefused() => AHugePageSizeIsClampedOrRefusedAsync();

    private async Task AHugePageSizeIsClampedOrRefusedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var endpoint = Routes().FirstOrDefault(route => route.Metadata.GetMetadata<ListQueryAttribute>() is not null)
            ?? throw new InvalidOperationException($"{DynamicSkipToken.Value}The app has no endpoint declared with [ListQuery], so no list to page.");
        using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(configuration =>
            configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("Paging:MaxLimit", MaxLimit.ToString(CultureInfo.InvariantCulture))])));
        var (client, tenant) = Caller(host);
        using (client)
        {
            var list = Address(endpoint, tenant);
            if (!await SeedListAsync(client, list, MaxLimit + 1, ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    $"{DynamicSkipToken.Value}SeedListAsync seeds no rows of {list}, so a missing clamp could not be seen; override it in the suite.");
            }

            var path = $"{list}?limit={int.MaxValue.ToString(CultureInfo.InvariantCulture)}";
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var (code, items) = Read(body);
            if (response.StatusCode == HttpStatusCode.BadRequest ? code != HttpErrors.MalformedRequest.Code : items is not { } count || count > MaxLimit)
            {
                throw new YafAssertionException(
                    $"GET {path}: expected 400 with {HttpErrors.MalformedRequest.Code} or a page of at most {MaxLimit} items, got " +
                    $"{(int)response.StatusCode} with code '{code}' and {items?.ToString(CultureInfo.InvariantCulture) ?? "no"} items.");
            }
        }
    }

    /// <summary>
    /// Creates <paramref name="count"/> rows that the list at <paramref name="path"/> returns to <paramref name="caller"/>, for the page size
    /// case. The default seeds nothing and returns <see langword="false"/>, so that the case is reported as skipped.
    /// </summary>
    /// <remarks>
    /// Override it to create the rows through the app, for example with <paramref name="caller"/>'s <c>POST</c> requests, which act as the
    /// case's user in its new tenant with every permission the app's endpoints need. The rows must be visible to that user and tenant on
    /// <paramref name="path"/>. The host is one of the case's own, with <c>Paging:MaxLimit</c> at 2.
    /// </remarks>
    /// <param name="caller">The client of the case's user and tenant, for the case's host.</param>
    /// <param name="path">The path of the app's first endpoint declared with <see cref="ListQueryAttribute"/>, without a query.</param>
    /// <param name="count">The number of rows to create, one more than <c>Paging:MaxLimit</c>.</param>
    /// <param name="ct">The test's cancellation token.</param>
    /// <returns><see langword="true"/> when the rows were created; <see langword="false"/> when the suite seeds none.</returns>
    protected virtual Task<bool> SeedListAsync(HttpClient caller, string path, int count, CancellationToken ct) => Task.FromResult(false);

    // Sends the JSON body to the endpoint and requires 400 with core.request.malformed.
    private async Task RefusedAsync(RouteEndpoint endpoint, string json, string what)
    {
        var answer = await SendAsync(endpoint, json).ConfigureAwait(false);
        if (!IsMalformed(answer))
        {
            throw new YafAssertionException(
                $"{answer.Request} with {what}: expected 400 with {HttpErrors.MalformedRequest.Code}, got {(int)answer.Status} with code '{answer.Code}'.");
        }
    }

    // Sends the JSON body to the endpoint with its first method; gives the method and path, the status and the problem's code.
    private async Task<(string Request, HttpStatusCode Status, string? Code)> SendAsync(RouteEndpoint endpoint, string json)
    {
        var ct = TestContext.Current.CancellationToken;
        var method = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is [var first, ..] ? first : HttpMethods.Post;
        var (client, tenant) = Caller(_factory);
        using (client)
        {
            var path = Address(endpoint, tenant);
            using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            var (code, _) = Read(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return ($"{method} {path}", response.StatusCode, code);
        }
    }

    private static bool IsMalformed((string Request, HttpStatusCode Status, string? Code) answer) =>
        answer.Status == HttpStatusCode.BadRequest && answer.Code == HttpErrors.MalformedRequest.Code;

    // The app's first endpoint that accepts application/json, a POST one where there is one.
    private RouteEndpoint BodyEndpoint() =>
        Routes()
            .Where(AcceptsJson)
            .OrderBy(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Post) != true)
            .FirstOrDefault()
        ?? throw new YafAssertionException("The app has no endpoint that accepts application/json, so the body limits cannot be checked.");

    // MVC gives an action IAcceptsMetadata only from [Consumes]; without it, a parameter bound from the body tells that the action reads one
    // (specs/0041-m9-first-followups/research.md §5).
    private static bool AcceptsJson(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IAcceptsMetadata>() is { } accepts
            ? accepts.ContentTypes.Any(type => type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            : endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.Parameters
                .Any(parameter => parameter.BindingInfo?.BindingSource == BindingSource.Body) == true;

    private IEnumerable<RouteEndpoint> Routes() => _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

    // A client of the host for a new user who holds, in a new tenant, every permission the app's endpoints need.
    private (HttpClient Client, TenantId Tenant) Caller(WebApplicationFactory<TEntryPoint> host)
    {
        var (user, tenant) = (UserId.New(), _factory.NewTenant());
        _factory.Auth.Privileges.Grant(user, tenant, EndpointList.TenantScoped(_factory.Services)
            .Select(endpoint => new PermissionGrant(endpoint.Permission.Feature, endpoint.Permission.Permission)).Distinct());
        return (host.CreateClient().As(user, tenant), tenant);
    }

    // The path of the endpoint, with the tenant in the tenant route value and a fixed id in each other one.
    private string Address(RouteEndpoint endpoint, TenantId tenant)
    {
        var tenantParameter = _factory.Services.GetRequiredService<IOptions<TenantResolutionOptions>>().Value.RouteParameter;
        var values = new RouteValueDictionary();
        foreach (var parameter in endpoint.RoutePattern.Parameters)
        {
            values[parameter.Name] = parameter.Name == tenantParameter ? tenant.Value.ToString("D", CultureInfo.InvariantCulture)
                : parameter.ParameterPolicies.Any(policy => policy.Content is "int" or "long") ? "1"
                : RouteValue;
        }

        return _factory.Services.GetRequiredService<TemplateBinderFactory>().Create(endpoint.RoutePattern).BindValues(values)
            ?? throw new InvalidOperationException($"No address could be made for the route '{endpoint.RoutePattern.RawText}'.");
    }

    // The problem's code and the length of the page's items, where the body has them.
    private static (string? Code, int? Items) Read(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            return (root.TryGetProperty("code", out var code) ? code.GetString() : null,
                root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? items.GetArrayLength() : null);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}
