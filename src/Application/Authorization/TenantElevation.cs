using YAF.Application.Context;
using YAF.Application.Security;

namespace YAF.Application.Authorization;

/// <summary>
/// The default <see cref="ITenantElevation"/>: checks the actor, records the start and the end, and marks the scope's
/// <see cref="TenantScope"/> cross-tenant while the elevation is open.
/// </summary>
internal sealed class TenantElevation(
    IExecutionContextAccessor accessor,
    IPermissionEvaluator evaluator,
    ISecurityEventRecorder recorder,
    TenantScope tenantScope) : ITenantElevation
{
    private const string Resource = "yaf:cross-tenant";

    public async ValueTask<IAsyncDisposable> CrossTenantAsync(string reason, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (tenantScope.IsCrossTenant)
        {
            throw Nested();
        }

        if (!await MayElevateAsync(accessor.Current, ct).ConfigureAwait(false))
        {
            Record(SecurityEventTypes.AuthzDenied, SecurityEventSeverity.Warning, SecurityEventOutcome.Denied, reason);
            throw new ElevationDeniedException();
        }

        if (!tenantScope.TryBeginCrossTenant())
        {
            throw Nested();
        }

        Record(SecurityEventTypes.ElevationStarted, SecurityEventSeverity.Warning, SecurityEventOutcome.Success, reason);
        return new Elevation(this, reason);
    }

    private static InvalidOperationException Nested() =>
        new("A cross-tenant elevation is already open in this scope; elevations cannot be nested silently.");

    // A system principal may always elevate; any other actor needs the permission in its tenant (04 §7), so without a tenant only the system may.
    private async ValueTask<bool> MayElevateAsync(IExecutionContext context, CancellationToken ct) =>
        context.Actor.Kind == PrincipalKind.System
        || (context.Actor.Kind != PrincipalKind.Anonymous
            && context.TenantId is { } tenant
            && await evaluator.HoldsAsync(context.Actor, tenant, "yaf", "cross-tenant", ct).ConfigureAwait(false));

    private void End(string reason)
    {
        tenantScope.EndCrossTenant();
        Record(SecurityEventTypes.ElevationEnded, SecurityEventSeverity.Information, SecurityEventOutcome.Success, reason);
    }

    private void Record(string type, SecurityEventSeverity severity, SecurityEventOutcome outcome, string reason) => recorder.Record(new SecurityEvent
    {
        Type = type,
        Severity = severity,
        Outcome = outcome,
        Resource = Resource,
        Reason = reason,
    });

    // Ends the elevation once, however often it is disposed.
    private sealed class Elevation(TenantElevation owner, string reason) : IAsyncDisposable
    {
        private int _ended;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                owner.End(reason);
            }

            return ValueTask.CompletedTask;
        }
    }
}
