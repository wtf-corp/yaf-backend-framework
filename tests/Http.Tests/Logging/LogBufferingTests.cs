using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Http.Logging;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Http.Tests.Logging;

// 12 §2 rule 8; plan 0020, T37. With Telemetry:LogBuffering:Enabled a request's Debug records are held back, written when the request fails
// and dropped when it succeeds; Warning and above are never held back. Each test runs a host of its own, with AddYafHttpLogging, which
// registers the buffer.
public sealed partial class LogBufferingTests
{
    private const string Category = "Http.Tests.Logging.LogBufferingTests";

    [Fact]
    public async Task Enabled_FailedRequest_FlushesItsDebugRecordsWithTheContextValues()
    {
        var records = await SendAsync(enabled: true, "/fail");

        var record = records.Should().ContainSingle(record => record.Id.Id == 9301).Subject;
        record.Level.Should().Be(LogLevel.Debug);
        record.GetStructuredStateValue("yaf.origin").Should().Be("http");
        record.GetStructuredStateValue("yaf.correlation_id").Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Enabled_SuccessfulRequest_DropsThem()
    {
        var records = await SendAsync(enabled: true, "/succeed");

        records.Should().NotContain(record => record.Id.Id == 9301);
    }

    [Fact]
    public async Task NotEnabled_DebugIsLoggedAsUsual()
    {
        var records = await SendAsync(enabled: false, "/succeed");

        records.Should().ContainSingle(record => record.Id.Id == 9301);
    }

    [Fact]
    public async Task Warning_IsNeverBuffered()
    {
        var records = await SendAsync(enabled: true, "/succeed");

        records.Should().ContainSingle(record => record.Id.Id == 9302).Which.Level.Should().Be(LogLevel.Warning);
    }

    [Fact]
    public void LogBufferingOptions_Defaults_AreValid()
    {
        var options = new LogBufferingOptions();

        new LogBufferingOptionsValidator().Validate(Options.DefaultName, options).Succeeded.Should().BeTrue();
        options.Enabled.Should().BeFalse();
    }

    [LoggerMessage(EventId = 9301, Level = LogLevel.Debug, Message = "Looking up the session")]
    private static partial void LookingUp(ILogger logger);

    [LoggerMessage(EventId = 9302, Level = LogLevel.Warning, Message = "The session is nearly full")]
    private static partial void NearlyFull(ILogger logger);

    // Sends one request to a host whose two anonymous endpoints write a Debug and a Warning record; /fail then throws. Returns the records
    // of this test's category.
    private static async Task<IReadOnlyList<FakeLogRecord>> SendAsync(bool enabled, string uri)
    {
        var host = new HttpTestHost(
            static app =>
            {
                app.MapGet("/succeed", static (ILoggerFactory loggers) =>
                {
                    Write(loggers);
                    return HttpResults.NoContent();
                }).AllowAnonymous();
                app.MapGet("/fail", static IResult (ILoggerFactory loggers) =>
                {
                    Write(loggers);
                    throw new InvalidOperationException("The session store is down.");
                }).AllowAnonymous();
            },
            services: static collection => collection.AddYafApplication(static _ => { }),
            configure: builder =>
            {
                builder.Configuration.AddInMemoryCollection([KeyValuePair.Create("Telemetry:LogBuffering:Enabled", (string?)(enabled ? "true" : "false"))]);
                builder.Logging.AddFakeLogging();
                builder.AddYafHttpLogging();
            });
        await using (host.ConfigureAwait(false))
        {
            await host.StartAsync().ConfigureAwait(false);
            using (var response = await host.Client.GetAsync(new Uri(uri, UriKind.Relative), TestContext.Current.CancellationToken).ConfigureAwait(false))
            {
                ((int)response.StatusCode).Should().Be(uri == "/fail" ? 500 : 204);
            }

            await host.StopAsync().ConfigureAwait(false);
            return [.. host.Services.GetFakeLogCollector().GetSnapshot().Where(static record => record.Category == Category)];
        }
    }

    private static void Write(ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger(Category);
        LookingUp(logger);
        NearlyFull(logger);
    }
}
