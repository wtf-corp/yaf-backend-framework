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
public sealed partial class HostingLogTests
{
    private const string Email = "attendee-0001@example.test";
    private const string HostingCategory = "Microsoft.AspNetCore.Hosting.Diagnostics";
    private const string RoutingCategory = "Microsoft.AspNetCore.Routing.Matching.DfaMatcher";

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
        var enabled = HostingEnabled(HostingCategory, static _ => { }, LogLevel.Information, LogLevel.Warning);

        enabled.Should().Equal(false, true);
    }

    [Fact]
    public void AddYafHttp_AppTurnedAspNetCoreOff_StaysOff()
    {
        var enabled = HostingEnabled(
            HostingCategory, static logging => logging.AddFilter("Microsoft.AspNetCore", LogLevel.None), LogLevel.Critical);

        enabled.Should().Equal(false);
    }

    // #1077: YAF's rule for hosting's category takes the level of the app's rule that LoggerRuleSelector would choose, wildcard included.
    [Fact]
    public async Task AppWildcardRuleAtNone_KeepsHostingOff()
    {
        var logs = await SendAsync(
            static logging => logging.AddFilter<FakeLoggerProvider>("Microsoft.AspNetCore.*", LogLevel.None), "/hosting-warning");

        logs.GetSnapshot().Should().NotContain(static record => record.Category == HostingCategory);
    }

    // #1077: the filter function of the app's rule that would apply carries over to YAF's rule for hosting's category.
    [Fact]
    public async Task AppFilterFunction_StillApplies()
    {
        var logs = await SendAsync(
            static logging => logging.AddFilter<FakeLoggerProvider>("Microsoft.AspNetCore", static _ => false), "/hosting-warning");

        logs.GetSnapshot().Should().NotContain(static record => record.Category == HostingCategory);
    }

    [Fact]
    public async Task AppWithoutRuleForHosting_KeepsTheHostingWarning()
    {
        var logs = await SendAsync("/hosting-warning");

        logs.GetSnapshot().Should().ContainSingle(static record => record.Category == HostingCategory)
            .Which.Level.Should().Be(LogLevel.Warning);
    }

    // #1125 item 1: the text before a rule's '*' and the text after it may overlap, so an app rule can be longer than the category it
    // matches. YAF's rule is the longest that can match and is added last, so no app rule beats it.
    [Fact]
    public void AppRuleLongerThanTheHostingCategory_KeepsInformationOff()
    {
        var enabled = HostingEnabled(
            HostingCategory,
            static logging => logging.AddFilter<FakeLoggerProvider>("Microsoft.AspNetCore.Hosting.Diagnostics*", LogLevel.Trace),
            LogLevel.Information,
            LogLevel.Warning);

        enabled.Should().Equal(false, true);
    }

    [Fact]
    public void AppRuleOfTheLongestMatchingLength_KeepsInformationOff()
    {
        var enabled = HostingEnabled(
            HostingCategory,
            static logging => logging.AddFilter<FakeLoggerProvider>($"{HostingCategory}*{HostingCategory}", LogLevel.Trace),
            LogLevel.Information,
            LogLevel.Warning);

        enabled.Should().Equal(false, true);
    }

    [Fact]
    public void AppRuleLongerThanTheRoutingCategory_KeepsDebugOff()
    {
        var enabled = HostingEnabled(
            RoutingCategory,
            static logging => logging.AddFilter<FakeLoggerProvider>("Microsoft.AspNetCore.Routing.Matching.DfaMatcher*r", LogLevel.Trace),
            LogLevel.Debug,
            LogLevel.Information);

        enabled.Should().Equal(false, true);
    }

    [Fact]
    public async Task AppRuleLongerThanTheCategory_PathAndQueryAreInNoLogRecord()
    {
        var logs = await SendAsync(
            static logging => logging.AddFilter<FakeLoggerProvider>("Microsoft.AspNetCore.Hosting.Diagnostics*s", LogLevel.Trace),
            $"/attendees/{Email}?email={Email}");

        logs.GetSnapshot().Should().NotBeEmpty();
        LogAssert.ContainsNo(logs, Email);
    }

    // #1125 item 2: the selector matches a provider's rules under its full type name and its alias ("Fake"), so the app's rule under the
    // alias beats its rule under the full name here, and YAF's rule keeps it.
    [Fact]
    public void AppRulesNamingTheProviderByAliasAndFullName_KeepHostingOff()
    {
        var enabled = HostingEnabled(
            HostingCategory,
            static logging => AddRule(logging, "Fake", LogLevel.None, filter: null).AddFilter<FakeLoggerProvider>(null, LogLevel.Trace),
            LogLevel.Warning);

        enabled.Should().Equal(false);
    }

    [Fact]
    public void AppFilterFunctionUnderTheAlias_StillApplies()
    {
        var enabled = HostingEnabled(
            HostingCategory,
            static logging => AddRule(logging, "Fake", level: null, static (_, _, _) => false)
                .AddFilter<FakeLoggerProvider>(null, LogLevel.Trace),
            LogLevel.Warning);

        enabled.Should().Equal(false);
    }

    [Fact]
    public void AppRuleUnderTheAliasOnly_StillApplies()
    {
        var enabled = HostingEnabled(
            HostingCategory, static logging => AddRule(logging, "Fake", LogLevel.None, filter: null), LogLevel.Warning);

        enabled.Should().Equal(false);
    }

    [LoggerMessage(EventId = 9401, Level = LogLevel.Warning, Message = "A hosting warning")]
    private static partial void HostingWarning(ILogger logger);

    // An app rule for "Microsoft.AspNetCore" under a provider name of the test's choice, which no AddFilter overload takes.
    private static ILoggingBuilder AddRule(
        ILoggingBuilder logging, string provider, LogLevel? level, Func<string?, string?, LogLevel, bool>? filter)
    {
        logging.Services.Configure<LoggerFilterOptions>(
            options => options.Rules.Add(new LoggerFilterRule(provider, "Microsoft.AspNetCore", level, filter)));
        return logging;
    }

    // Whether the category's logger is enabled at each level, in a host with the fake provider and the app's own rules.
    private static bool[] HostingEnabled(string category, Action<ILoggingBuilder> configure, params LogLevel[] levels)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders().AddFakeLogging();
        configure(builder.Logging);
        builder.AddYafHttp();
        using var app = builder.Build();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);
        return [.. levels.Select(logger.IsEnabled)];
    }

    private static Task<FakeLogCollector> SendAsync(params string[] uris) => SendAsync(static _ => { }, uris);

    // Sends each request to a host with two anonymous endpoints, the second writing a warning in hosting's category, whose app logs every
    // category at Trace for the fake provider and then adds its own rules, and returns what that provider collected.
    private static async Task<FakeLogCollector> SendAsync(Action<ILoggingBuilder> rules, params string[] uris)
    {
        var host = new HttpTestHost(
            static app =>
            {
                app.MapGet("/attendees/{email}", static (string email) => HttpResults.NoContent()).AllowAnonymous();
                app.MapGet("/hosting-warning", static (ILoggerFactory loggers) =>
                {
                    HostingWarning(loggers.CreateLogger(HostingCategory));
                    return HttpResults.NoContent();
                }).AllowAnonymous();
            },
            services: static collection => collection.AddYafApplication(static _ => { }),
            configure: builder =>
            {
                builder.Logging.AddFakeLogging().AddFilter<FakeLoggerProvider>(null, LogLevel.Trace);
                rules(builder.Logging);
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
