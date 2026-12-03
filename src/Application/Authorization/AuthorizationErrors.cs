using YAF.Core.Results;

namespace YAF.Application.Authorization;

/// <summary>The errors with which authorization refuses a request.</summary>
public sealed class AuthorizationErrors : IErrorCatalog
{
    /// <summary>
    /// The error of a request type that declares no access rule, or more than one: code <c>core.authorization.undeclared</c>, kind
    /// <see cref="ErrorKind.Forbidden"/>.
    /// </summary>
    [ErrorCode("core.authorization.undeclared")]
    public static readonly ErrorDescriptor Undeclared = Error.Forbidden("This request declares no access rule and is refused.");

    /// <summary>
    /// The error of a request that needs a signed-in caller and was sent anonymously: code <c>core.authorization.unauthenticated</c>, kind
    /// <see cref="ErrorKind.Unauthenticated"/>.
    /// </summary>
    [ErrorCode("core.authorization.unauthenticated")]
    public static readonly ErrorDescriptor Unauthenticated = Error.Unauthenticated("Sign in to do this.");

    /// <summary>
    /// The error of a request that needs a permission in a tenant and was sent without a tenant: code
    /// <c>core.authorization.tenant_required</c>, kind <see cref="ErrorKind.Validation"/>.
    /// </summary>
    [ErrorCode("core.authorization.tenant_required")]
    public static readonly ErrorDescriptor TenantRequired = Error.Validation("This request needs a tenant.");

    /// <summary>
    /// The error of a caller that does not hold the permission a request needs: code <c>core.authorization.forbidden</c>, kind
    /// <see cref="ErrorKind.Forbidden"/>.
    /// </summary>
    [ErrorCode("core.authorization.forbidden")]
    public static readonly ErrorDescriptor Forbidden = Error.Forbidden("You are not allowed to do this.");

    /// <summary>
    /// The error of a <see cref="SystemOnlyAttribute"/> request sent by an actor other than the service itself: code
    /// <c>core.authorization.system_only</c>, kind <see cref="ErrorKind.Forbidden"/>.
    /// </summary>
    [ErrorCode("core.authorization.system_only")]
    public static readonly ErrorDescriptor SystemOnly = Error.Forbidden("This request can only be sent by the service itself.");

    /// <summary>
    /// The error of a request meant for users that the service's system principal sent: code <c>core.authorization.system_actor</c>, kind
    /// <see cref="ErrorKind.Forbidden"/>.
    /// </summary>
    [ErrorCode("core.authorization.system_actor")]
    public static readonly ErrorDescriptor SystemActor = Error.Forbidden("The service cannot send a request on a user's behalf.");

    /// <summary>
    /// The error of a request that needs a stronger sign-in than the caller made: code <c>core.authorization.step_up_required</c>, kind
    /// <see cref="ErrorKind.Unauthenticated"/>.
    /// </summary>
    [ErrorCode("core.authorization.step_up_required")]
    public static readonly ErrorDescriptor StepUpRequired = Error.Unauthenticated("Sign in again with a stronger method to do this.");

    private AuthorizationErrors()
    {
    }
}
