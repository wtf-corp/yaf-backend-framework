using System.Diagnostics;
using YAF.Core.Ids;

namespace YAF.Application.Context;

/// <summary>The execution context an entry point established from its seed, with the trace parent of the activity current at that time.</summary>
internal sealed class SeededExecutionContext(ExecutionContextSeed seed) : IExecutionContext
{
    public TenantId? TenantId => seed.TenantId;

    public Principal Actor => seed.Actor;

    public PrincipalRef? Initiator => seed.Initiator;

    public CorrelationId CorrelationId => seed.CorrelationId;

    public string? TraceParent { get; } = Activity.Current?.Id;

    public IReadOnlySet<TenantId> AdditionalTenants { get; } = new HashSet<TenantId>(seed.AdditionalTenants).AsReadOnly();

    public string? IdempotencyKey => seed.IdempotencyKey;

    public string Origin => seed.Origin;
}
