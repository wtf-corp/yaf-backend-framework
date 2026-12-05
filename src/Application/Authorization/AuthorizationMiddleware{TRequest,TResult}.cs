using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Application.Pipeline;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Results;

namespace YAF.Application.Authorization;

/// <summary>
/// The authorization step: enforces the request type's marker against the actor and tenant of the current execution context, and refuses a
/// request type that declares no marker, or more than one, with <see cref="AuthorizationErrors.Undeclared"/> (<c>04</c> §3, <c>09</c> §4).
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResult">The request's result type.</typeparam>
/// <remarks>
/// <para>
/// In this order: no marker or more than one, refused; <see cref="AllowAnonymousRequestAttribute"/>, passes; <see cref="SystemOnlyAttribute"/>,
/// passes for a system actor only; a system actor on any other request, refused; an anonymous actor, unauthenticated;
/// <see cref="UserScopedAttribute"/>, passes; <see cref="RequiresPermissionAttribute"/>, refused without a tenant, then passes when
/// <see cref="IPermissionEvaluator"/> finds the permission held in the tenant and, for a privileged permission, the actor's authentication meets
/// <see cref="StepUpOptions"/> (otherwise <see cref="AuthorizationErrors.StepUpRequired"/>). A stream query is authorized by its own marker, which is read
/// once per request type.
/// </para>
/// <para>
/// Every refusal records <c>authz.denied</c> with the request's name and the error code, an undeclared request also
/// <c>authz.undeclared_request</c>, and a privileged permission that passes records <c>authz.privileged_used</c>. Each decision adds one to
/// <c>yaf.authz.decisions</c> of meter <c>YAF.Application</c>, with <c>outcome</c> <c>allowed</c> or the last segment of the refusal's code
/// (<c>undeclared</c>, <c>system_only</c>, <c>system_actor</c>, <c>unauthenticated</c>, <c>tenant_required</c>, <c>forbidden</c>,
/// <c>step_up_required</c>).
/// </para>
/// </remarks>
public sealed class AuthorizationMiddleware<TRequest, TResult> : IRequestMiddleware<TRequest, TResult>
    where TRequest : IRequest<TResult>
    where TResult : IResult
{
    private static readonly RequestAccess s_access = RequestAccess.Of(typeof(TRequest));

    private readonly IExecutionContextAccessor _accessor;
    private readonly IPermissionEvaluator _evaluator;
    private readonly ICapabilityProvider _capabilities;
    private readonly ISecurityEventRecorder _recorder;
    private readonly StepUpOptions _stepUp;
    private readonly Meter _meter;
    private readonly Counter<long> _decisions;

    /// <summary>Creates the middleware; the dispatcher creates it per request from the scope.</summary>
    /// <param name="accessor">The execution context whose actor and tenant are checked.</param>
    /// <param name="evaluator">Answers whether the actor holds a permission in the tenant.</param>
    /// <param name="capabilities">Tells whether a permission is privileged.</param>
    /// <param name="recorder">Records refusals and the use of privileged permissions.</param>
    /// <param name="meterFactory">The factory of meter <c>YAF.Application</c>.</param>
    /// <param name="stepUp">The authentication strength that a privileged permission requires.</param>
    public AuthorizationMiddleware(
        IExecutionContextAccessor accessor,
        IPermissionEvaluator evaluator,
        ICapabilityProvider capabilities,
        ISecurityEventRecorder recorder,
        IMeterFactory meterFactory,
        IOptions<StepUpOptions> stepUp)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(evaluator);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(meterFactory);
        ArgumentNullException.ThrowIfNull(stepUp);
        _accessor = accessor;
        _evaluator = evaluator;
        _capabilities = capabilities;
        _recorder = recorder;
        _stepUp = stepUp.Value;
        _meter = TelemetryMiddleware.CreateMeter(meterFactory);
        _decisions = _meter.CreateCounter<long>(TelemetryCatalog.AuthzDecisionsMetric, description: "Authorization decisions by outcome.");
    }

    /// <summary>Runs the rest of the pipeline when the current execution context satisfies the request's marker.</summary>
    /// <param name="request">The request; only its type is checked.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The refusal's error; otherwise the result of <paramref name="next"/>.</returns>
    /// <exception cref="MissingExecutionContextException">No entry point has established a context for the scope.</exception>
    public async ValueTask<TResult> InvokeAsync(TRequest request, RequestDelegate<TResult> next, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(next);
        var refusal = await DecideAsync(_accessor.Current, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            if (s_access.Marker is null)
            {
                Record(SecurityEventTypes.AuthzUndeclaredRequest, SecurityEventOutcome.Denied, refusal.Code);
            }

            Record(SecurityEventTypes.AuthzDenied, SecurityEventOutcome.Denied, refusal.Code);
            var outcome = refusal.Code[(refusal.Code.LastIndexOf('.', StringComparison.Ordinal) + 1)..];
            _decisions.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
            return ResultFactory.Failure<TResult>([refusal.ToError()]);
        }

        if (PrivilegedMarker() is { } marker)
        {
            Record(SecurityEventTypes.AuthzPrivilegedUsed, SecurityEventOutcome.Success, $"{marker.Feature}:{marker.Permission}");
        }

        _decisions.Add(1, new KeyValuePair<string, object?>("outcome", "allowed"));
        return await next(ct).ConfigureAwait(false);
    }

    // The error that refuses the request, or null when it passes.
    private async ValueTask<ErrorDescriptor?> DecideAsync(IExecutionContext context, CancellationToken ct)
    {
        var actor = context.Actor.Kind;
        return s_access.Marker switch
        {
            null => AuthorizationErrors.Undeclared,
            AllowAnonymousRequestAttribute => null,
            SystemOnlyAttribute => actor == PrincipalKind.System ? null : AuthorizationErrors.SystemOnly,
            _ when actor == PrincipalKind.System => AuthorizationErrors.SystemActor,
            _ when actor == PrincipalKind.Anonymous => AuthorizationErrors.Unauthenticated,
            UserScopedAttribute => null,
            RequiresPermissionAttribute marker when context.TenantId is { } tenant =>
                !await _evaluator.HoldsAsync(context.Actor, tenant, marker.Feature, marker.Permission, ct).ConfigureAwait(false)
                    ? AuthorizationErrors.Forbidden
                    : PrivilegedMarker() is not null && !MeetsStepUp(context.Actor) ? AuthorizationErrors.StepUpRequired : null,
            RequiresPermissionAttribute => AuthorizationErrors.TenantRequired,
            _ => AuthorizationErrors.Undeclared,
        };
    }

    private RequiresPermissionAttribute? PrivilegedMarker() =>
        s_access.Marker is RequiresPermissionAttribute marker && _capabilities.Find(marker.Feature, marker.Permission)?.Privileged == true ? marker : null;

    // Each configured list must be met: one of the required methods, and one of the required context classes (09 §3).
    private bool MeetsStepUp(Principal actor) =>
        (_stepUp.RequiredAmr.Count == 0 || actor.AuthenticationMethods.Any(_stepUp.RequiredAmr.Contains))
        && (_stepUp.RequiredAcr.Count == 0 || (actor.AuthenticationContext is { } acr && _stepUp.RequiredAcr.Contains(acr)));

    private void Record(string type, SecurityEventOutcome outcome, string reason) => _recorder.Record(new SecurityEvent
    {
        Type = type,
        Severity = outcome == SecurityEventOutcome.Denied ? SecurityEventSeverity.Warning : SecurityEventSeverity.Information,
        Outcome = outcome,
        Resource = s_access.Name,
        Reason = reason,
    });
}
