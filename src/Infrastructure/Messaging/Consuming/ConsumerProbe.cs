using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging.Envelopes;

namespace YAF.Infrastructure.Messaging.Consuming;

// Runs work where the consumer runtime runs a handler, for the test packages' AsyncIdentity suite (15 §5; the owner's answer to Q10): an
// envelope of its own, a DI scope, the execution context built from that envelope (origin integration-event, actor consumer:yaf.probe), the
// reduced pipeline, through ConsumerContext. It writes no inbox row. Its reach is any delegate as the system principal under any tenant, so it
// is internal, is not a registered service and has no configuration key: YAF.Testing.Integration creates it from the host's services through
// the grant of ADR-0042. Application code creates no context (04 §7).
internal sealed class ConsumerProbe(IServiceProvider services)
{
    private const string Consumer = "yaf.probe";

    public ValueTask<Result> RunAsync(
        TenantId tenant, PrincipalRef? initiator, Func<IServiceProvider, CancellationToken, ValueTask<Result>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (tenant.Value == Guid.Empty)
        {
            throw new ArgumentException("A consumer runs under a tenant; the probe needs one that is not the empty tenant id.", nameof(tenant));
        }

        var envelope = new Envelope(MessageId.New(), "urn:yaf:probe", Consumer, services.GetRequiredService<TimeProvider>().GetUtcNow(), tenant,
            CorrelationId.New(), new ProbeMessage()) { Initiator = initiator };
        return ConsumerContext.RunAsync(services, envelope, Consumer, typeof(ConsumerProbe), work, ct);
    }

    // The envelope's data: it holds no string for the input guard to refuse.
    private sealed record ProbeMessage;
}
