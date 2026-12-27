using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Core.Results;
using YAF.Http.Controllers;
using static Http.Controllers.Tests.SendTests;

namespace Http.Controllers.Tests;

// 08 §2: a controller action's endpoint describes the responses of the Send method it calls, with the value type of its request's result,
// as the typed results of a minimal API endpoint describe theirs, and a failure as the default response, a problem document.
public sealed class ResponseTypeTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    [Fact]
    public void AResultOfT_Gives200WithTAndTheProblemType()
    {
        Responses(nameof(ReportsController.Get)).Should().Contain((StatusCodes.Status200OK, typeof(SessionView), "application/json"))
            .And.BeEquivalentTo(MinimalResponses("/minimal/ok"));
        var problem = Description(nameof(ReportsController.Get)).SupportedResponseTypes
            .Should().ContainSingle(response => response.IsDefaultResponse).Which;
        problem.Type.Should().Be<ProblemDetails>();
        problem.ApiResponseFormats.Select(format => format.MediaType).Should().Equal("application/problem+json");
    }

    [Fact]
    public void AResult_Gives204()
    {
        Responses(nameof(ReportsController.Delete)).Should().Contain(response => response.Status == StatusCodes.Status204NoContent)
            .And.BeEquivalentTo(MinimalResponses("/minimal/no-content"));
        Responses(nameof(ReportsController.Publish)).Should().BeEquivalentTo(MinimalResponses("/minimal/no-content"));
    }

    [Fact]
    public void SendCreated_Gives201()
    {
        Responses(nameof(ReportsController.Create)).Should().Contain((StatusCodes.Status201Created, typeof(SessionView), "application/json"))
            .And.BeEquivalentTo(MinimalResponses("/minimal/created"));
    }

    [Fact]
    public void SendAccepted_Gives202()
    {
        Responses(nameof(ReportsController.Import)).Should().Contain((StatusCodes.Status202Accepted, typeof(SessionView), "application/json"))
            .And.BeEquivalentTo(MinimalResponses("/minimal/accepted"));
    }

    [Fact]
    public void TheApiExplorer_ShowsThem()
    {
        var create = Description(nameof(ReportsController.Create));

        create.SupportedResponseTypes.Should().Contain(response => response.StatusCode == StatusCodes.Status201Created
            && response.Type == typeof(SessionView));
        create.SupportedResponseTypes.Should().Contain(response => response.IsDefaultResponse && response.Type == typeof(ProblemDetails));
    }

    [Fact]
    public void AnActionsOwnProducesResponseType_Stays()
    {
        Description(nameof(ReportsController.Summary)).SupportedResponseTypes
            .Should().ContainSingle(response => response.StatusCode == StatusCodes.Status200OK).Which.Type.Should().Be<int>();
        Responses(nameof(ReportsController.Summary)).Should().NotContain(response => response.Type == typeof(SessionView));
        Description(nameof(ReportsController.Summary)).SupportedResponseTypes.Single(response => response.StatusCode == StatusCodes.Status200OK)
            .ApiResponseFormats.Select(format => format.MediaType).Should().NotContain("application/problem+json");
    }

    [Fact]
    public void AProducesWithoutAType_KeepsTheResponseType() =>
        Responses(nameof(ReportsController.Json)).Should().Contain((StatusCodes.Status200OK, typeof(SessionView), "application/json"));

    [Fact]
    public async Task AnAsyncActionOfAGenericBase_IsDescribedWithItsTypeArgument()
    {
        await DisposeAsync();
        (_app, _client) = await StartAsync(static _ => { }, static dispatcher => new SessionReadsController(dispatcher));

        Responses(nameof(SessionReadsController.Get)).Should().Contain((StatusCodes.Status200OK, typeof(SessionView), "application/json"));
    }

    public async ValueTask InitializeAsync() =>
        (_app, _client) = await StartAsync(MapMinimal, static dispatcher => new ReportsController(dispatcher)).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    // The minimal API endpoints whose typed results answer as the controller's Send methods do.
    private static void MapMinimal(WebApplication app)
    {
        var session = new SessionView(7, "Keynote");
        app.MapGet("/minimal/ok", () => (Results<Ok<SessionView>, ProblemHttpResult>)TypedResults.Ok(session));
        app.MapGet("/minimal/no-content", static () => (Results<NoContent, ProblemHttpResult>)TypedResults.NoContent());
        app.MapGet("/minimal/created", () => (Results<Created<SessionView>, ProblemHttpResult>)TypedResults.Created("/", session));
        app.MapGet("/minimal/accepted", () => (Results<Accepted<SessionView>, ProblemHttpResult>)TypedResults.Accepted("/", session));
    }

    private static IEnumerable<(int Status, Type? Type, string? ContentType)> Project(IEnumerable<IProducesResponseTypeMetadata> metadata) =>
        metadata.SelectMany(item => item.ContentTypes.DefaultIfEmpty().Select(contentType => (item.StatusCode, item.Type, contentType)));

    private List<(int Status, Type? Type, string? ContentType)> Responses(string action) =>
        [.. Project(Endpoints().Single(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.ActionName == action)
            .Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>())];

    private List<(int Status, Type? Type, string? ContentType)> MinimalResponses(string pattern) =>
        [.. Project(Endpoints().Single(endpoint => endpoint.RoutePattern.RawText == pattern)
            .Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>())];

    private IEnumerable<RouteEndpoint> Endpoints() => _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

    private ApiDescription Description(string action) =>
        _app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items.SelectMany(group => group.Items)
            .Single(description => description.ActionDescriptor is ControllerActionDescriptor controller && controller.ActionName == action);

    // A request that carries the result the dispatcher answers with.
    private sealed record Answer<T>(Result<T> Result) : IRequest<Result<T>>;

    private sealed record Answer(Result Result) : IRequest<Result>;

    [Route("reports")]
    private sealed class ReportsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
    {
        [HttpGet("sessions/{id}", Name = "GetReportedSession")]
        public Task<IActionResult> Get(int id, CancellationToken ct) => Send(new Answer<SessionView>(new SessionView(id, "Keynote")), ct);

        [HttpDelete("sessions/{id}")]
        public Task<IActionResult> Delete(int id, CancellationToken ct) => SendNoContent(new Answer(Result.Success()), ct);

        [HttpPost("sessions/{id}/publish")]
        public async Task<IActionResult> Publish(int id, CancellationToken ct)
        {
            await Task.Yield();
            return await Send(new Answer(Result.Success()), ct).ConfigureAwait(false);
        }

        [HttpPost("sessions")]
        public Task<IActionResult> Create(CancellationToken ct) =>
            SendCreated(new Answer<SessionView>(new SessionView(7, "Keynote")), "GetReportedSession", session => new { id = session.Id }, ct);

        [HttpPost("imports")]
        public Task<IActionResult> Import(CancellationToken ct) =>
            SendAccepted(new Answer<SessionView>(new SessionView(7, "Keynote")), "GetReportedSession", session => new { id = session.Id }, ct);

        [HttpGet("summary")]
        [ProducesResponseType<int>(StatusCodes.Status200OK)]
        public Task<IActionResult> Summary(CancellationToken ct) => Send(new Answer<SessionView>(new SessionView(7, "Keynote")), ct);

        [HttpGet("json")]
        [Produces("application/json")]
        public Task<IActionResult> Json(CancellationToken ct) => Send(new Answer<SessionView>(new SessionView(7, "Keynote")), ct);
    }

    // The state machine of an async action in a generic base is named open in [AsyncStateMachine]; its Send<T> depends on the base's T.
    private abstract class ReadController<T>(IDispatcher dispatcher) : YafControllerBase(dispatcher)
    {
        [HttpGet("{id}")]
        public async Task<IActionResult> Get(int id, CancellationToken ct) =>
            await Send(new Answer<T>(Result.Success(Read(id))), ct).ConfigureAwait(false);

        protected abstract T Read(int id);
    }

    [Route("reads")]
    private sealed class SessionReadsController(IDispatcher dispatcher) : ReadController<SessionView>(dispatcher)
    {
        protected override SessionView Read(int id) => new(id, "Keynote");
    }
}
