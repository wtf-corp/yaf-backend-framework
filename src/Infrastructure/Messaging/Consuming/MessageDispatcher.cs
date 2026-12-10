using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Messaging;
using YAF.Application.Registration;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Consuming;

// Handles one delivered message (06 §4): MessageGate reads and checks it first. A type without a handler is acknowledged (log 5009); a
// refused message is dead-lettered with the gate's reason (log 5010), and a missing, malformed or empty yaftenant also records
// tenant.violation (09 §5). A message that passes runs each handler of its type through ConsumerContext, each in a scope and unit of work of
// its own, where the inbox records (consumer, message id) before the handler runs; a record that exists already is a duplicate, and the
// handler does not run (06 §4 step 4). It settles: DeadLetter when a handler returned MessagingErrors.Poison; Ack when every handler
// succeeded or was a duplicate; otherwise Retry, until the transport's delivery limit dead-letters it. A handler's exception is logged here
// once, by type (log 5011; 04 §3, amendment of 2026-11-28), and asks for retry. DeadLetterFallback keeps the dead letters of a transport
// without DeadLetter, there also at Inbox:MaxDeliveries (06 §6).
internal sealed partial class MessageDispatcher(
    IServiceProvider services,
    IntegrationEventRegistry registry,
    DeadLetterFallback fallback,
    IOptions<MessagingOptions> messaging,
    IOptions<InboxOptions> inbox,
    ILoggerFactory loggerFactory)
{
    private const string NoHandler = "The type has no handler in this service.";
    private const string MaxDeliveries = "Inbox:MaxDeliveries";

    private readonly MessageGate _gate = new(registry);
    private readonly ILogger _logger = loggerFactory.CreateLogger(TelemetryCatalog.InfrastructureMessagingSource);

    public async ValueTask<Settlement> HandleAsync(IncomingMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        var verdict = _gate.Check(message.Body.Span);
        if (verdict.Reason is { } reason)
        {
            if (verdict.IsTenantViolation)
            {
                RecordTenantViolation();
            }

            Log.DeadLettered(_logger, reason);
            return await fallback.DeadLetterAsync(message, $"{messaging.Value.App}.{messaging.Value.Service}", reason, ct).ConfigureAwait(false);
        }

        if (verdict.Envelope is not { } envelope)
        {
            Log.Ignored(_logger, NoHandler);
            return Settlement.Ack;
        }

        string? poisoned = null;
        string? failed = null;
        foreach (var handler in registry.Handlers.Where(handler => handler.EventType == envelope.Data.GetType()))
        {
            var context = new MessageContext(envelope.Id, envelope.Type, handler.Consumer, message.DeliveryCount, message.EnqueuedAt, envelope.PartitionKey);
            var outcome = await RunAsync(handler, envelope, context, ct).ConfigureAwait(false);
            if (outcome == Outcome.Poison)
            {
                poisoned ??= handler.Consumer;
            }
            else if (outcome == Outcome.Failed)
            {
                failed ??= handler.Consumer;
            }
        }

        if (poisoned is not null)
        {
            Log.DeadLettered(_logger, MessagingErrors.Poison.Code);
            return await fallback.DeadLetterAsync(message, poisoned, MessagingErrors.Poison.Code, ct).ConfigureAwait(false);
        }

        if (failed is null)
        {
            return Settlement.Ack;
        }

        if (fallback.KeepsDeadLetters && message.DeliveryCount >= inbox.Value.MaxDeliveries)
        {
            Log.DeadLettered(_logger, MaxDeliveries);
            return await fallback.DeadLetterAsync(message, failed, MaxDeliveries, ct).ConfigureAwait(false);
        }

        return Settlement.Retry;
    }

    // How the handler ended; a duplicate in the inbox counts as handled. A cancellation of the transport's token is not a failure of the
    // handler: it reaches the transport.
    private async ValueTask<Outcome> RunAsync(IntegrationEventHandlerRegistration handler, Envelope envelope, MessageContext context, CancellationToken ct)
    {
        try
        {
            var result = await ConsumerContext.RunAsync(services, envelope, handler.Consumer, handler.HandlerType,
                async (scope, token) => await scope.GetRequiredService<IInboxStore>().TryRecordAsync(handler.Consumer, envelope.Id, token).ConfigureAwait(false)
                    ? await handler.InvokeAsync(scope, envelope.Data, context, token).ConfigureAwait(false)
                    : Result.Success(),
                ct).ConfigureAwait(false);
            return result.IsSuccess ? Outcome.Handled
                : result.Errors.Any(error => error.Code == MessagingErrors.Poison.Code) ? Outcome.Poison
                : Outcome.Failed;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !(exception is OperationCanceledException && ct.IsCancellationRequested))
        {
            Log.HandlerFailed(_logger, handler.Consumer, envelope.Type, exception.GetType().ToString(), exception);
            return Outcome.Failed;
        }
    }

    private enum Outcome
    {
        Handled,
        Failed,
        Poison,
    }

    // No handler runs for the message under any tenant; the event carries no value of the message.
    private void RecordTenantViolation()
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>().Record(new SecurityEvent
        {
            Type = SecurityEventTypes.TenantViolation,
            Severity = SecurityEventSeverity.Critical,
            Outcome = SecurityEventOutcome.Denied,
            Origin = ConsumerContext.Origin,
            Reason = "message",
        });
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.MessageIgnored, EventName = nameof(TelemetryCatalog.MessageIgnored), Level = LogLevel.Information,
            Message = "A message was acknowledged without a handler: {Reason}")]
        public static partial void Ignored(ILogger logger, string reason);

        [LoggerMessage(EventId = TelemetryCatalog.MessageDeadLettered, EventName = nameof(TelemetryCatalog.MessageDeadLettered), Level = LogLevel.Warning,
            Message = "A message was dead-lettered: {Reason}")]
        public static partial void DeadLettered(ILogger logger, string reason);

        [LoggerMessage(EventId = TelemetryCatalog.MessageHandlerFailed, EventName = nameof(TelemetryCatalog.MessageHandlerFailed), Level = LogLevel.Error,
            Message = "Integration event handler {Consumer} failed on {MessageType} with {ExceptionType}; the message is retried")]
        public static partial void HandlerFailed(ILogger logger, string consumer, string messageType, string exceptionType, Exception exception);
    }
}
