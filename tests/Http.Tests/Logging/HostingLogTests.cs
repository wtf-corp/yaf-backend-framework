using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Http;
using YAF.Testing;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Http.Tests.Logging;

// 12 §2 rule 3 (#1068): ASP.NET Core writes the request path and query in its hosting records and the path in the scope of every record of
// the request; AddYafHttp keeps both out, also when the app logs everything at Trace for its provider. The e-mail address is synthetic.
public sealed class HostingLogTests
{
    private const string Email = "attendee-0001@example.test";

    [Fact]
    public async Task AddYafHttp_PathAndQueryOfARequest_AreInNoLogRecord()
    {
        var logs = await SendAsync($"/attendees/{Email}?email={Email}", $"/nowhere/{Email}?email={Email}");

        logs.GetSnapshot().Should().NotBeEmpty();
        LogAssert.ContainsNo(logs, Email);
    }

    [Fact]
    public async Task AddYafHttp_ScopeOfARequest_KeepsTheRequestIdAndTheTraceId()
    {
        var logs = await SendAsync($"/attendees/{Email}");

        var scopes = logs.GetSnapshot()
            .SelectMany(static record => record.Scopes)
            .OfType<IEnumerable<KeyValuePair<string, object?>>>()
            .SelectMany(static scope => scope.Select(static property => property.Key))
            .ToList();
        scopes.Should().Contain(["RequestId", "TraceId"]).And.NotContain("RequestPath");
    }

    [Fact]
    public void AddYafHttp_HostingCategory_KeepsWarningsAndErrors()
    {
        var enabled = HostingEnabled(static _ => { }, LogLevel.Information, LogLevel.Warning);

        enabled.Should().Equal(false, true);
    }

    [Fact]
    public void AddYafHttp_AppTurnedAspNetCoreOff_StaysOff()
    {
        var enabled = HostingEnabled(static logging => logging.AddFilter("Microsoft.AspNetCore", LogLevel.None), LogLevel.Critical);

        enabled.Should().Equal(false);
    }

    // Whether hosting's logger is enabled at each level, in a host with the fake provider and the app's own rules.
    private static bool[] HostingEnabled(Action<ILoggingBuilder> configure, params LogLevel[] levels)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders().AddFakeLogging();
        configure(builder.Logging);
        builder.AddYafHttp();
        using var app = builder.Build();
        var hosting = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.AspNetCore.Hosting.Diagnostics");
        return [.. levels.Select(hosting.IsEnabled)];
    }

    // Sends each request to a host with one anonymous endpoint whose app logs every category at Trace for the fake provider, and returns
    // what that provider collected.
    private static async Task<FakeLogCollector> SendAsync(params string[] uris)
    {
        var host = new HttpTestHost(
            static app => app.MapGet("/attendees/{email}", static (string email) => HttpResults.NoContent()).AllowAnonymous(),
            services: static collection => collection.AddYafApplication(static _ => { }),
            configure: static builder =>
            {
                builder.Logging.AddFakeLogging().AddFilter<FakeLoggerProvider>(null, LogLevel.Trace);
                builder.Logging.Configure(static options => options.ActivityTrackingOptions = ActivityTrackingOptions.TraceId);
            });
        await using (host.ConfigureAwait(false))
        {
            await host.StartAsync().ConfigureAwait(false);
            foreach (var uri in uris)
            {
                using var response = await host.Client.GetAsync(new Uri(uri, UriKind.Relative), TestContext.Current.CancellationToken)
                    .ConfigureAwait(false);
            }

            await host.StopAsync().ConfigureAwait(false);
            return host.Services.GetFakeLogCollector();
        }
    }
}
