using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Pipeline;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging.Envelopes;

namespace YAF.Infrastructure.Messaging.Consuming;

// Runs work where the consumer runtime runs a handler (06 §4 steps 3 and 4, "Who a handler runs as"; 04 §6, §7): in a DI scope of its own,
// whose execution context is built from the envelope, through the reduced pipeline of an entry point. The actor is the service's system
// principal consumer:<consumer>, never the user the envelope names; tenant, correlation id and initiator come from the envelope, and the
// initiator grants nothing. Used by MessageDispatcher for each handler and by the internal probe of T64.
internal static class ConsumerContext
{
    public const string Origin = "integration-event";

    public static async ValueTask<Result> RunAsync(
        IServiceProvider services,
        Envelope envelope,
        string consumer,
        Type handlerType,
        Func<IServiceProvider, CancellationToken, ValueTask<Result>> work,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        ArgumentNullException.ThrowIfNull(handlerType);
        ArgumentNullException.ThrowIfNull(work);

        // The execution context, and with it the log scope, ends after the DI scope, also when the DI scope throws as it disposes, so the
        // records its services write as they are disposed carry the envelope's scope (12 §1, §9 item 1), as JobExecution.RunInScopeAsync does.
        IDisposable? context = null;
        try
        {
            var scope = services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var provider = scope.ServiceProvider;
                var seed = new ExecutionContextSeed(
                    envelope.TenantId, Principal.System($"consumer:{consumer}"), envelope.Initiator, envelope.CorrelationId, Origin);
                context = provider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed);
                return await provider.GetRequiredService<EntryPointPipeline>()
                    .RunAsync(envelope.Data, handlerType, token => work(provider, token), ct).ConfigureAwait(false);
            }
        }
        finally
        {
            context?.Dispose();
        }
    }
}
