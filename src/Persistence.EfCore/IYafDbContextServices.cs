using YAF.Application.Context;

namespace YAF.Persistence.EfCore;

/// <summary>
/// What a <see cref="YafDbContext"/> needs from the application's services, bundled so that a derived context has a two-parameter
/// constructor. <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/> registers it per scope.
/// </summary>
public interface IYafDbContextServices
{
    /// <summary>Gets the execution context of the current scope: the tenant and the actor of the work the context saves.</summary>
    IExecutionContextAccessor ExecutionContext { get; }

    /// <summary>
    /// Gets the tenants the current scope may see, which the context's <c>tenant</c> query filter reads. Without an execution context or a
    /// tenant it has none, so the filter matches no row.
    /// </summary>
    /// <remarks>
    /// It is the <see cref="ITenantScope"/> that <c>AddYafApplication</c> registers. A host without one gets a read-only view of the
    /// accessor's tenant and additional tenants that is never cross-tenant.
    /// </remarks>
    ITenantScope TenantScope { get; }

    /// <summary>Gets the clock the context reads the time from.</summary>
    TimeProvider TimeProvider { get; }
}
