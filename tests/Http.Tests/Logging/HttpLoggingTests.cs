using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Core.Classification;
using YAF.Http.Logging;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Http.Tests.Logging;

// 12 §2 rule 9. Each test runs a host of its own. The e-mail address is synthetic and must never reach a record of HTTP logging.
public sealed class HttpLoggingTests
{
    private const string Category = "Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware";

    private const string Email = "attendee-0001@example.test";

    [Fact]
    public async Task Enabled_RouteParameter_IsRedacted()
    {
        var records = await SendAsync(enabled: true, static _ => { }, HttpMethod.Get, $"/attendees/{Email}");

        records.Should().NotBeEmpty();
        records.Should().NotContain(record => record.Contains(Email, StringComparison.Ordinal));
    }

    [Fact]
    public async Task NotEnabled_LogsNothing()
    {
        var records = await SendAsync(enabled: false, static _ => { }, HttpMethod.Get, "/sessions/s-1");

        records.Should().BeEmpty();
    }

    [Fact]
    public async Task Enabled_BodyIsNeverLogged()
    {
        // The app asks for every field, and the endpoint reads the request body and echoes it; YAF takes both bodies out again.
        var records = await SendAsync(
            enabled: true,
            static services => services.Configure<HttpLoggingOptions>(static options => options.LoggingFields = HttpLoggingFields.All),
            HttpMethod.Post,
            "/sessions",
            static request => request.Content = new StringContent($"{{\"email\":\"{Email}\"}}", Encoding.UTF8, "application/json"));

        records.Should().NotBeEmpty();
        records.Should().NotContain(record => record.Contains(Email, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enabled_HeaderNotAllowListed_IsNotLogged()
    {
        var records = await SendAsync(
            enabled: true,
            static services => services.Configure<LoggingRedactionOptions>(
                static options => options.RequestHeadersDataClasses["X-Session-Format"] = YafTaxonomy.Public),
            HttpMethod.Get,
            "/sessions/s-1",
            static request =>
            {
                request.Headers.Add("X-Attendee-Email", Email);
                request.Headers.Add("X-Session-Format", "workshop");
            });

        records.Should().Contain(record => record.Contains("workshop", StringComparison.Ordinal));
        records.Should().NotContain(record => record.Contains(Email, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enabled_QueryString_IsDropped()
    {
        // The app asks for the query string; YAF drops it again.
        var records = await SendAsync(
            enabled: true,
            static services => services.Configure<HttpLoggingOptions>(
                static options => options.LoggingFields |= HttpLoggingFields.RequestQuery),
            HttpMethod.Get,
            $"/sessions/s-1?email={Email}");

        records.Should().NotBeEmpty();
        records.Should().NotContain(record => record.Contains(Email, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enabled_EndpointMetadataAsksForBodyAndQuery_NeitherIsLogged()
    {
        // The endpoint asks for every field with WithHttpLogging, which overrides HttpLoggingOptions; YAF takes the bodies and the query
        // string out again.
        var records = await SendAsync(
            enabled: true,
            static _ => { },
            HttpMethod.Post,
            $"/sessions/search?email={Email}",
            static request => request.Content = new StringContent($"{{\"email\":\"{Email}\"}}", Encoding.UTF8, "application/json"));

        records.Should().NotBeEmpty();
        records.Should().NotContain(record => record.Contains(Email, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enabled_RouteParameterOfAPublicMember_IsKept()
    {
        var records = await SendAsync(
            enabled: true,
            static services => services.Configure<LoggingRedactionOptions>(
                static options => options.RouteParameterDataClasses["sessionCode"] = YafTaxonomy.Public),
            HttpMethod.Get,
            "/sessions/s-0042");

        records.Should().Contain(record => record.Contains("sessions/s-0042", StringComparison.Ordinal));
    }

    // Sends one request to a host with four anonymous endpoints, and returns each record of HTTP logging as its message and its values.
    private static async Task<IReadOnlyList<string>> SendAsync(
        bool enabled, Action<IServiceCollection> services, HttpMethod method, string uri, Action<HttpRequestMessage>? prepare = null)
    {
        var host = new HttpTestHost(
            static app =>
            {
                app.MapGet("/attendees/{email}", static (string email) => HttpResults.NoContent()).AllowAnonymous();
                app.MapGet("/sessions/{sessionCode}", static (string sessionCode) => HttpResults.NoContent()).AllowAnonymous();
                app.MapPost("/sessions", static (JsonElement session) => HttpResults.Ok(session)).AllowAnonymous();
                app.MapPost("/sessions/search", static (JsonElement session) => HttpResults.Ok(session))
                    .WithHttpLogging(HttpLoggingFields.All)
                    .AllowAnonymous();
            },
            services: collection =>
            {
                collection.AddYafApplication(static _ => { });
                collection.AddSingleton<IRedactorProvider>(new PublicInClearRedactorProvider());
                services(collection);
            },
            configure: builder =>
            {
                builder.Logging.AddFakeLogging();
                if (enabled)
                {
                    builder.AddYafHttpLogging();
                }
            });
        await using (host.ConfigureAwait(false))
        {
            await host.StartAsync().ConfigureAwait(false);
            using (var request = new HttpRequestMessage(method, new Uri(uri, UriKind.Relative)))
            {
                prepare?.Invoke(request);
                using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
            }

            await host.StopAsync().ConfigureAwait(false);
            return [.. host.Services.GetFakeLogCollector().GetSnapshot()
                .Where(static record => record.Category == Category)
                .Select(static record => record.Message + " " + string.Join(" ", record.StructuredState ?? []))];
        }
    }

    // The policy of 11 §3 for these tests: public values in clear, anything else erased. YAF.Http does not reference YAF.Infrastructure,
    // whose AddYafRedaction registers the real one.
    private sealed class PublicInClearRedactorProvider : IRedactorProvider
    {
        public Redactor GetRedactor(DataClassificationSet classifications) => 
            classifications.Equals(new DataClassificationSet(YafTaxonomy.Public)) ? NullRedactor.Instance : ErasingRedactor.Instance;
    }
}
