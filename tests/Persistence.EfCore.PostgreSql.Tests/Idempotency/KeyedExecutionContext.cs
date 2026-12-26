using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests.Idempotency;

/// <summary>
/// An execution context that carries an idempotency key, and its own accessor: it answers every member from a
/// <see cref="FakeExecutionContext"/>, which has no key, and <see cref="IdempotencyKey"/> from the key it was given.
/// </summary>
internal sealed class KeyedExecutionContext(FakeExecutionContext inner, string? key) : IExecutionContext, IExecutionContextAccessor
{
    public TenantId? TenantId => inner.TenantId;

    public Principal Actor => inner.Actor;

    public PrincipalRef? Initiator => inner.Initiator;

    public CorrelationId CorrelationId => inner.CorrelationId;

    public string? TraceParent => inner.TraceParent;

    public IReadOnlySet<TenantId> AdditionalTenants => inner.AdditionalTenants;

    public string? IdempotencyKey => key;

    public string Origin => inner.Origin;

    public IExecutionContext Current => this;
}
