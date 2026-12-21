using System.Collections.Concurrent;
using System.Diagnostics;
using Infrastructure.Tests.Messaging.Fixtures;
using Microsoft.Extensions.Options;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 12 §4 (async work is correlated with links, not parent/child): the in-memory transport handles a message outside its caller's execution
// context, and the envelope it writes carries the caller's trace; #1545.
public sealed class InMemoryTransportTracingTests : IDisposable
{
    private const string Queue = "conference.registrations";
    private const string Type = "tests.room-booked.v1";
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly RoomBookedV1 s_event = new("Hall A", 120, RoomKind.Workshop, new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
    private static readonly AsyncLocal<string?> s_caller = new();

    private readonly TestClock _clock = new();
    private readonly IntegrationEventRegistry _registry = new();
    private readonly ConcurrentQueue<Handling> _handled = new();
    private readonly ActivityListener _listener = new()
    {
        ShouldListenTo = source => source.Name == TelemetryCatalog.InfrastructureMessagingSource,
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    };

    public InMemoryTransportTracingTests()
    {
        _registry.Register(typeof(RoomBookedV1));
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose() => _listener.Dispose();

    [Fact]
    public async Task Publish_UnderAnActivity_IsHandledInASpanLinkedToIt()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(), Record()).ConfigureAwait(true);
        using var producer = Start();

        await transport.PublishAsync(Message(producer), Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _handled.Should().Equal(new Handling(ParentId: null, Link(producer), Caller: null));
    }

    [Fact]
    public async Task Deliver_UnderAnActivity_IsHandledInASpanLinkedToIt()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(), Record()).ConfigureAwait(true);
        using var producer = Start();
        producer.TraceStateString = "vendor=1";

        await transport.DeliverAsync(s_event, s_tenant, null, null, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _handled.Should().Equal(new Handling(ParentId: null, Link(producer), Caller: null));
    }

    [Fact]
    public async Task Deliver_WithoutAnActivity_IsHandledInASpanWithoutLinks()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(), Record()).ConfigureAwait(true);
        Activity.Current = null;

        await transport.DeliverAsync(s_event, s_tenant, null, null, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _handled.Should().Equal(new Handling(ParentId: null, Links: "", Caller: null));
    }

    // Only a W3C id is a traceparent.
    [Fact]
    public async Task Deliver_UnderAHierarchicalActivity_WritesNoTraceContext()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        var bodies = new ConcurrentQueue<byte[]>();
        await using var subscription = transport.Subscribe(Spec(), (message, _) =>
        {
            bodies.Enqueue(message.Body.ToArray());
            return ValueTask.FromResult(Settlement.Ack);
        }).ConfigureAwait(true);
        using var producer = Start(ActivityIdFormat.Hierarchical);
        producer.TraceStateString = "vendor=1";

        await transport.DeliverAsync(s_event, s_tenant, null, null, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        new EnvelopeSerializer(_registry).TryRead(bodies.Should().ContainSingle().Subject, out var envelope, out _).Should().BeTrue();
        (envelope!.TraceParent, envelope.TraceState).Should().Be((null, null));
    }

    // The caller here is the one that moves the clock: a fake timer fires in its flow.
    [Fact]
    public async Task MessageHandledWhenItsTimerFires_CarriesNoCallersContext()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(), Record()).ConfigureAwait(true);
        using var producer = Start();
        await transport.PublishAsync(Message(producer, _clock.Now.AddMinutes(5)), Ct).ConfigureAwait(true);
        using var other = Start();
        s_caller.Value = "the test";

        _clock.Advance(TimeSpan.FromMinutes(5));
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _handled.Should().Equal(new Handling(ParentId: null, Link(producer), Caller: null));
    }

    [Fact]
    public async Task Redeliver_AndRetry_CarryNoCallersContext()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(), Record(_ => _handled.Count == 2 ? Settlement.Retry : Settlement.Ack)).ConfigureAwait(true);
        using var producer = Start();
        var message = Message(producer);
        await transport.PublishAsync(message, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);
        using var other = Start();
        s_caller.Value = "the test";

        await transport.RedeliverAsync(Guid.Parse(message.Id), Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _handled.Should().Equal(Enumerable.Repeat(new Handling(ParentId: null, Link(producer), Caller: null), 3));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SubscriptionSpec Spec() => new(Queue, ["conference.catalog.events"], [Type], 1, false);

    private static Activity Start(ActivityIdFormat format = ActivityIdFormat.W3C)
    {
        Activity.Current = null;
        var producer = new Activity("producer");
        producer.SetIdFormat(format);
        producer.Start();
        return producer;
    }

    private static string Link(Activity producer) => $"{producer.Id};{producer.TraceStateString}";

    private OutgoingMessage Message(Activity producer, DateTimeOffset? notBefore = null)
    {
        var envelope = new Envelope(MessageId.From(Guid.Parse("0193b2c4-1111-7000-8000-000000000003")), "urn:yaf:conference:catalog", Type,
            _clock.Now, s_tenant, CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004")), s_event) { TraceParent = producer.Id };
        return new OutgoingMessage(envelope.Id.ToString(), Type, new EnvelopeSerializer(_registry).Write(envelope)) { NotBefore = notBefore };
    }

    private async Task<InMemoryTransport> ProvisionedAsync()
    {
        var transport = new InMemoryTransport(
            _registry, Options.Create(new MessagingOptions { App = "conference", Service = "catalog" }), _clock.TimeProvider);
        await transport.EnsureTopologyAsync(TopologyMode.Provision, Ct).ConfigureAwait(true);
        return transport;
    }

    // Handles a message in its process span, as the consumer runtime does.
    private MessageHandler Record(Func<IncomingMessage, Settlement>? settle = null) => (message, _) =>
    {
        using var span = MessagingTelemetry.StartProcess(message, Queue, "inmemory", new YafActivity(new ErasingRedactorProvider()))!;
        var links = span.Links.Select(link => $"00-{link.Context.TraceId}-{link.Context.SpanId}-0{(int)link.Context.TraceFlags};{link.Context.TraceState}");
        _handled.Enqueue(new Handling(span.ParentId, string.Join('|', links), s_caller.Value));
        return ValueTask.FromResult(settle?.Invoke(message) ?? Settlement.Ack);
    };

    private sealed record Handling(string? ParentId, string Links, string? Caller);
}
