using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application.Messaging;
using YAF.Application.Registration;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Consuming;

// Handles one delivered message (06 §4): MessageGate reads and checks it first. A type without a handler is acknowledged (log 5009); a
// refused message is dead-lettered with the gate's reason (log 5010), and a missing, malformed or empty yaftenant also records
// tenant.violation (09 §5). A message that passes runs each handler of its type through ConsumerContext, each in a scope and unit of work of
// its own, and settles: Ack when every handler succeeded, otherwise Retry, until the transport's delivery limit dead-letters it. A
// handler's exception is logged here once, by type (log 5011; 04 §3, amendment of 2026-11-28), and asks for retry.
internal sealed partial class MessageDispatcher(IServiceProvider services, IntegrationEventRegistry registry, ILoggerFactory loggerFactory)
{
    private const string NoHandler = "The type has no handler in this service.";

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
            return Settlement.DeadLetter(reason);
        }

        if (verdict.Envelope is not { } envelope)
        {
            Log.Ignored(_logger, NoHandler);
            return Settlement.Ack;
        }

        var settlement = Settlement.Ack;
        foreach (var handler in registry.Handlers.Where(handler => handler.EventType == envelope.Data.GetType()))
        {
            var context = new MessageContext(envelope.Id, envelope.Type, handler.Consumer, message.DeliveryCount, message.EnqueuedAt, envelope.PartitionKey);
            if (!await RunAsync(handler, envelope, context, ct).ConfigureAwait(false))
            {
                settlement = Settlement.Retry;
            }
        }

        return settlement;
    }

    // Whether the handler succeeded. A cancellation of the transport's token is not a failure of the handler: it reaches the transport.
    private async ValueTask<bool> RunAsync(IntegrationEventHandlerRegistration handler, Envelope envelope, MessageContext context, CancellationToken ct)
    {
        try
        {
            var result = await ConsumerContext.RunAsync(services, envelope, handler.Consumer, handler.HandlerType,
                (scope, token) => handler.InvokeAsync(scope, envelope.Data, context, token), ct).ConfigureAwait(false);
            return result.IsSuccess;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !(exception is OperationCanceledException && ct.IsCancellationRequested))
        {
            Log.HandlerFailed(_logger, handler.Consumer, envelope.Type, exception.GetType().ToString(), exception);
            return false;
        }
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
