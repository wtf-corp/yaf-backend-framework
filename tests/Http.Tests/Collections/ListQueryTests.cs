using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Http;
using YAF.Http.Collections;

namespace Http.Tests.Collections;

// 08 §3 Collections (Q6): a list endpoint declared with [ListQuery] accepts limit, after, sort and its filters. Any other query name is
// core.request.unknown_query_parameter, a sort field outside the list core.request.unknown_sort_field, and a limit that is not a number
// or a filter or after given twice core.request.malformed; a large limit reaches the query, where Cursor clamps it. The endpoints are
// anonymous: these tests check the query.
public sealed class ListQueryTests : IAsyncDisposable
{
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

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    // Sends a GET and returns the status and the problem's code, or for a 200 the JSON string it holds.
    private static async Task<(HttpStatusCode Status, string? Code)> SendAsync(HttpTestHost host, string path)
    {
        using var response = await host.Client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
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
        app.MapGet("/undeclared", static () => TypedResults.Ok("undeclared")).AllowAnonymous();
    }

    private async Task<HttpTestHost> StartAsync()
    {
        var host = new HttpTestHost(Map, static services => services.AddYafApplication(static _ => { }));
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }
}
