using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Processes;
using YAF.Application.Telemetry;
using YAF.Core.Messaging;
using YAF.Core.Results;

namespace YAF.Infrastructure.Processes;

// Hands a message to its process (04 §9; plan 0032, "Process managers"), in the unit of work and the tenant of the caller, of which it opens
// neither: the state is saved with the command's changes or with the inbox record of the message, and the store keeps the row locked until
// then. A failed handler saves nothing. Outputs and timeouts are T34's.
internal sealed partial class ProcessRouter(
    IServiceProvider services, IProcessStateStore store, ProcessRegistry registry, ILogger<ProcessRouter> logger) : IProcessRouter
{
    public async ValueTask<Result> RouteAsync<TProcess, TMessage>(TMessage message, CancellationToken ct)
        where TProcess : class
        where TMessage : notnull
    {
        var (registration, state) = registry.Find(typeof(TProcess));
        var process = ActivatorUtilities.CreateInstance<TProcess>(services);
        var key = state.KeyOf(process, message);
        var starts = registration.StartMessageTypes.Contains(typeof(TMessage));
        var (stored, created) = starts
            ? await store.CreateForUpdateAsync(registration.Name, key, ct).ConfigureAwait(false)
            : (await store.LoadForUpdateAsync(registration.Name, key, ct).ConfigureAwait(false), false);
        if (stored is not { Status: StoredProcess.Active })
        {
            Log.Ignored(logger, typeof(TMessage).Name, stored is null ? "unknown" : "completed", registration.Name);
            return Result.Success();
        }

        // A process just created starts from new TState(), which the process manager holds already.
        if (!created)
        {
            state.Restore(process, stored.Data);
        }

        Func<TMessage, IProcessContext, CancellationToken, ValueTask<Result>> handle =
            starts ? ((IStartedBy<TMessage>)process).HandleAsync : ((IHandles<TMessage>)process).HandleAsync;
        var result = await handle(message, new PendingProcessContext(), ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            store.Save(stored with { Data = state.Write(process) });
        }

        return result;
    }

    // Stands in until T34 brings the outputs of a process; no process manager of the repository calls it before.
    private sealed class PendingProcessContext : IProcessContext
    {
        public void Publish<TEvent>(TEvent integrationEvent)
            where TEvent : IIntegrationEvent => throw new NotSupportedException();

        public void Send<TResult>(ICommand<TResult> command) => throw new NotSupportedException();

        public void RequestTimeout<TTimeout>(TTimeout timeout, TimeSpan delay)
            where TTimeout : notnull => throw new NotSupportedException();

        public void Complete() => throw new NotSupportedException();
    }

    // Names only, never the key or the state.
    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.ProcessMessageIgnored, EventName = nameof(TelemetryCatalog.ProcessMessageIgnored), Level = LogLevel.Information,
            Message = "A message {MessageType} was acknowledged and not handled; its process of {Process} is {ProcessStatus}")]
        public static partial void Ignored(ILogger logger, string messageType, string processStatus, string process);
    }
}
