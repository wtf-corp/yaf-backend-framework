using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Telemetry;

// The telemetry and the stamps of Registrations' consumer (12 §9 items 1 and 3; 06 §8 envelope 2, identity; 16 §3): a session published by
// a user of Catalog is handled as the service's system principal with that user as initiator. The host is shared, so each test delivers in a
// tenant of its own and reads that tenant's records, spans and rows.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class ConsumerTelemetryTests(RegistrationsApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly UserId _organiser = UserId.New();
    private readonly SessionPublishedV1 _published = new(SessionId.New(), "Event storming", null, 30);

    // The producer's trace is the test's own activity, current while the event is delivered. The spans are collected from the source, which
    // the process shares, and told apart by the message id, which the inbox row of the test's tenant gives.
    [Fact]
    public async Task Delivered_HasAProcessSpanLinkedToTheProducersTraceAsync()
    {
        var spans = new List<Activity>();
        using var listener = Listen(spans);
        using var producer = new Activity("send conference.catalog.events");
        producer.SetIdFormat(ActivityIdFormat.W3C).Start();

        await DeliverAsync().ConfigureAwait(true);

        var messageId = await ReadAsync(db => db.Inbox.Select(row => row.MessageId).SingleAsync(_ct)).ConfigureAwait(true);
        var span = Snapshot(spans).Should().ContainSingle(stopped => (stopped.GetTagItem("messaging.message.id") as string) == messageId.ToString()).Which;
        span.Kind.Should().Be(ActivityKind.Consumer);
        span.DisplayName.Should().Be($"{TelemetryCatalog.ProcessSpan} conference.registrations");
        span.TraceId.Should().NotBe(producer.TraceId);
        span.Links.Select(link => (link.Context.TraceId, link.Context.SpanId)).Should().Equal((producer.TraceId, producer.SpanId));
    }

    [Fact]
    public async Task LogScope_HasTheSystemPrincipal_AndNoClearUserIdAsync()
    {
        await DeliverAsync().ConfigureAwait(true);

        var scopes = ConsumerScopes();
        scopes.Should().NotBeEmpty();
        scopes.Select(scope => scope["yaf.principal"]).Should().OnlyContain(principal => principal == "system:consumer:registrations.session-summary");
        scopes.Select(scope => scope["yaf.initiator"]).Should()
            .OnlyContain(initiator => initiator != null && initiator.StartsWith("user:", StringComparison.Ordinal) && initiator.Length > "user:".Length);
        LogAssert.ContainsNo(app.Logs, _organiser.ToString());
    }

    [Fact]
    public async Task SummaryStamps_RecordTheInitiatorAsync()
    {
        await DeliverAsync().ConfigureAwait(true);

        var stamps = await ReadAsync(db => db.SessionSummaries.Select(row => new { row.CreatedBy, row.ModifiedBy }).SingleAsync(_ct))
            .ConfigureAwait(true);
        stamps.Should().Be(new { CreatedBy = _organiser.Value, ModifiedBy = _organiser.Value });
    }

    // Delivers the event as a broker would from Catalog, with the organiser who published the session as initiator.
    private async Task DeliverAsync()
    {
        await app.Messaging.DeliverAsync(_published, _tenant, new PrincipalRef(PrincipalKind.User, _organiser), ct: _ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
    }

    // The log scopes of the consumer's context, on the records of this test's tenant.
    private List<Dictionary<string, string?>> ConsumerScopes() =>
    [
        .. app.Logs.GetSnapshot().SelectMany(record => record.Scopes).OfType<IReadOnlyList<KeyValuePair<string, object?>>>()
            .Select(scope => scope.ToDictionary(pair => pair.Key, pair => pair.Value?.ToString()))
            .Where(scope => scope.GetValueOrDefault("yaf.tenant_id") == _tenant.ToString() && scope["yaf.origin"] == "integration-event"),
    ];

    // Reads the tenant's rows in a scope of their own, as another user.
    private async Task<TResult> ReadAsync<TResult>(Func<RegistrationsDbContext, Task<TResult>> read)
    {
        TResult result = default!;
        await app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
            result = await read(services.GetRequiredService<RegistrationsDbContext>()).ConfigureAwait(true)).ConfigureAwait(true);
        return result;
    }

    private static ActivityListener Listen(List<Activity> spans)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TelemetryCatalog.InfrastructureMessagingSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span =>
            {
                lock (spans)
                {
                    spans.Add(span);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static List<Activity> Snapshot(List<Activity> spans)
    {
        lock (spans)
        {
            return [.. spans];
        }
    }
}
