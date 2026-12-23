using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http;
using YAF.Http.Controllers;

namespace Http.Controllers.Tests;

// 08 §2: Send* answers through HttpResultMapper, as a minimal API endpoint does. xUnit creates an instance, so a host, per test.
public sealed class SendTests : IAsyncLifetime
{
    private const string Session = """{"id":7,"title":"Keynote"}""";
    private static readonly SessionView s_session = new(7, "Keynote");

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    [Fact]
    public async Task Send_AnswersAsTheResultMapperDoes()
    {
        using var controller = await SendAsync(HttpMethod.Get, "/controller/session");
        using var minimal = await SendAsync(HttpMethod.Get, "/minimal/session");

        controller.StatusCode.Should().Be(HttpStatusCode.OK).And.Be(minimal.StatusCode);
        controller.Content.Headers.ContentType.Should().Be(minimal.Content.Headers.ContentType);
        (await BodyAsync(controller)).Should().Be(await BodyAsync(minimal)).And.Be(Session);
    }

    [Fact]
    public async Task SendCreated_SetsTheLocationFromTheRouteName()
    {
        using var response = await SendAsync(HttpMethod.Post, "/controller/sessions");

        await ShouldPointAtTheSessionAsync(response, HttpStatusCode.Created);
    }

    [Fact]
    public async Task SendAccepted_Is202()
    {
        using var response = await SendAsync(HttpMethod.Post, "/controller/imports");

        await ShouldPointAtTheSessionAsync(response, HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task SendNoContent_Is204()
    {
        using var response = await SendAsync(HttpMethod.Delete, "/controller/sessions/7");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await BodyAsync(response)).Should().BeEmpty();
    }

    [Fact]
    public async Task AFailure_IsTheProblemDocument()
    {
        using var controller = await SendAsync(HttpMethod.Get, "/controller/missing");
        using var minimal = await SendAsync(HttpMethod.Get, "/minimal/missing");

        controller.StatusCode.Should().Be(HttpStatusCode.NotFound).And.Be(minimal.StatusCode);
        controller.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = JsonElement.Parse(await BodyAsync(controller));
        var expected = JsonElement.Parse(await BodyAsync(minimal));
        problem.GetProperty("code").GetString().Should().Be(SendErrors.SessionNotFound.Code).And.Be(expected.GetProperty("code").GetString());
        problem.EnumerateObject().Select(member => member.Name).Should().Equal(expected.EnumerateObject().Select(member => member.Name));
    }

    public async ValueTask InitializeAsync() =>
        (_app, _client) = await StartAsync(MapMinimal, static dispatcher => new SessionsController(dispatcher)).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    // A loopback host with AddYafHttp, AddYafControllers and UseYafHttp, which needs authentication and a privilege source (09 §3): the
    // in-process issuer's settings of Http.Tests, the execution context of AddYafApplication and a source that grants nothing. These tests
    // check responses, not authentication, so the endpoints allow anonymous callers. The controller is internal, so it is listed by hand
    // and the container creates it with create.
    internal static async Task<(WebApplication App, HttpClient Client)> StartAsync<TController>(
        Action<WebApplication> map, Func<IDispatcher, TController> create)
        where TController : ControllerBase
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0")
            .UseSetting(WebHostDefaults.HttpPortsKey, string.Empty)
            .UseSetting(WebHostDefaults.HttpsPortsKey, string.Empty);
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = "https://issuer.example.test/",
            ["Auth:Jwt:Audiences:0"] = "conference-api",
        });
        builder.AddYafHttp(static http => http.AddAuthentication());
        builder.Services.AddSingleton<IPrivilegeSource>(new NoGrants());
        builder.Services.AddYafApplication(static _ => { });
        builder.Services.AddSingleton<IDispatcher>(new AnsweringDispatcher());
        builder.Services.AddTransient(services => create(services.GetRequiredService<IDispatcher>()));
        builder.Services.AddYafControllers()
            .ConfigureApplicationPartManager(parts => parts.FeatureProviders.Add(new OneController(typeof(TController))))
            .AddControllersAsServices();
        var app = builder.Build();
        app.UseYafHttp();
        app.MapControllers().AllowAnonymous();
        map(app);
        await app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.Single()) });
    }

    internal static Task<string> BodyAsync(HttpResponseMessage response) => response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    private static void MapMinimal(WebApplication app)
    {
        app.MapGet("/minimal/session", static (HttpContext http) => HttpResultMapper.ToResponse(Result.Success(s_session), http)).AllowAnonymous();
        app.MapGet("/minimal/missing", static (HttpContext http) => HttpResultMapper.ToResponse<SessionView>(SendErrors.SessionNotFound, http))
            .AllowAnonymous();
    }

    private static async Task ShouldPointAtTheSessionAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        response.StatusCode.Should().Be(status);
        response.Headers.Location.Should().Be(new Uri("/controller/sessions/7", UriKind.Relative));
        (await BodyAsync(response).ConfigureAwait(false)).Should().Be(Session);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        return await _client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    internal sealed record SessionView(int Id, string Title);

    // A request that carries the result the dispatcher answers with.
    private sealed record Answer<T>(Result<T> Result) : IRequest<Result<T>>;

    private sealed record Answer(Result Result) : IRequest<Result>;

    [Route("controller")]
    private sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
    {
        [HttpGet("session")]
        public Task<IActionResult> Get(CancellationToken ct) => Send(new Answer<SessionView>(s_session), ct);

        [HttpGet("missing")]
        public Task<IActionResult> Missing(CancellationToken ct) => Send(new Answer<SessionView>(SendErrors.SessionNotFound), ct);

        [HttpGet("sessions/{id}", Name = "GetSessionById")]
        public Task<IActionResult> GetById(int id, CancellationToken ct) => Send(new Answer<SessionView>(s_session with { Id = id }), ct);

        [HttpPost("sessions")]
        public Task<IActionResult> Create(CancellationToken ct) =>
            SendCreated(new Answer<SessionView>(s_session), "GetSessionById", session => new { id = session.Id }, ct);

        [HttpPost("imports")]
        public Task<IActionResult> Import(CancellationToken ct) =>
            SendAccepted(new Answer<SessionView>(s_session), "GetSessionById", session => new { id = session.Id }, ct);

        [HttpDelete("sessions/{id}")]
        public Task<IActionResult> Delete(int id, CancellationToken ct) => SendNoContent(new Answer(Result.Success()), ct);
    }

    private sealed class AnsweringDispatcher : IDispatcher
    {
        public ValueTask<TResult> SendAsync<TResult>(IRequest<TResult> request, CancellationToken ct = default) =>
            ValueTask.FromResult((TResult)request.GetType().GetProperty("Result")!.GetValue(request)!);

        public IAsyncEnumerable<TItem> StreamAsync<TItem>(IStreamQuery<TItem> query, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoGrants : IPrivilegeSource
    {
        public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(new HashSet<PermissionGrant>());
    }

    private sealed class OneController(Type controller) : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature) => feature.Controllers.Add(controller.GetTypeInfo());
    }
}

internal abstract class SendErrors : IErrorCatalog
{
    public static readonly ErrorDescriptor SessionNotFound = Error.NotFound("The session does not exist.");
}
