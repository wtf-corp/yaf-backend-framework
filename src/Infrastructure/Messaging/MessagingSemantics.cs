namespace YAF.Infrastructure.Messaging;

// The span attributes of the OpenTelemetry messaging semantic conventions, version 1.37.0, the version TelemetryCatalog.SchemaUrl declares
// (12 §4; research §2 and deviation 13 of plan 0027). The conventions are not stable: a later version changes this file only.
internal static class MessagingSemantics
{
    public const string System = "messaging.system";

    public const string OperationName = "messaging.operation.name";

    public const string OperationType = "messaging.operation.type";

    public const string DestinationName = "messaging.destination.name";

    public const string SubscriptionName = "messaging.destination.subscription.name";

    public const string MessageId = "messaging.message.id";

    public const string ErrorType = "error.type";

    // The value of messaging.operation.name and messaging.operation.type for a publish.
    public const string Send = "send";

    // The value of messaging.operation.name and messaging.operation.type for handling a delivered message.
    public const string Process = "process";

    // How often the message has been delivered (12 §4). Version 1.37.0 has no attribute of its own for it, only vendors' ones such as
    // messaging.servicebus.message.delivery_count, so it is YAF's, named as yaf.job.attempt is.
    public const string DeliveryCount = "yaf.messaging.delivery_count";
}
