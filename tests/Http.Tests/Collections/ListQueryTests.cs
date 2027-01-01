using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Http;
using YAF.Http.Authorization;
using YAF.Http.Collections;
using YAF.Testing;

namespace Http.Tests.Collections;

// 08 §3 Collections (Q6): a list endpoint declared with [ListQuery] accepts limit, after, sort and its filters. Any other query name is
// core.request.unknown_query_parameter, a sort field outside the list core.request.unknown_sort_field, and a limit that is not a number
// or a filter or after given twice core.request.malformed; a large limit reaches the query, where Cursor clamps it. The query parameter of
// the request's tenant is accepted, except on a [CrossTenant] list, where nothing has compared it with that tenant. The endpoints are
// anonymous: these tests check the query.
public sealed class ListQueryTests : IAsyncDisposable
{
    private const string Tenant = "0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a01";
    private const string OtherTenant = "0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a02";

    private readonly List<HttpTestHost> _hosts = [];

    [Fact]
    public async Task AnUnknownQueryName_IsUnknownQueryParameter()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/sessions?status=open&color=red");

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.UnknownQueryParameter.Code));
    }

    [Fact]
    public async Task AnUnknownSortField_IsUnknownSortField()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/sessions?sort=title,-room");

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.UnknownSortField.Code));
    }

    [Fact]
    public async Task SortWithMinus_IsDescending()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/sessions?sort=-startsAt,TITLE");

        response.Should().Be((HttpStatusCode.OK, "sort=startsAt desc,title asc"));
    }

    [Theory]
    [InlineData("ten")]
    [InlineData("-5")]
    [InlineData("1.5")]
    [InlineData("")]
    public async Task ALimitThatIsNoNumber_IsMalformed(string limit)
    {
        var host = await StartAsync();

        var response = await SendAsync(host, $"/sessions?limit={limit}");

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.MalformedRequest.Code));
    }

    [Fact]
    public async Task RepeatedFilter_IsMalformed()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/sessions?status=a&status=b");

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.MalformedRequest.Code));
    }

    [Fact]
    public async Task RepeatedAfter_IsMalformed()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/sessions?after=abc&after=def");

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.MalformedRequest.Code));
    }

    [Fact]
    public async Task AFilterGivenOnceWithAComma_BindsAsSent()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/sessions?status=a,b");

        response.Should().Be((HttpStatusCode.OK, "status=a,b"));
    }

    [Fact]
    public async Task AHugeLimit_ReachesTheQueryAndIsClampedThere()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/sessions?limit=1000000");

        response.Should().Be((HttpStatusCode.OK, "limit=1000000"));
    }

    [Fact]
    public async Task AnEndpointWithoutTheAttribute_IsNotChecked()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/undeclared?color=red&sort=room&limit=ten");

        response.Should().Be((HttpStatusCode.OK, "undeclared"));
    }

    [Fact]
    public async Task ListQuery_BindsInMinimalApis()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/sessions/all?after=abc&limit=20&sort=title,-startsAt&Status=open");

        response.Should().Be((HttpStatusCode.OK, "after=abc;limit=20;sort=title asc,startsAt desc;status=open"));
    }

    [Fact]
    public async Task TheTenantsQueryParameter_IsAccepted()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, $"/sessions?tenantId={Tenant}&status=open", Tenant);

        response.Should().Be((HttpStatusCode.OK, "status=open"));
    }

    [Fact]
    [Control("S2")]
    public async Task ACrossTenantList_StillRefusesTheTenantsQueryParameter()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, $"/sessions/every-tenant?tenantId={Tenant}", Tenant);

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.UnknownQueryParameter.Code));
    }

    [Theory]
    [Control("S2")]
    [InlineData($"tenantId={OtherTenant}", Tenant, "core.tenant.mismatch")]
    [InlineData($"tenantId={Tenant}&tenantId={OtherTenant}", Tenant, "core.tenant.mismatch")]
    [InlineData($"tenantId={Tenant}", null, "core.tenant.mismatch")]
    [InlineData("tenantId", Tenant, "core.tenant.malformed")]
    public async Task ATenantOtherThanTheRequests_IsRefusedBeforeTheListCheck(string query, string? tenant, string code)
    {
        var host = await StartAsync();

        var response = await SendAsync(host, $"/sessions?{query}", tenant);

        response.Should().Be((HttpStatusCode.BadRequest, code));
    }

    [Theory]
    [InlineData("tenant", HttpStatusCode.OK, "")]
    [InlineData("tenantId", HttpStatusCode.BadRequest, "core.request.unknown_query_parameter")]
    public async Task ARenamedTenantParameter_IsTheOneAccepted(string name, HttpStatusCode status, string answer)
    {
        var host = await StartAsync("tenant");

        var response = await SendAsync(host, $"/sessions?{name}={Tenant}", Tenant);

        response.Should().Be((status, answer));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    // Sends a GET, for the tenant when one is given, and returns the status and the problem's code, or for a 200 the JSON string it holds.
    private static async Task<(HttpStatusCode Status, string? Code)> SendAsync(HttpTestHost host, string path, string? tenant = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (tenant is not null)
        {
            request.Headers.Add("X-Tenant-Id", tenant);
        }

        using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        return (response.StatusCode, root.ValueKind == JsonValueKind.Object ? root.GetProperty("code").GetString() : root.GetString());
    }

    private static string Describe(ListQuery query)
    {
        var parts = new List<string>();
        if (query.After is not null)
        {
            parts.Add($"after={query.After}");
        }

        if (query.Limit is not null)
        {
            parts.Add($"limit={query.Limit}");
        }

        if (query.Sort.Count > 0)
        {
            parts.Add("sort=" + string.Join(',', query.Sort.Select(static sort => $"{sort.Field} {(sort.Descending ? "desc" : "asc")}")));
        }

        parts.AddRange(query.Filters.Select(static filter => $"{filter.Key}={filter.Value}"));
        return string.Join(';', parts);
    }

    private static void Map(WebApplication app)
    {
        var list = new ListQueryAttribute { Sort = ["title", "startsAt"], Filters = ["status"] };
        app.MapGet("/sessions", static (ListQuery query) => TypedResults.Ok(Describe(query))).WithMetadata(list).AllowAnonymous();
        app.MapGet("/sessions/all", static (ListQuery query) => TypedResults.Ok(Describe(query))).WithMetadata(list).AllowAnonymous();
        app.MapGet("/sessions/every-tenant", static (ListQuery query) => TypedResults.Ok(Describe(query)))
            .WithMetadata(list, new CrossTenantAttribute()).AllowAnonymous();
        app.MapGet("/undeclared", static () => TypedResults.Ok("undeclared")).AllowAnonymous();
    }

    private async Task<HttpTestHost> StartAsync(string tenantParameter = "tenantId")
    {
        var host = new HttpTestHost(
            Map,
            static services => services.AddYafApplication(static _ => { }),
            builder => builder.WebHost.UseSetting("TenantResolution:RouteParameter", tenantParameter));
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }
}
