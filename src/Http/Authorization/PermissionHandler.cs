using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using YAF.Application.Authorization;
using YAF.Application.Context;

namespace YAF.Http.Authorization;

/// <summary>
/// Answers a <see cref="PermissionRequirement"/> with <see cref="IPermissionEvaluator"/> for the actor and tenant of the request's execution
/// context (<c>08</c> §2). It succeeds only when the actor is not anonymous, the request has a tenant and the actor holds the permission
/// in it; otherwise the requirement stays unmet and the request is refused.
/// </summary>
/// <remarks>One instance per scope, so that it uses the evaluator and the context of the request.</remarks>
internal sealed class PermissionHandler(IExecutionContextAccessor accessor, IPermissionEvaluator evaluator)
    : AuthorizationHandler<PermissionRequirement>
{
    /// <inheritdoc/>
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var execution = accessor.Current;
        if (execution.Actor.Kind == PrincipalKind.Anonymous || execution.TenantId is not { } tenant)
        {
            return;
        }

        var ct = (context.Resource as HttpContext)?.RequestAborted ?? CancellationToken.None;
        if (await evaluator.HoldsAsync(execution.Actor, tenant, requirement.Feature, requirement.Permission, ct).ConfigureAwait(false))
        {
            context.Succeed(requirement);
        }
    }
}
