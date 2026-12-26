using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http;
using YAF.Testing;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace Http.Tests;

// xUnit creates an instance per test, so each test has a host, and a log, of its own.
public sealed class ExceptionHandlerTests : IAsyncLifetime
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HttpTestHost _host;

    public ExceptionHandlerTests() => _host = new HttpTestHost(Map, AddServices);

    [Fact]
    public async Task MalformedJson_Is400WithMalformedCode()
    {
        using var body = new StringContent("{\"title\": ", Encoding.UTF8, "application/json");

        using var response = await _host.Client.PostAsync(new Uri("/sessions", UriKind.Relative), body, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await ProblemAsync(response)).GetProperty("code").GetString().Should().Be("core.request.malformed");
    }

    [Fact]
    public async Task UnhandledException_Is500WithGenericDetailAndTraceId()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/failing", UriKind.Relative));
        request.Headers.Add("traceparent", $"00-{TraceId}-00f067aa0ba902b7-01");

        using var response = await _host.Client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var problem = await ProblemAsync(response);
        problem.GetProperty("code").GetString().Should().Be("core.request.unhandled");
        problem.GetProperty("detail").GetString().Should().Be("An unexpected error occurred.");
        problem.GetProperty("traceId").GetString().Should().Be(TraceId);
    }

    [Fact]
    public void ErrorCatalog_ListsTheRequestCodes()
    {
        var errors = _host.Services.GetRequiredService<IErrorCatalogProvider>().Errors;

        errors.Where(entry => entry.DeclaringType == "YAF.Http.HttpErrors")
            .Select(entry => (entry.Descriptor.Code, entry.Descriptor.Kind))
            .Should().Equal(
                ("core.request.malformed", ErrorKind.Validation),
                ("core.request.unhandled", ErrorKind.Failure),
                ("core.tenant.malformed", ErrorKind.Validation),
                ("core.tenant.mismatch", ErrorKind.Validation),
                ("core.authentication.invalid_token", ErrorKind.Unauthenticated),
                ("core.request.rate_limited", ErrorKind.RateLimited),
                ("core.authentication.throttled", ErrorKind.RateLimited),
                ("core.request.if_match_required", ErrorKind.PreconditionFailed),
                ("core.idempotency.malformed_key", ErrorKind.Validation),
                ("core.request.unknown_query_parameter", ErrorKind.Validation),
                ("core.request.unknown_sort_field", ErrorKind.Validation));
    }

    [Fact]
    public async Task ClientCancelled_LogsNoError()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var sending = _host.Client.GetAsync(new Uri("/waiting", UriKind.Relative), cancel.Token);
        await _waiting.Task.ConfigureAwait(true);

        await cancel.CancelAsync();
        await sending.Awaiting(task => task).Should().ThrowAsync<OperationCanceledException>();
        await _host.StopAsync();

        _host.Logs.Entries.Should().NotContain(entry => entry.Level >= LogLevel.Warning && !IsHttpsPortWarning(entry));
    }

    [Fact]
    public async Task UnhandledExceptionInDispatchedHandler_IsLoggedOnceWithTheTraceId()
    {
        using var response = await _host.Client.PostAsync(new Uri("/sessions/archive", UriKind.Relative), null, TestContext.Current.CancellationToken);
        var traceId = (await ProblemAsync(response)).GetProperty("traceId").GetString();
        await _host.StopAsync();

        var logged = _host.Logs.Entries.Should().ContainSingle(entry => entry.Level >= LogLevel.Warning && !IsHttpsPortWarning(entry)).Subject;
        _host.Logs.Entries.Should().ContainSingle(entry => entry.Exception != null).Which.Should().BeSameAs(logged);
        (logged.Category, logged.Level, logged.EventId.Id, logged.EventId.Name)
            .Should().Be(("YAF.Http.YafExceptionHandler", LogLevel.Error, 3001, "Unhandled"));
        logged.Exception.Should().BeOfType<InvalidOperationException>();
        logged.Values.Select(value => value.Key).Should().BeEquivalentTo(["ExceptionType", "TraceId", "{OriginalFormat}"]);
        logged["ExceptionType"].Should().Be(typeof(InvalidOperationException).FullName);
        logged["TraceId"].Should().Be(traceId);
    }

    public ValueTask InitializeAsync() => _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    // The one warning these checks leave out (the owner's decision on #2147): the host runs in Production over plain HTTP with no
    // HTTPS port, so the redirect middleware warns that it cannot redirect.
    private static bool IsHttpsPortWarning(LogEntry entry) =>
        entry.Category == "Microsoft.AspNetCore.HttpsPolicy.HttpsRedirectionMiddleware" && entry.EventId.Name == "FailedToDeterminePort";

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false);

    // The endpoints are anonymous, so every request runs as one user of its own: the default pipeline's authorization step needs a
    // context, and the dispatched command is user-scoped.
    private static void AddServices(IServiceCollection services) => services
        .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
        .AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()))
        .AddYafApplication(application => application
            .AddHandlersFrom<ExceptionHandlerTests>()
            .UsePipeline(pipeline => pipeline.UseDefaults()));

    private static string Fail() => throw new InvalidOperationException("Connection to db-01.internal refused.");

    private static async Task<HttpResult> ArchiveAsync(IDispatcher dispatcher, HttpContext httpContext) => HttpResultMapper.ToResponse(
        await dispatcher.SendAsync(new ArchiveSessionHandler.Command(), httpContext.RequestAborted).ConfigureAwait(false), httpContext);

    // Anonymous: these tests check the exception handler, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private void Map(WebApplication app)
    {
        var anonymous = app.MapGroup(string.Empty).AllowAnonymous();
        anonymous.MapPost("/sessions", (JsonElement session) => TypedResults.Ok(session));
        anonymous.MapGet("/failing", Fail);
        anonymous.MapGet("/waiting", WaitForCancellationAsync);
        anonymous.MapPost("/sessions/archive", ArchiveAsync);
    }

    private async Task WaitForCancellationAsync(CancellationToken ct)
    {
        _waiting.SetResult();
        await new TaskCompletionSource().Task.WaitAsync(ct).ConfigureAwait(false);
    }
}
