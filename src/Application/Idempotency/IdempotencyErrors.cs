using YAF.Core.Results;

namespace YAF.Application.Idempotency;

/// <summary>The errors with which the pipeline refuses a command marked <see cref="Pipeline.IdempotentAttribute"/> under its key (<c>04</c> §6).</summary>
public sealed class IdempotencyErrors : IErrorCatalog
{
    /// <summary>
    /// The error of a key already used for another request: another request name, another payload or another actor. Code
    /// <c>core.idempotency.key_reused</c>, kind <see cref="ErrorKind.Conflict"/>.
    /// </summary>
    [ErrorCode("core.idempotency.key_reused")]
    public static readonly ErrorDescriptor KeyReused = Error.Conflict("This idempotency key was already used for a different request.");

    /// <summary>
    /// The error of a key whose first request is still running in another transaction: the caller retries later. Code
    /// <c>core.idempotency.in_progress</c>, kind <see cref="ErrorKind.Conflict"/>.
    /// </summary>
    [ErrorCode("core.idempotency.in_progress")]
    public static readonly ErrorDescriptor InProgress = Error.Conflict("A request with this idempotency key is still running. Try again shortly.");

    /// <summary>
    /// The error of a key sent with no tenant in the context: keys are stored per tenant. Code <c>core.idempotency.tenant_required</c>,
    /// kind <see cref="ErrorKind.Validation"/>.
    /// </summary>
    [ErrorCode("core.idempotency.tenant_required")]
    public static readonly ErrorDescriptor TenantRequired = Error.Validation("An idempotency key can only be used with a tenant.");

    private IdempotencyErrors()
    {
    }
}
