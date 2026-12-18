using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Telemetry;

// The telemetry of one catalog command over HTTP (12 §9 items 1 to 3, the part M5 proves; 16 §3, telemetry row): its spans, its log
// records and the security counter, read from the collection's host (15 §3.2). The command carries a correlation id of its own in its
// baggage (12 §1), so that its spans are told apart from those of the other tests of the collection; its records are those written inside
// its spans, found by the span id that ASP.NET Core's activity tracking puts in every record's scopes.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class TelemetryTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();
    private readonly CorrelationId _correlationId = CorrelationId.New();

    public TelemetryTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task CreateSession_SpanTreeIsRequestThenUnitOfWorkThenDomainEventAsync()
    {
        var spansBefore = _app.Spans.Count;

        await CreateSessionAsync().ConfigureAwait(true);

        var spans = SpansOfTheCommand(spansBefore);
        var request = spans.Should().ContainSingle(span => span.OperationName == TelemetryCatalog.RequestSpan).Which;
        var unitOfWork = spans.Should().ContainSingle(span => span.OperationName == TelemetryCatalog.UnitOfWorkSpan).Which;
        var domainEvent = spans.Should().ContainSingle(span => span.OperationName == TelemetryCatalog.DomainEventSpan).Which;
        request.DisplayName.Should().Be($"{TelemetryCatalog.RequestSpan} {nameof(CreateSessionCommand)}");
        unitOfWork.ParentSpanId.Should().Be(request.SpanId);
        domainEvent.ParentSpanId.Should().Be(unitOfWork.SpanId);
        domainEvent.DisplayName.Should().Be($"{TelemetryCatalog.DomainEventSpan} SessionCreated");
    }

    [Fact]
    public async Task CreateSession_EverySpanAndRecordCarriesTheCorrelationIdAsync()
    {
        // The count takes every span of the host, so that no send span of an earlier test's event may end inside it.
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
        var spansBefore = _app.Spans.Count;
        var recordsBefore = _app.Logs.Count;

        await CreateSessionAsync().ConfigureAwait(true);

        var spans = _app.Spans.Skip(spansBefore).ToList();
        var records = RecordsInside(spans, recordsBefore);
        spans.Should().HaveCount(3).And.OnlyContain(span => span.GetTagItem("yaf.correlation_id") as string == _correlationId.ToString());
        records.Should().NotBeEmpty().And.OnlyContain(record => ScopeValue(record, "yaf.correlation_id") == _correlationId.ToString());
    }

    [Fact]
    public async Task CreateSession_NoClassifiedValueInAnyAttributeOrRecordAsync()
    {
        var spansBefore = _app.Spans.Count;

        var token = await CreateSessionAsync().ConfigureAwait(true);

        var attributes = _app.Spans.Skip(spansBefore).SelectMany(span => span.TagObjects).Select(tag => $"{tag.Key}={tag.Value}").ToList();
        attributes.Should().NotBeEmpty().And.NotContain(attribute => attribute.Contains(token, StringComparison.Ordinal)
            || attribute.Contains(_organiser.ToString(), StringComparison.Ordinal));
        LogAssert.ContainsNo(_app.Logs, token);
        LogAssert.ContainsNo(_app.Logs, _organiser.ToString());
    }

    [Fact]
    public async Task CreateSession_ClearUserIdIsInNoRecordAsync()
    {
        var spansBefore = _app.Spans.Count;
        var recordsBefore = _app.Logs.Count;

        await CreateSessionAsync().ConfigureAwait(true);

        var principals = RecordsInside(_app.Spans.Skip(spansBefore), recordsBefore).Select(record => ScopeValue(record, "yaf.principal")).ToList();
        principals.Should().NotBeEmpty().And.OnlyContain(principal => principal != null && principal.StartsWith("user:", StringComparison.Ordinal));
        LogAssert.ContainsNo(_app.Logs, _organiser.ToString());
    }

    [Fact]
    public async Task RefusedToken_CountsASecurityEventAsync()
    {
        // The host's audit sealer, outbox relay, three job runners and cron trigger each record elevation.started (reasons audit-sealer,
        // outbox-relay, job-runner and cron-trigger), as the system principal, once when they start, the sealer once it holds its lock (05 §4,
        // §7; 07 §1.1, §3, §4): the collector is created after all of them, so that it counts the refusal alone.
        await Eventually.Async(
                () =>
                {
                    _app.SecurityEvents.Should().Contain(e => IsElevationStartedBySystem(e, "audit-sealer"));
                    _app.SecurityEvents.Should().Contain(e => IsElevationStartedBySystem(e, "outbox-relay"));
                    _app.SecurityEvents.Count(e => IsElevationStartedBySystem(e, "job-runner")).Should().BeGreaterThanOrEqualTo(3);
                    _app.SecurityEvents.Should().Contain(e => IsElevationStartedBySystem(e, "cron-trigger"));
                    return Task.CompletedTask;
                },
                TimeSpan.FromSeconds(10),
                _ct)
            .ConfigureAwait(true);
        using var securityEvents = new MetricCollector<long>(
            _app.Services.GetRequiredService<IMeterFactory>(), TelemetryCatalog.InfrastructureSource, TelemetryCatalog.SecurityEventsMetric);
        using var client = _app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ForgedToken());

        using var response = await client.PostAsJsonAsync("/api/v1/sessions", Command(), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var counted = securityEvents.GetMeasurementSnapshot().Should().ContainSingle().Which;
        counted.Value.Should().Be(1);
        counted.Tags["type"].Should().Be(SecurityEventTypes.AuthnFailed);
    }

    private static bool IsElevationStartedBySystem(SecurityEvent e, string reason) =>
        e.Type == SecurityEventTypes.ElevationStarted && e.Actor != null && e.Actor.Kind == PrincipalKind.System && e.Reason == reason;

    private static CreateSessionCommand Command() => new("Event storming", 12, "workshop", 120m, "EUR");

    // Sends the command as the organiser, with the test's correlation id in the baggage, and returns the bearer token it was sent with.
    private async Task<string> CreateSessionAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/sessions", UriKind.Relative))
        {
            Content = JsonContent.Create(Command()),
        };
        request.Headers.Add("baggage", $"yaf.correlation_id={_correlationId}");

        using var response = await client.SendAsync(request, _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return client.DefaultRequestHeaders.Authorization!.Parameter!;
    }

    // The organiser's token of the test issuer with the signature of another user's token: signed, but not over its own content.
    private string ForgedToken()
    {
        using var organiser = _app.CreateClient().As(_organiser, _tenant);
        using var someoneElse = _app.CreateClient().As(UserId.New());
        var token = organiser.DefaultRequestHeaders.Authorization!.Parameter!;
        var other = someoneElse.DefaultRequestHeaders.Authorization!.Parameter!;
        return token[..token.LastIndexOf('.', StringComparison.Ordinal)] + other[other.LastIndexOf('.', StringComparison.Ordinal)..];
    }

    // The spans that ended since the count was taken and carry the command's correlation id; a span without it is not found.
    private List<Activity> SpansOfTheCommand(int before) =>
        [.. _app.Spans.Skip(before).Where(span => span.GetTagItem("yaf.correlation_id") as string == _correlationId.ToString())];

    // The records written since the count was taken while one of the spans was the current activity.
    private List<FakeLogRecord> RecordsInside(IEnumerable<Activity> spans, int before)
    {
        var spanIds = spans.Select(span => span.SpanId.ToString()).ToHashSet();
        return [.. _app.Logs.GetSnapshot().Skip(before).Where(record => ScopeValue(record, "SpanId") is { } id && spanIds.Contains(id))];
    }

    // The value of the first scope entry named key, as text; null when no scope of the record has it.
    private static string? ScopeValue(FakeLogRecord record, string key) => record.Scopes
        .OfType<IEnumerable<KeyValuePair<string, object?>>>()
        .SelectMany(scope => scope)
        .Where(entry => entry.Key == key)
        .Select(entry => entry.Value?.ToString())
        .FirstOrDefault();
}
