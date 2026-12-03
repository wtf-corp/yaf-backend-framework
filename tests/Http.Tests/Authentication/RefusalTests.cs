using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace Http.Tests.Authentication;

// 08 §3 (errors) and 09 §3, §8: a refused authentication or authorization is a problem document with a code and a trace id, a 401 carries
// WWW-Authenticate (with insufficient_user_authentication for a step-up), and a refused token records authn.failed, never the token.
public sealed class RefusalTests : IAsyncDisposable
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private readonly InProcessIssuer _issuer = new();
    private readonly List<SecurityEvent> _events = [];
    private readonly HttpTestHost _host;

    public RefusalTests() => _host = new HttpTestHost(Map, AddServices, AddAuthentication);

    [Fact]
    public async Task NoToken_Is401AsAProblemWithACode()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/protected", token: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        response.Headers.WwwAuthenticate.Should().ContainSingle().Which.Scheme.Should().Be("Bearer");
        (await ProblemAsync(response)).GetProperty("code").GetString().Should().Be(AuthorizationErrors.Unauthenticated.Code);
    }

    [Fact]
    public async Task BadToken_RecordsAuthnFailedWithoutTheToken()
    {
        await _host.StartAsync();
        var token = _issuer.CreateToken(static token => token.Audience = "another-api");

        using var response = await SendAsync("/protected", token);
        await _host.StopAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.Should().ContainSingle().Which.ToString().Should().Be("Bearer error=\"invalid_token\"");
        (await ProblemAsync(response)).GetProperty("code").GetString().Should().Be(HttpErrors.InvalidToken.Code);
        var recorded = _events.Should().ContainSingle().Subject;
        (recorded.Type, recorded.Outcome, recorded.Reason)
            .Should().Be((SecurityEventTypes.AuthnFailed, SecurityEventOutcome.Failure, "SecurityTokenInvalidAudienceException"));
        var logged = _host.Logs.Entries.Should().ContainSingle(entry => entry.EventId.Id == 3002).Subject;
        (logged.Category, logged["ErrorCode"]).Should().Be(("YAF.Http.Authentication.BearerEvents", HttpErrors.InvalidToken.Code));
        _host.Logs.Entries.Where(entry => entry.Category.StartsWith("YAF.", StringComparison.Ordinal)).SelectMany(entry => entry.Values)
            .Should().NotContain(value => (value.Value as string ?? string.Empty).Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Forbidden_Is403AsAProblem()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/admin", _issuer.CreateToken());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await ProblemAsync(response)).GetProperty("code").GetString().Should().Be(AuthorizationErrors.Forbidden.Code);
    }

    [Fact]
    public async Task StepUp_Is401WithTheInsufficientAuthenticationChallenge()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/step-up", _issuer.CreateToken());

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.Should().ContainSingle()
            .Which.ToString().Should().Be("Bearer error=\"insufficient_user_authentication\"");
        (await ProblemAsync(response)).GetProperty("code").GetString().Should().Be(AuthorizationErrors.StepUpRequired.Code);
    }

    [Fact]
    public async Task Problem_HasATraceId()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/protected", token: null);

        (await ProblemAsync(response)).GetProperty("traceId").GetString().Should().Be(TraceId);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync().ConfigureAwait(false);
        _issuer.Dispose();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false);

    // The fixture handler of the step-up test: T13's refusal reaches HTTP as this failed result does.
    private static HttpResult StepUp(HttpContext context) => HttpResultMapper.ToResponse((Result)AuthorizationErrors.StepUpRequired, context);

    private static void Map(WebApplication app)
    {
        app.MapGet("/protected", static () => TypedResults.Ok()).RequireAuthorization();
        app.MapGet("/admin", static () => TypedResults.Ok()).RequireAuthorization(static policy => policy.RequireClaim("role", "admin"));
        app.MapGet("/step-up", StepUp).RequireAuthorization();
    }

    private void AddServices(IServiceCollection services) => services
        .AddSingleton<IPermissionEvaluator>(new NoGrants())
        .AddYafApplication(static _ => { })
        .AddSingleton<ISecurityEventRecorder>(new CapturingRecorder(_events));

    private async Task<HttpResponseMessage> SendAsync(string path, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Add("traceparent", $"00-{TraceId}-00f067aa0ba902b7-01");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await _host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private void AddAuthentication(WebApplicationBuilder builder)
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        });
        builder.AddYafHttp(http => http.AddAuthentication());
        builder.Services.Configure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = _issuer.MetadataHandler);
    }

    private sealed class NoGrants : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct) =>
            ValueTask.FromResult(false);

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(false);
    }

    private sealed class CapturingRecorder(List<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Add(securityEvent);
    }
}
