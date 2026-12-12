using Microsoft.Extensions.Diagnostics.HealthChecks;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing.Integration.Conformance;
using Xunit;

namespace YAF.Testing.Integration;

/// <summary>
/// The transport conformance suite (<c>06</c> §6.2; <c>15</c> §3.2): every transport's test project derives from it, an app's own transport
/// too. Its cases are the publish and receive round trip, redelivery after a handler's failure, dead-lettering after the delivery limit, the
/// poison message, order per partition key, delay, topology validation and provisioning, the health check and graceful shutdown.
/// </summary>
/// <remarks>
/// The suite starts no container and references no broker package: the deriving class gives the transport, and how it reaches its broker,
/// through <see cref="CreateTransportAsync"/>, once per case with names of its own, so that cases sharing a broker do not meet. A case whose
/// capability is not declared in <see cref="Capabilities"/> is skipped, never passed; the declared capabilities must be the transport's own.
/// </remarks>
[Control("C-RS-1")]
public abstract class TransportConformance
{
    private static readonly TimeSpan s_quiet = TimeSpan.FromMilliseconds(300);

    /// <summary>Gets the capabilities the transport declares; a case that needs one that is not among them is skipped.</summary>
    protected abstract TransportCapabilities Capabilities { get; }

    /// <summary>Gets how often the transport delivers a message whose handler asks for it again before it dead-letters the message.</summary>
    protected abstract int MaxDeliveries { get; }

    /// <summary>Gets how long a case waits for a message; 10 seconds unless the deriving class says otherwise.</summary>
    protected virtual TimeSpan Timeout => TimeSpan.FromSeconds(10);

    /// <summary>Publishes a message and two in a batch, and the subscriber gets each once, as published.</summary>
    [Fact]
    public async Task RoundTripDeliversEachMessageAsPublishedAsync()
    {
        var run = await StartAsync().ConfigureAwait(false);
        var received = new Received();
        await using var subscription = run.Subscribe(received.Answer(_ => Settlement.Ack), ordered: false).ConfigureAwait(false);
        OutgoingMessage[] messages = [Message(headers: new Dictionary<string, string> { ["x-conformance"] = "1" }), Message(), Message()];

        await run.Transport.PublishAsync(messages[0], run.Ct).ConfigureAwait(false);
        await run.Transport.PublishBatchAsync(messages[1..], run.Ct).ConfigureAwait(false);

        await received.CountAsync(3, Timeout, run.Ct).ConfigureAwait(false);
        await Task.Delay(s_quiet, run.Ct).ConfigureAwait(false);
        foreach (var sent in messages)
        {
            var got = received.Of(sent.Id);
            Check.That(got.Count == 1 && got[0] is var one && one.Type == sent.Type && one.Body.Span.SequenceEqual(sent.Body.Span)
                && one.ContentType == sent.ContentType && one.DeliveryCount == 1
                && sent.Headers.All(header => one.Headers.GetValueOrDefault(header.Key) == header.Value),
                $"Expected message {sent.Id} once, with its type, body, content type and headers and delivery count 1; got {got.Count} deliveries.");
        }
    }

    /// <summary>A handler that throws gets the message again, with a higher delivery count.</summary>
    [Fact]
    public Task HandlerFailureDeliversTheMessageAgainAsync() => OneMessageAsync(
        message => message.DeliveryCount == 1 ? throw new InvalidOperationException("Conformance handler failed.") : Settlement.Ack,
        [1, 2], deadLettered: false, "after one failure of its handler");

    /// <summary>A message whose handler always asks for it again is delivered <see cref="MaxDeliveries"/> times, then dead-lettered.</summary>
    [Fact]
    public Task AfterTheDeliveryLimitTheMessageIsDeadLetteredAsync()
    {
        Check.Capable(Capabilities, TransportCapabilities.DeadLetter);
        return OneMessageAsync(_ => Settlement.Retry, [.. Enumerable.Range(1, MaxDeliveries)], deadLettered: true, "up to the delivery limit");
    }

    /// <summary>A message its handler settles as a dead letter is dead-lettered at once and not delivered again.</summary>
    [Fact]
    public Task PoisonMessageIsDeadLetteredAtOnceAsync()
    {
        Check.Capable(Capabilities, TransportCapabilities.DeadLetter);
        return OneMessageAsync(_ => Settlement.DeadLetter("Conformance.Poison"), [1], deadLettered: true, "as poison");
    }

    /// <summary>Messages of one partition key are handled one at a time, in the order they were published.</summary>
    [Fact]
    public async Task MessagesOfOneKeyAreHandledInOrderOneAtATimeAsync()
    {
        Check.Capable(Capabilities, TransportCapabilities.Ordering);
        var run = await StartAsync().ConfigureAwait(false);
        var received = new Received(TimeSpan.FromMilliseconds(20));
        await using var subscription = run.Subscribe(received.Answer(_ => Settlement.Ack), ordered: true).ConfigureAwait(false);
        var messages = Enumerable.Range(0, 5).Select(_ => Message(partitionKey: "conformance-key")).ToList();

        foreach (var message in messages)
        {
            await run.Transport.PublishAsync(message, run.Ct).ConfigureAwait(false);
        }

        await received.CountAsync(messages.Count, Timeout, run.Ct).ConfigureAwait(false);
        Check.That(received.Ids.SequenceEqual(messages.Select(message => message.Id)) && received.MostAtOnce == 1,
            $"Expected the {messages.Count} messages of one key in their order, one at a time; got {received.MostAtOnce} at once, order " +
            $"{string.Join(", ", received.Ids.Select(id => messages.FindIndex(message => message.Id == id)))}.");
    }

    /// <summary>A message is not delivered before its not-before time.</summary>
    [Fact]
    public async Task NotBeforeIsHonouredAsync()
    {
        Check.Capable(Capabilities, TransportCapabilities.NativeDelay);
        var run = await StartAsync().ConfigureAwait(false);
        var received = new Received();
        await using var subscription = run.Subscribe(received.Answer(_ => Settlement.Ack), ordered: false).ConfigureAwait(false);
        var notBefore = TimeProvider.System.GetUtcNow().AddMilliseconds(500);

        await run.Transport.PublishAsync(Message(notBefore: notBefore), run.Ct).ConfigureAwait(false);

        await received.CountAsync(1, Timeout, run.Ct).ConfigureAwait(false);
        Check.That(received.FirstAt >= notBefore, $"Expected the message at {notBefore:O} or later; it came at {received.FirstAt:O}.");
    }

    /// <summary>On a broker without the case's topology, validation reports the host's topic missing; provisioning creates it.</summary>
    [Fact]
    public async Task TopologyValidateReportsWhatIsMissingProvisionCreatesItAsync()
    {
        var run = await CreateRunAsync().ConfigureAwait(false);

        var before = await run.Transport.EnsureTopologyAsync(TopologyMode.Validate, run.Ct).ConfigureAwait(false);
        var provisioned = await run.Transport.EnsureTopologyAsync(TopologyMode.Provision, run.Ct).ConfigureAwait(false);
        var after = await run.Transport.EnsureTopologyAsync(TopologyMode.Validate, run.Ct).ConfigureAwait(false);

        Check.That(!before.IsComplete && before.Missing.Contains(run.Topic) && provisioned.IsComplete && after.IsComplete,
            $"Expected {run.Topic} missing, then nothing; got [{string.Join(", ", before.Missing)}], [{string.Join(", ", after.Missing)}].");
    }

    /// <summary>The health check of a transport that reaches its broker is healthy.</summary>
    [Fact]
    public async Task HealthCheckIsHealthyAsync()
    {
        var run = await StartAsync().ConfigureAwait(false);

        var result = await run.Transport.CheckHealthAsync(run.Ct).ConfigureAwait(false);

        Check.That(result.Status == HealthStatus.Healthy, $"Expected the health check to be Healthy; got {result.Status}.");
    }

    /// <summary>Disposing a subscription lets the handler in flight finish; a message it had not started goes to the next subscription of
    /// its queue. None is lost or dead-lettered.</summary>
    [Fact]
    public async Task ShutdownFinishesTheMessageInFlightAndReturnsTheRestAsync()
    {
        var run = await StartAsync().ConfigureAwait(false);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new Received(until: release.Task);
        var subscription = run.Subscribe(first.Answer(_ => Settlement.Ack), ordered: false, maxConcurrency: 1);
        var (inFlight, waiting) = (Message(), Message());

        await run.Transport.PublishAsync(inFlight, run.Ct).ConfigureAwait(false);
        await first.CountAsync(1, Timeout, run.Ct).ConfigureAwait(false);
        await run.Transport.PublishAsync(waiting, run.Ct).ConfigureAwait(false);
        var disposing = subscription.DisposeAsync().AsTask();
        await Task.Delay(s_quiet, run.Ct).ConfigureAwait(false);
        var stoppedEarly = disposing.IsCompleted;
        release.SetResult();
        await disposing.WaitAsync(Timeout, run.Ct).ConfigureAwait(false);
        var next = new Received();
        await using var again = run.Subscribe(next.Answer(_ => Settlement.Ack), ordered: false).ConfigureAwait(false);

        await next.CountAsync(1, Timeout, run.Ct).ConfigureAwait(false);
        await Task.Delay(s_quiet, run.Ct).ConfigureAwait(false);
        Check.That(!stoppedEarly && first.Finished == 1 && first.Ids.SequenceEqual([inFlight.Id]) && next.Ids.SequenceEqual([waiting.Id]),
            $"Expected the disposal to wait for the handler in flight, the next subscription to get the other message; waited: {!stoppedEarly}, " +
            $"finished: {first.Finished}, next got: {next.Ids.Count}.");
        if (Capabilities.HasFlag(TransportCapabilities.DeadLetter))
        {
            var dead = await ReadDeadLetteredIdsAsync(run.Transport, run.Queue, run.Ct).ConfigureAwait(false);
            Check.That(dead.Count == 0, $"Expected no dead letter after a graceful shutdown; got {dead.Count}.");
        }
    }

    /// <summary>A handler that dead-letters its message while its subscription is disposed has its settlement recorded by the time the
    /// disposal returns: a transport never abandons a handler (<c>06</c> §7).</summary>
    [Fact]
    public async Task DisposalReturnsAfterTheLastSettlementAsync()
    {
        Check.Capable(Capabilities, TransportCapabilities.DeadLetter);
        var run = await StartAsync().ConfigureAwait(false);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new Received(until: release.Task);
        var subscription = run.Subscribe(received.Answer(_ => Settlement.DeadLetter("Conformance.Stopped")), ordered: false);
        var message = Message();

        await run.Transport.PublishAsync(message, run.Ct).ConfigureAwait(false);
        await received.CountAsync(1, Timeout, run.Ct).ConfigureAwait(false);
        var disposing = subscription.DisposeAsync().AsTask();
        release.SetResult();
        await disposing.WaitAsync(Timeout, run.Ct).ConfigureAwait(false);

        var dead = await ReadDeadLetteredIdsAsync(run.Transport, run.Queue, run.Ct).ConfigureAwait(false);
        Check.That(dead.Contains(message.Id), $"Expected message {message.Id} among the dead letters of {run.Queue} when the disposal returned; got {dead.Count}.");
    }

    /// <summary>The transport has exactly the capabilities the deriving class declares, so that no case is skipped by mistake.</summary>
    [Fact]
    public async Task CapabilitiesAreTheDeclaredOnesAsync()
    {
        var run = await CreateRunAsync().ConfigureAwait(false);

        Check.That(run.Transport.Capabilities == Capabilities, $"Expected the capabilities {Capabilities}; the transport has {run.Transport.Capabilities}.");
    }

    /// <summary>Creates the transport of one case, configured with <paramref name="app"/> and <paramref name="service"/> as
    /// <c>Messaging:App</c> and <c>Messaging:Service</c>, so that it publishes to the topic <c>&lt;app&gt;.&lt;service&gt;.events</c>
    /// (<c>06</c> §6). Each case calls it once, with names no other case uses.</summary>
    /// <param name="app">The app name of the case.</param>
    /// <param name="service">The service name of the case.</param>
    /// <param name="ct">Cancels the creation.</param>
    /// <returns>The transport, its topology not yet provisioned.</returns>
    protected abstract ValueTask<IMessageTransport> CreateTransportAsync(string app, string service, CancellationToken ct);

    /// <summary>Reads the ids of the messages the transport dead-lettered from <paramref name="queue"/>. The in-memory transport is read by
    /// the suite; a deriving class of another transport with <see cref="TransportCapabilities.DeadLetter"/> overrides this.</summary>
    /// <param name="transport">The transport of the case.</param>
    /// <param name="queue">The queue of the case's subscription.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The ids of the dead-lettered messages.</returns>
    /// <exception cref="NotSupportedException">The transport is not the in-memory one, and the deriving class does not override this.</exception>
    protected virtual ValueTask<IReadOnlyList<string>> ReadDeadLetteredIdsAsync(IMessageTransport transport, string queue, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transport);
        return ValueTask.FromResult(InMemoryDeadLetters.Read(transport, queue) ?? throw new NotSupportedException(
            $"{GetType().Name} declares {TransportCapabilities.DeadLetter}: override {nameof(ReadDeadLetteredIdsAsync)} to read the dead letters of {transport.Name}."));
    }

    private static OutgoingMessage Message(
        string? partitionKey = null, DateTimeOffset? notBefore = null, IReadOnlyDictionary<string, string>? headers = null) =>
        new(Guid.CreateVersion7().ToString(), "conformance.probed.v1", "{\"conformance\":true}"u8.ToArray())
        {
            PartitionKey = partitionKey,
            NotBefore = notBefore,
            Headers = headers ?? new Dictionary<string, string>(),
        };

    private async Task<ConformanceRun> CreateRunAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var app = $"conformance{Guid.CreateVersion7():N}";
        var transport = await CreateTransportAsync(app, "publisher", ct).ConfigureAwait(false);
        return new ConformanceRun(transport, $"{app}.publisher.events", $"{app}.consumer", ct);
    }

    private async Task<ConformanceRun> StartAsync()
    {
        var run = await CreateRunAsync().ConfigureAwait(false);
        var report = await run.Transport.EnsureTopologyAsync(TopologyMode.Provision, run.Ct).ConfigureAwait(false);
        Check.That(report.IsComplete, $"Expected provisioning to leave nothing missing; got [{string.Join(", ", report.Missing)}].");
        return run;
    }

    // Publishes one message to a handler that answers as answer says; waits until it is dead-lettered, or delivered counts.Length times;
    // then checks, after a quiet time, the delivery counts with which the handler got it.
    private async Task OneMessageAsync(Func<IncomingMessage, Settlement> answer, int[] counts, bool deadLettered, string when)
    {
        var run = await StartAsync().ConfigureAwait(false);
        var received = new Received();
        await using var subscription = run.Subscribe(received.Answer(answer), ordered: false).ConfigureAwait(false);
        var message = Message();

        await run.Transport.PublishAsync(message, run.Ct).ConfigureAwait(false);

        await (deadLettered ? Eventually.Async(
            async () => Check.That((await ReadDeadLetteredIdsAsync(run.Transport, run.Queue, run.Ct).ConfigureAwait(false)).Contains(message.Id),
                $"Expected message {message.Id} among the dead letters of {run.Queue}."),
            Timeout,
            run.Ct) : received.CountAsync(counts.Length, Timeout, run.Ct)).ConfigureAwait(false);
        await Task.Delay(s_quiet, run.Ct).ConfigureAwait(false);
        var got = received.Of(message.Id).Select(delivery => delivery.DeliveryCount).ToList();
        Check.That(got.SequenceEqual(counts), $"Expected the message {when} with delivery counts [{string.Join(", ", counts)}]; got [{string.Join(", ", got)}].");
    }
}
