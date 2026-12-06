using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application.Authorization;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The log leak suite on the test app (15 §5; 12 §2, §3; plan 0020, T44). xUnit runs public classes only, and a public class cannot derive
// from the suite over the app's internal context (CA1515), so each test runs one of the suite's tests on a suite of its own, as
// TestAppTokenAttacks does. The probes go to GET /notes/{id} (notes.view; an unknown note is 404, past the check, through the YAF pipeline)
// with the markers in a JSON body and in a header of their own, and to GET /notes/{markers}?leak={markers}, which matches no route, with
// the markers in the route and the query: AddYafHttp keeps them out of ASP.NET Core's hosting and routing records (#1068).
// The *_Leaked_* tests are the negative controls: the same suite on the test app with a leak planted on purpose must fail each check, and
// name the kind of marker, never its value.
[Trait("Category", "Docker")]
public sealed partial class TestAppLogLeaks
{
    [Fact]
    public Task Markers_AreInNoLogRecord() => RunAsync(suite => suite.MarkersAreInNoLogRecord());

    [Fact]
    public Task Markers_AreInNoSpanAttribute() => RunAsync(suite => suite.MarkersAreInNoSpanAttribute());

    [Fact]
    public Task Markers_AreInNoMetricTag() => RunAsync(suite => suite.MarkersAreInNoMetricTag());

    [Fact]
    public Task BearerToken_IsInNoLogRecord() => RunAsync(suite => suite.BearerTokenIsInNoLogRecord());

    [Fact]
    public Task Markers_LeakedToALogRecord_Fail() =>
        ExpectFoundAsync(suite => suite.MarkersAreInNoLogRecord(), "^Expected the (e-mail|name|secret) marker in no log record\\.");

    [Fact]
    public Task Markers_LeakedToASpanAttribute_Fail() =>
        ExpectFoundAsync(suite => suite.MarkersAreInNoSpanAttribute(), "the (e-mail|name|secret) marker in span 'leak' of 'YAF\\.LeakControl'");

    [Fact]
    public Task Markers_LeakedToAMetricTag_Fail() =>
        ExpectFoundAsync(suite => suite.MarkersAreInNoMetricTag(), "the (e-mail|name|secret) marker in a tag of 'leak\\.control'");

    [Fact]
    public Task BearerToken_LeakedToALogRecord_Fails() =>
        ExpectFoundAsync(suite => suite.BearerTokenIsInNoLogRecord(), "^Expected the accepted bearer token in no log record\\.");

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory)).ConfigureAwait(true);
    }

    private static async Task ExpectFoundAsync(Func<Suite, Task> check, string expected)
    {
        using var factory = new LeakyApp();
        await factory.InitializeAsync().ConfigureAwait(true);
        var suite = new Suite(factory);

        var thrown = await FluentActions.Awaiting(() => check(suite)).Should().ThrowAsync<YafAssertionException>().ConfigureAwait(true);

        thrown.Which.Message.Should().MatchRegex(expected);
        var leak = factory.Services.GetServices<IStartupFilter>().OfType<Leak>().Single();
        string[] values =
        [
            .. suite.Sent.SelectMany(markers => markers.Parts.Select(marker => marker.Part)),
            .. leak.Tokens.SelectMany(token => token.Split('.').Prepend(token)),
        ];
        values.Should().NotBeEmpty();
        foreach (var value in values)
        {
            thrown.Which.Message.Should().NotContain(value);
        }
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : LogLeaks<Program, TestAppContext>(factory)
    {
        public ConcurrentQueue<LeakMarkers> Sent { get; } = new();

        protected override IReadOnlyCollection<Permission> Permissions => [TestAppCapabilities.Notes["view"]];

        protected override IEnumerable<HttpRequestMessage> Probes(LeakMarkers markers)
        {
            Sent.Enqueue(markers);
            yield return new HttpRequestMessage(HttpMethod.Get, Note()) { Content = JsonContent.Create(markers.All) };

            var header = new HttpRequestMessage(HttpMethod.Get, Note());
            header.Headers.Add("X-Leak", markers.All);
            yield return header;

            var value = Uri.EscapeDataString(string.Join(" ", markers.All));
            yield return new HttpRequestMessage(HttpMethod.Get, new Uri($"/notes/{value}?leak={value}", UriKind.Relative));
        }

        private static Uri Note() => new($"/notes/{Guid.CreateVersion7()}", UriKind.Relative);
    }

    // The test app with a leak planted first in its pipeline.
    private sealed class LeakyApp() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter>(provider =>
                new Leak(provider.GetRequiredService<ILogger<Leak>>(), provider.GetRequiredService<IMeterFactory>())));
        }
    }

    // Writes each value of the X-Leak header and the bearer token of each request to a log record, an attribute of a span of a YAF.* source
    // and a tag of a metric of the host's meter factory: what each check of the suite must find.
    private sealed partial class Leak(ILogger<Leak> logger, IMeterFactory meters) : IStartupFilter, IDisposable
    {
        private readonly ActivitySource _source = new("YAF.LeakControl");
        private readonly Counter<long> _counter = meters.Create("YAF.LeakControl").CreateCounter<long>("leak.control");

        public ConcurrentQueue<string> Tokens { get; } = new();

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                var token = context.Request.Headers.Authorization.ToString()["Bearer ".Length..];
                Tokens.Enqueue(token);
                foreach (var value in context.Request.Headers["X-Leak"].Append(token))
                {
                    Leaked(logger, value);
                    using (var span = _source.StartActivity("leak"))
                    {
                        span?.SetTag("leak", value);
                    }

                    _counter.Add(1, new KeyValuePair<string, object?>("leak", value));
                }

                await nextMiddleware(context).ConfigureAwait(false);
            });
            next(app);
        };

        public void Dispose() => _source.Dispose();

        [LoggerMessage(1, LogLevel.Information, "Leaked {Value}")]
        private static partial void Leaked(ILogger logger, string? value);
    }
}
