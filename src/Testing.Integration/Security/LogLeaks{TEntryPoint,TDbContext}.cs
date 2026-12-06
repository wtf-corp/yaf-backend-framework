using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Testing.Integration.Auth;
using Xunit;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The log leak suite (<c>15</c> §5; <c>12</c> §2, §3): the app's own requests, its <see cref="Probes"/>, carry new
/// <see cref="LeakMarkers"/>, synthetic personal data and a secret, and no marker may appear in a log record, a span attribute or a metric
/// tag of the factory's app; nor may the bearer token of the request.
/// </summary>
/// <remarks>
/// Each test sends every probe as a new user in a new tenant who holds <see cref="Permissions"/>, with a token of the factory's test issuer
/// and the tenant in the header. The test of the bearer token also sends the first probe with a token signed by another key, which the app
/// refuses. Log records are read from <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.Logs"/>, with
/// <see cref="LogAssert.ContainsNo"/>, and spans from <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.Spans"/>. The tags of
/// every metric the app records through its <see cref="IMeterFactory"/> while the probes run are copied as they are recorded. A failure names
/// the kind of marker and where it was found, never the value. All records count, ASP.NET Core's too: its hosting writes a request's path
/// and query in its <c>Request starting</c> record and the path in the scope of every record of the request, so a marker in a route or a
/// query is found there. Hosting writes its <c>Request finished</c> record and <c>http.server.request.duration</c> after the client has the
/// response, so the suite waits for both before it reads.
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogLogLeaks(CatalogApiHost host) : LogLeaks&lt;Program, CatalogDbContext&gt;(host), IClassFixture&lt;CatalogApiHost&gt;
/// {
///     protected override IReadOnlyCollection&lt;Permission&gt; Permissions => [Capabilities.Sessions["manage"]];
///
///     protected override IEnumerable&lt;HttpRequestMessage&gt; Probes(LeakMarkers markers)
///     {
///         var create = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/sessions", UriKind.Relative))
///         {
///             Content = JsonContent.Create(new { title = markers.Name, capacity = 12, format = "talk", price = 0m, currency = "EUR" }),
///         };
///         create.Headers.Add("X-Contact", markers.Email);
///         yield return create;
///     }
/// }
/// </code>
/// </example>
public abstract class LogLeaks<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private const string HostingCategory = "Microsoft.AspNetCore.Hosting.Diagnostics";
    private const int RequestFinishedEvent = 2;
    private const string RequestDuration = "http.server.request.duration";
    private static readonly TimeSpan s_finishing = TimeSpan.FromSeconds(10);

    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app the probes are sent to.</param>
    protected LogLeaks(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>Gets the permissions the probes need, granted to the suite's user in the suite's tenant; none by default.</summary>
    protected virtual IReadOnlyCollection<Permission> Permissions => [];

    /// <summary>Creates the requests that carry <paramref name="markers"/> to the app: in a body or a header, wherever the app takes personal
    /// data or secrets. Not in a route or a query, which ASP.NET Core's hosting writes to its own records (see the remarks).</summary>
    /// <param name="markers">The markers of this test.</param>
    /// <returns>At least one request, without a token or a tenant, which the suite adds; new ones at each call.</returns>
    protected abstract IEnumerable<HttpRequestMessage> Probes(LeakMarkers markers);

    /// <summary>No marker appears in a log record: its message, state, scopes or exception messages.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task MarkersAreInNoLogRecord() => NoMarkerInLogsAsync();

    private async Task NoMarkerInLogsAsync()
    {
        var markers = new LeakMarkers();

        await SendProbesAsync(markers).ConfigureAwait(false);

        foreach (var (kind, part) in markers.Parts)
        {
            InLogs($"the {kind} marker", part);
        }
    }

    /// <summary>No marker appears in a span of the app's <c>YAF.*</c> sources: its name, status, attributes, or its events.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task MarkersAreInNoSpanAttribute() => NoMarkerInSpansAsync();

    private async Task NoMarkerInSpansAsync()
    {
        var markers = new LeakMarkers();

        await SendProbesAsync(markers).ConfigureAwait(false);

        var found = _factory.Spans
            .SelectMany(span => markers.Parts.Where(marker => SpanTexts(span).Any(text => Has(text, marker.Part)))
                .Select(marker => $"the {marker.Kind} marker in span '{span.OperationName}' of '{span.Source.Name}'"))
            .ToList();
        Fail(found, "span");
    }

    /// <summary>No marker appears in a tag of a metric the app records while the probes run.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task MarkersAreInNoMetricTag() => NoMarkerInMetricTagsAsync();

    private async Task NoMarkerInMetricTagsAsync()
    {
        var markers = new LeakMarkers();
        var measurements = new ConcurrentQueue<(string Instrument, List<string> Tags)>();

        using (Listen(measurements))
        {
            var (_, requests) = await SendProbesAsync(markers).ConfigureAwait(false);
            await FinishedAsync(() => measurements.Count(measurement => measurement.Instrument == RequestDuration), requests, RequestDuration)
                .ConfigureAwait(false);
        }

        var found = measurements
            .SelectMany(measurement => measurement.Tags.Select(tag => (measurement.Instrument, Text: tag)))
            .SelectMany(tag => markers.Parts.Where(marker => Has(tag.Text, marker.Part))
                .Select(marker => $"the {marker.Kind} marker in a tag of '{tag.Instrument}'"))
            .Distinct()
            .ToList();
        Fail(found, "metric tag");
    }

    /// <summary>No log record holds the bearer token of a request, accepted or refused, nor its claims or its signature.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task BearerTokenIsInNoLogRecord() => NoBearerTokenInLogsAsync();

    private async Task NoBearerTokenInLogsAsync()
    {
        var refused = AttackTokens.OtherKey();

        var (accepted, _) = await SendProbesAsync(new LeakMarkers(), refused).ConfigureAwait(false);

        foreach (var (which, token) in new[] { ("accepted", accepted), ("refused", refused) })
        {
            InLogs($"the {which} bearer token", token);
            var segments = token.Split('.');
            InLogs($"the claims of the {which} bearer token", segments[1]);
            InLogs($"the signature of the {which} bearer token", segments[2]);
        }
    }

    // Sends every probe as a new user in a new tenant, the first also with the refused token if one is given, and waits for hosting's
    // records of them; returns the user's token and the number of requests.
    private async Task<(string Token, int Requests)> SendProbesAsync(LeakMarkers markers, string? refused = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var finished = RequestsFinished();
        var (user, tenant) = (UserId.New(), _factory.NewTenant());
        _factory.Auth.User(user).InTenant(tenant).With(Permissions);
        using var client = _factory.CreateClient().As(user, tenant);

        var sent = 0;
        foreach (var probe in Probes(markers))
        {
            using (probe)
            {
                using var response = await client.SendAsync(probe, ct).ConfigureAwait(false);
            }

            sent++;
        }

        if (sent == 0)
        {
            throw new YafAssertionException("Expected at least one probe; Probes returned none.");
        }

        if (refused is not null)
        {
            using var probe = Probes(markers).First();
            probe.Headers.Authorization = new AuthenticationHeaderValue("Bearer", refused);
            using var response = await client.SendAsync(probe, ct).ConfigureAwait(false);
        }

        var requests = sent + (refused is null ? 0 : 1);
        await FinishedAsync(() => RequestsFinished() - finished, requests, "'Request finished' records").ConfigureAwait(false);
        return (client.DefaultRequestHeaders.Authorization!.Parameter!, requests);
    }

    private int RequestsFinished() =>
        _factory.Logs.GetSnapshot().Count(record => record.Category == HostingCategory && record.Id.Id == RequestFinishedEvent);

    // Waits until count() reaches the number of requests: hosting writes these signals after the client has the response.
    private static Task FinishedAsync(Func<int> count, int requests, string what) => Eventually.Async(
        () => count() >= requests
            ? Task.CompletedTask
            : throw new YafAssertionException($"Expected {requests} {what} of the probes, but found {count()}."),
        s_finishing,
        TestContext.Current.CancellationToken);

    private void InLogs(string what, string value)
    {
        try
        {
            LogAssert.ContainsNo(_factory.Logs, value);
        }
        catch (YafAssertionException e)
        {
            throw new YafAssertionException($"Expected {what} in no log record. {e.Message}", e);
        }
    }

    // Copies the tags of every measurement of the host's meters as it is recorded: the tags exist only during the callback.
    private MeterListener Listen(ConcurrentQueue<(string Instrument, List<string> Tags)> measurements)
    {
        var meterFactory = _factory.Services.GetRequiredService<IMeterFactory>();
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, meterFactory))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<byte>((instrument, _, recorded, _) => Copy(measurements, instrument, recorded));
        listener.SetMeasurementEventCallback<short>((instrument, _, recorded, _) => Copy(measurements, instrument, recorded));
        listener.SetMeasurementEventCallback<int>((instrument, _, recorded, _) => Copy(measurements, instrument, recorded));
        listener.SetMeasurementEventCallback<long>((instrument, _, recorded, _) => Copy(measurements, instrument, recorded));
        listener.SetMeasurementEventCallback<float>((instrument, _, recorded, _) => Copy(measurements, instrument, recorded));
        listener.SetMeasurementEventCallback<double>((instrument, _, recorded, _) => Copy(measurements, instrument, recorded));
        listener.SetMeasurementEventCallback<decimal>((instrument, _, recorded, _) => Copy(measurements, instrument, recorded));
        listener.Start();
        return listener;
    }

    private static void Copy(
        ConcurrentQueue<(string, List<string>)> measurements, Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> recorded)
    {
        var tags = new List<string>(recorded.Length);
        foreach (var tag in recorded)
        {
            tags.Add($"{tag.Key}={Text(tag.Value)}");
        }

        measurements.Enqueue((instrument.Name, tags));
    }

    private static IEnumerable<string?> SpanTexts(Activity span) =>
    [
        span.OperationName,
        span.DisplayName,
        span.StatusDescription,
        .. span.TagObjects.Select(tag => $"{tag.Key}={Text(tag.Value)}"),
        .. span.Events.SelectMany(spanEvent => spanEvent.Tags.Select(tag => $"{tag.Key}={Text(tag.Value)}").Prepend(spanEvent.Name)),
    ];

    private static string? Text(object? value) => value switch
    {
        string text => text,
        System.Collections.IEnumerable values => string.Join(",", values.Cast<object?>().Select(Text)),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    private static bool Has(string? text, string value) => text?.Contains(value, StringComparison.OrdinalIgnoreCase) == true;

    private static void Fail(List<string> found, string where)
    {
        if (found.Count > 0)
        {
            throw new YafAssertionException($"Expected no marker in any {where}, but found {string.Join("; ", found)}.");
        }
    }
}
