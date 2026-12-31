using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Http.Collections;
using YAF.Http.Controllers;
using static Http.Controllers.Tests.SendTests;

namespace Http.Controllers.Tests;

// 08 §3 Collections: a controller action takes the query UseYafHttp accepted as its ListQuery parameter, as a minimal API handler does.
public sealed class ListQueryBindingTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private InvalidOperationException? _thrown;

    [Fact]
    public async Task AnActionsListQuery_IsTheAcceptedQuery()
    {
        using var response = await GetAsync("/controller/sessions?sort=TITLE,-startsAt&limit=25");

        var body = await BodyAsync(response);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().Be("(title, False) (startsAt, True) 25");
    }

    [Fact]
    public async Task AnActionWithoutListQueryAttribute_ThrowsAsBindAsyncDoes()
    {
        using var response = await GetAsync("/controller/undeclared?limit=25");

        var bindAsync = () => ListQuery.BindAsync(new DefaultHttpContext()).AsTask();
        var expected = (await bindAsync.Should().ThrowAsync<InvalidOperationException>()).Which.Message;
        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        _thrown!.Message.Should().Be(expected);
    }

    // Minimal APIs leave a BindAsync parameter out of the API description; the members of ListQuery are no query parameters here either.
    [Fact]
    public void AnActionsListQuery_IsNoParameterOfTheApiDescription()
    {
        var groups = _app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups;

        groups.Items.SelectMany(group => group.Items).Should().Contain(api => api.RelativePath == "controller/sessions")
            .Which.ParameterDescriptions.Select(parameter => parameter.Name).Should().BeEmpty();
    }

    public async ValueTask InitializeAsync() =>
        (_app, _client) = await StartAsync(RecordExceptions, static dispatcher => new ListsController(dispatcher)).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    // Runs inside UseYafHttp, whose exception handler would otherwise hide what binding threw.
    private void RecordExceptions(WebApplication app) => app.Use(async (_, next) =>
    {
        try
        {
            await next().ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            _thrown = exception;
            throw;
        }
    });

    private Task<HttpResponseMessage> GetAsync(string path) =>
        _client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

    [Route("controller")]
    private sealed class ListsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
    {
        [HttpGet("sessions")]
        [ListQuery(Sort = ["title", "startsAt"])]
        public ContentResult List(ListQuery query) => Content($"{string.Join(' ', query.Sort)} {query.Limit}", "text/plain");

        [HttpGet("undeclared")]
        public ContentResult Undeclared(ListQuery query) => Content($"{query.Limit}", "text/plain");
    }
}
