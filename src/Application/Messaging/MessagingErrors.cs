using YAF.Core.Results;

namespace YAF.Application.Messaging;

/// <summary>The errors of consuming integration events (<c>06</c> §4).</summary>
public sealed class MessagingErrors : IErrorCatalog
{
    /// <summary>
    /// The error with which an <see cref="IIntegrationEventHandler{TEvent}"/> says that its message can never be handled: the consumer
    /// runtime dead-letters the message at once instead of delivering it again. Code <c>core.messaging.poison</c>, kind
    /// <see cref="ErrorKind.Failure"/>.
    /// </summary>
    [ErrorCode("core.messaging.poison")]
    public static readonly ErrorDescriptor Poison = Error.Failure("The message cannot be handled and was set aside.");

    private MessagingErrors()
    {
    }
}
