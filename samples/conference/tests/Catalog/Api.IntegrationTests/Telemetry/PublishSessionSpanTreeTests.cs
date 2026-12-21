using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Application.Scheduling;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Infrastructure.Jobs;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.PublishSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Telemetry;

// The span tree of one HTTP command that triggers a domain event, an integration event and a job (12 §9 item 1, the part M7 and M8 prove;
// 12 §4; 16 §3, telemetry row): publishing a scheduled session. The relay's send span and the job's span start outside the host's requests,
// so the spans are read with a listener of the test's own on the YAF.* sources, and told apart by the request's trace, which the two link to.
// The command carries a correlation id of its own in its baggage (12 §1). The job is run as SessionReminderTests runs it: the collection's clock
// moves to the reminder, and on until readiness is healthy again.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class PublishSessionSpanTreeTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();
    private readonly CorrelationId _correlationId = CorrelationId.New();
    private readonly string _title = $"Span tree {Guid.NewGuid():N}";
    private readonly List<Activity> _spans = [];

    public PublishSessionSpanTreeTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task Publish_GivesTheRequestTheDomainEventTheIntegrationEventAndTheJobAsync()
    {
        using var listener = Listen();
        var due = _app.Services.GetRequiredService<QuietHours>().NotBefore(_app.Clock.Now.AddHours(1));
        var session = await StoreAsync(due.AddDays(1)).ConfigureAwait(true);

        using (var published = await PublishAsync(session).ConfigureAwait(true))
        {
            published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
        await RunDueAtAsync(due).ConfigureAwait(true);

        var request = Spans().Should().ContainSingle(span => span.DisplayName == $"{TelemetryCatalog.RequestSpan} {nameof(PublishSessionCommand)}"
            && span.GetTagItem("yaf.correlation_id") as string == _correlationId.ToString()).Which;
        var inRequest = Spans().Where(span => span.TraceId == request.TraceId).ToList();
        var unitOfWork = inRequest.Should().ContainSingle(span => span.OperationName == TelemetryCatalog.UnitOfWorkSpan).Which;
        var domainEvent = inRequest.Should().ContainSingle(span => span.OperationName == TelemetryCatalog.DomainEventSpan).Which;
        unitOfWork.ParentSpanId.Should().Be(request.SpanId);
        domainEvent.ParentSpanId.Should().Be(unitOfWork.SpanId);
        domainEvent.DisplayName.Should().Be($"{TelemetryCatalog.DomainEventSpan} SessionPublished");

        var send = LinkedTo(request, TelemetryCatalog.SendSpan).Should().ContainSingle().Which;
        send.Kind.Should().Be(ActivityKind.Producer);
        send.TraceId.Should().NotBe(request.TraceId);
        var job = LinkedTo(request, TelemetryCatalog.JobSpan).Should().ContainSingle().Which;
        job.DisplayName.Should().Be($"{TelemetryCatalog.JobSpan} catalog.send-session-reminder");
        job.TraceId.Should().NotBe(request.TraceId);
        job.GetTagItem("yaf.job.attempt").Should().Be(1);

        List<Activity> tree = [.. inRequest, send, .. Spans().Where(span => span.TraceId == job.TraceId)];
        tree.Should().OnlyContain(span => span.GetTagItem("yaf.correlation_id") as string == _correlationId.ToString());
        RecordsInside(tree).Should().NotBeEmpty()
            .And.OnlyContain(record => ScopeValue(record, "yaf.correlation_id") == _correlationId.ToString());
        tree.SelectMany(span => span.TagObjects).Select(tag => $"{tag.Key}={tag.Value}").Should().NotContain(attribute =>
            attribute.Contains(_title, StringComparison.Ordinal) || attribute.Contains(_organiser.ToString(), StringComparison.Ordinal));
        RecordsInside(tree).SelectMany(Texts).Should().NotContain(text =>
            text.Contains(_title, StringComparison.Ordinal) || text.Contains(_organiser.ToString(), StringComparison.Ordinal));
    }

    // The spans named name, in a trace of their own, that link to the request's trace.
    private List<Activity> LinkedTo(Activity request, string name) =>
    [
        .. Spans().Where(span => span.DisplayName.StartsWith(name + " ", StringComparison.Ordinal)
            && span.Links.Any(link => link.Context.TraceId == request.TraceId)),
    ];

    // Moves the collection's clock to the reminder and runs what is due, then on by poll intervals until readiness is healthy again, so that the
    // tests after this one find the host as this one found it (SessionReminderTests). The job may run on a runner of the host, so the span is
    // waited for.
    private async Task RunDueAtAsync(DateTimeOffset due)
    {
        _app.Clock.SetNow(due);
        await _app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
        var poll = _app.Services.GetRequiredService<IOptions<JobsOptions>>().Value.PollInterval;
        await Eventually.Async(
            async () =>
            {
                _app.Clock.Advance(poll);
                await _app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
                using var client = _app.CreateClient();
                (await client.GetStringAsync(new Uri("/health/ready", UriKind.Relative), _ct).ConfigureAwait(true)).Should().Be("Healthy");
                Spans().Should().Contain(span => span.DisplayName == $"{TelemetryCatalog.JobSpan} catalog.send-session-reminder"
                    && span.GetTagItem("yaf.correlation_id") as string == _correlationId.ToString());
            },
            TimeSpan.FromSeconds(30),
            _ct).ConfigureAwait(true);
    }

    // A draft session of the test's tenant, stored as the organiser, that starts at startsAt.
    private async Task<SessionId> StoreAsync(DateTimeOffset startsAt)
    {
        var session = Session.Create(
                SessionId.New(), _title, 30, SessionFormat.Talk, new Money(0m, Currency.FromCode("EUR").ShouldSucceed()),
                Period.Create(startsAt, startsAt.AddHours(1)).ShouldSucceed())
            .ShouldSucceed();
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
        {
            await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return session.Id;
    }

    // Publishes the session as the organiser, with the test's correlation id in the baggage.
    private async Task<HttpResponseMessage> PublishAsync(SessionId session)
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/sessions/{session}/publish", UriKind.Relative));
        request.Headers.Add("baggage", $"yaf.correlation_id={_correlationId}");
        return await client.SendAsync(request, _ct).ConfigureAwait(true);
    }

    // The log records written while one of the spans was the current activity, found by the span id in their scopes.
    private List<FakeLogRecord> RecordsInside(IEnumerable<Activity> spans)
    {
        var spanIds = spans.Select(span => span.SpanId.ToString()).ToHashSet();
        return [.. _app.Logs.GetSnapshot().Where(record => ScopeValue(record, "SpanId") is { } id && spanIds.Contains(id))];
    }

    // What a log record holds as text: its message, each entry of its state and each entry of its scopes (12 §9 item 1: no classified value in any log).
    private static IEnumerable<string> Texts(FakeLogRecord record) =>
    [
        record.Message,
        .. (record.StructuredState ?? []).Select(entry => $"{entry.Key}={entry.Value}"),
        .. record.Scopes.SelectMany(scope => scope is IEnumerable<KeyValuePair<string, object?>> entries
            ? entries.Select(entry => $"{entry.Key}={entry.Value}")
            : [$"{scope}"]),
    ];

    private static string? ScopeValue(FakeLogRecord record, string key) => record.Scopes
        .OfType<IEnumerable<KeyValuePair<string, object?>>>()
        .SelectMany(scope => scope)
        .Where(entry => entry.Key == key)
        .Select(entry => entry.Value?.ToString())
        .FirstOrDefault();

    // An in-memory exporter: every span of the YAF.* sources that ends while the test runs, whichever flow it ends in.
    private ActivityListener Listen()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("YAF.", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span =>
            {
                lock (_spans)
                {
                    _spans.Add(span);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private List<Activity> Spans()
    {
        lock (_spans)
        {
            return [.. _spans];
        }
    }
}
