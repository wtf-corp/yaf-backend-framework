using YAF.Core.Results;

namespace YAF.Application.Messaging;

/// <summary>The errors with which <see cref="IOutboxAdmin"/> refuses to release or discard an outbox row (<c>06</c> §3.1).</summary>
public sealed class OutboxErrors : IErrorCatalog
{
    /// <summary>
    /// The error of a message id that names no outbox row the caller's context can see. Code <c>core.outbox.not_found</c>, kind
    /// <see cref="ErrorKind.NotFound"/>.
    /// </summary>
    [ErrorCode("core.outbox.not_found")]
    public static readonly ErrorDescriptor NotFound = Error.NotFound("The outbox message was not found.");

    /// <summary>
    /// The error of an outbox row that is not parked, or was already discarded, so it cannot be released or discarded. Code
    /// <c>core.outbox.not_parked</c>, kind <see cref="ErrorKind.Conflict"/>.
    /// </summary>
    [ErrorCode("core.outbox.not_parked")]
    public static readonly ErrorDescriptor NotParked = Error.Conflict("The outbox message is not parked.");

    private OutboxErrors()
    {
    }
}
