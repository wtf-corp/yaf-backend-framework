using Microsoft.Extensions.Logging;
using YAF.Application.Messaging;
using YAF.Application.Registration;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Consuming;

// Handles one delivered message (06 §4): reads the envelope, runs each handler of its type through ConsumerContext, each in a scope and unit
// of work of its own, and settles: Ack when every handler succeeded, otherwise Retry, until the transport's delivery limit dead-letters it.
// A handler's exception is logged here once, by type (log 5011; 04 §3, amendment of 2026-11-28), and asks for retry. Until T63 adds the
// policy, a message that cannot be read asks for retry too.
internal sealed partial class MessageDispatcher(IServiceProvider services, IntegrationEventRegistry registry, ILoggerFactory loggerFactory)
{
    private readonly EnvelopeSerializer _serializer = new(registry);
    private readonly ILogger _logger = loggerFactory.CreateLogger(TelemetryCatalog.InfrastructureMessagingSource);

    public async ValueTask<Settlement> HandleAsync(IncomingMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_serializer.TryRead(message.Body.Span, out var envelope, out _))
        {
            return Settlement.Retry;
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

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.MessageHandlerFailed, EventName = nameof(TelemetryCatalog.MessageHandlerFailed), Level = LogLevel.Error,
            Message = "Integration event handler {Consumer} failed on {MessageType} with {ExceptionType}; the message is retried")]
        public static partial void HandlerFailed(ILogger logger, string consumer, string messageType, string exceptionType, Exception exception);
    }
}
