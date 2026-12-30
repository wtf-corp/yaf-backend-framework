using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application;

namespace Http.Tests.Tracing;

// 08 §3 row Tracing, 12 §1: traceresponse in the format of traceparent, from the request's Activity (research §9 of plan 0038). The
// listener of a test is process-wide; xUnit runs the tests of one class one after another, and no other class of this project adds one.
public sealed class TraceResponseTests
{
    private const string Header = "traceresponse";

    // The incoming traceparent of the W3C Trace Context examples.
    private const string IncomingTraceId = "0af7651916cd43dd8448eb211c80319c";
    private const string IncomingSpanId = "b7ad6b7169203331";

    [Fact]
    public async Task AResponse_CarriesTheTraceOfItsActivity()
    {
        using var listener = Listen();
        var host = new HttpTestHost(Map, AddServices);
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();

            using var response = await GetAsync(host, "/activity");

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var activity = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            activity.Should().MatchRegex("^00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$");
            Value(response).Should().Be(activity);
        }
    }

    [Fact]
    public async Task AnIncomingTraceparent_IsContinued()
    {
        using var listener = Listen();
        var host = new HttpTestHost(Map, AddServices);
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/activity", UriKind.Relative));
            request.Headers.Add("traceparent", $"00-{IncomingTraceId}-{IncomingSpanId}-01");

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);

            var activity = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Value(response).Should().Be(activity).And.StartWith($"00-{IncomingTraceId}-").And.NotContain(IncomingSpanId);
        }
    }

    [Fact]
    public async Task AProblemDocument_CarriesItToo()
    {
        using var listener = Listen();
        var host = new HttpTestHost(Map, AddServices);
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/failing", UriKind.Relative));
            request.Headers.Add("traceparent", $"00-{IncomingTraceId}-{IncomingSpanId}-01");

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);

            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            Value(response).Should().MatchRegex($"^00-{IncomingTraceId}-[0-9a-f]{{16}}-01$").And.NotContain(IncomingSpanId);
            (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(IncomingTraceId);
        }
    }

    [Fact]
    public async Task NoActivity_NoHeader()
    {
        // No listener, and hosting's logger is off: the platform starts an Activity for neither (research §9), so there is none.
        var host = new HttpTestHost(Map, AddServices, static builder =>
            builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();

            using var response = await GetAsync(host, "/activity");

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be("none");
            response.Headers.Contains(Header).Should().BeFalse();
        }
    }

    [Fact]
    public async Task NoCorrelationHeader_IsWritten()
    {
        using var listener = Listen();
        var host = new HttpTestHost(Map, AddServices);
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/activity", UriKind.Relative));
            request.Headers.Add("traceparent", $"00-{IncomingTraceId}-{IncomingSpanId}-01");

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);

            response.Headers.Contains(Header).Should().BeTrue();
            response.Headers.Select(static header => header.Key)
                .Concat(response.Content.Headers.Select(static header => header.Key))
                .Should().NotContain(static name => name.Equals("Request-Id", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("X-Correlation-", StringComparison.OrdinalIgnoreCase));
        }
    }

    // Samples every Activity of ASP.NET Core's hosting, and no other source, so that the client starts none.
    private static ActivityListener Listen()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "Microsoft.AspNetCore",
            Sample = static (ref _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static Task<HttpResponseMessage> GetAsync(HttpTestHost host, string path) =>
        host.Client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

    private static string Value(HttpResponseMessage response) =>
        string.Join(", ", response.Headers.TryGetValues(Header, out var values) ? values : []);

    // The request's execution context needs the application's accessor.
    private static void AddServices(IServiceCollection services) => services.AddYafApplication(static _ => { });

    private static string Fail() => throw new InvalidOperationException("Failed on purpose.");

    // Anonymous: these tests check the header, not authorization (08 §2). The endpoint answers with the id of the Activity it runs in.
    private static void Map(WebApplication app)
    {
        var anonymous = app.MapGroup(string.Empty).AllowAnonymous();
        anonymous.MapGet("/activity", static () => Activity.Current?.Id ?? "none");
        anonymous.MapGet("/failing", Fail);
    }
}
