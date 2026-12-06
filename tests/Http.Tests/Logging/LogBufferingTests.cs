using Http.Tests.ProblemDetails;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Http;
using YAF.Http.Logging;
using ErrorDescriptor = YAF.Core.Results.ErrorDescriptor;
using HttpResults = Microsoft.AspNetCore.Http.Results;
using Result = YAF.Core.Results.Result;

namespace Http.Tests.Logging;

// 12 §2 rule 8; plan 0020, T37; plan 0021, T11 (Q1 (a)). With Telemetry:LogBuffering:Enabled a request's Debug records are held back,
// written when the request ends with a status of 500 or above, whatever caused it, and dropped otherwise; Warning and above are never held back. Each test runs a host of its own, with AddYafHttpLogging, which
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
    public async Task Enabled_UnhandledException_WritesEachRecordOnce()
    {
        var records = await SendAsync(enabled: true, "/fail");

        records.Should().ContainSingle(record => record.Id.Id == 9301);
        records.Should().ContainSingle(record => record.Id.Id == 9302);
    }

    [Fact]
    public async Task Enabled_ServerErrorResult_FlushesItsDebugRecords()
    {
        var records = await SendAsync(enabled: true, "/failure");

        var record = records.Should().ContainSingle(record => record.Id.Id == 9301).Subject;
        record.Level.Should().Be(LogLevel.Debug);
        record.GetStructuredStateValue("yaf.origin").Should().Be("http");
    }

    [Fact]
    public async Task Enabled_UnavailableResult_FlushesThem()
    {
        var records = await SendAsync(enabled: true, "/unavailable");

        records.Should().ContainSingle(record => record.Id.Id == 9301);
    }

    [Fact]
    public async Task Enabled_ClientError_DropsThem()
    {
        var records = await SendAsync(enabled: true, "/invalid");

        records.Should().NotContain(record => record.Id.Id == 9301);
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

    // Sends one request to a host whose anonymous endpoints write a Debug and a Warning record; /fail then throws, /failure, /unavailable
    // and /invalid answer with a failed result (500, 503, 400). Returns the records of this test's category.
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
                app.MapGet("/failure", static (ILoggerFactory loggers, HttpContext context) => Answer(loggers, MapperErrors.Internal, context))
                    .AllowAnonymous();
                app.MapGet("/unavailable", static (ILoggerFactory loggers, HttpContext context) => Answer(loggers, MapperErrors.StoreDown, context))
                    .AllowAnonymous();
                app.MapGet("/invalid", static (ILoggerFactory loggers, HttpContext context) => Answer(loggers, MapperErrors.TitleRequired, context))
                    .AllowAnonymous();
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
                ((int)response.StatusCode).Should().Be(uri switch
                {
                    "/fail" or "/failure" => 500,
                    "/unavailable" => 503,
                    "/invalid" => 400,
                    _ => 204,
                });
            }

            await host.StopAsync().ConfigureAwait(false);
            return [.. host.Services.GetFakeLogCollector().GetSnapshot().Where(static record => record.Category == Category)];
        }
    }

    private static IResult Answer(ILoggerFactory loggers, ErrorDescriptor error, HttpContext context)
    {
        Write(loggers);
        return HttpResultMapper.ToResponse(Result.Failure(error.ToError()), context);
    }

    private static void Write(ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger(Category);
        LookingUp(logger);
        NearlyFull(logger);
    }
}
