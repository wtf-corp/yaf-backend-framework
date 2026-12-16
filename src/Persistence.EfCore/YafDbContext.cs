using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Persistence.EfCore.Conventions;

namespace YAF.Persistence.EfCore;

/// <summary>The base of a service's EF Core context: it carries the services YAF's conventions and interceptors read.</summary>
/// <remarks>
/// Register the derived context with <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/>, which says when its
/// model fails to build, and call <see cref="YafModelBuilderExtensions.ApplyYafModel"/> last in <see cref="DbContext.OnModelCreating"/>.
/// </remarks>
/// <example>
/// <code language="csharp">
/// internal sealed class CatalogDbContext(DbContextOptions&lt;CatalogDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services)
/// {
///     protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
/// }
/// </code>
/// </example>
public abstract class YafDbContext : DbContext
{
    /// <summary>Creates the context; every save of it runs in a transaction, also a save of one statement.</summary>
    /// <param name="options">The options of the derived context, as dependency injection gives them.</param>
    /// <param name="services">The services the context needs.</param>
    protected YafDbContext(DbContextOptions options, IYafDbContextServices services)
        : base(options)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));

        // No store command runs outside a transaction (04 §3): a transaction-local setting sent before a save needs one (research §13).
        Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
    }

    /// <summary>Gets the services the context was created with.</summary>
    protected IYafDbContextServices Services { get; }

    // The three members the tenant filter reads (TenantFilters). EF Core evaluates them when a query runs, against the context that runs it.
    internal bool IsCrossTenant => Services.TenantScope.IsCrossTenant;

    internal Guid? CurrentTenantId => Services.TenantScope.TenantId?.Value;

    internal Guid[] AdditionalTenantIds => [.. Services.TenantScope.AdditionalTenants.Select(tenant => tenant.Value)];

    // The transaction of the unit of work open on the context, which the unit of work sets as it begins: the only one a row of yaf_outbox or
    // yaf_jobs is written in, so that one written in a query transaction, which saves nothing, throws (plan 0032, T44).
    internal IDbContextTransaction? UnitOfWorkTransaction { get; set; }

    // Whether the transaction open on the context is the unit of work's.
    internal bool InUnitOfWork => Database.CurrentTransaction is { } transaction && transaction == UnitOfWorkTransaction;

    /// <summary>
    /// Converts the typed members of the data classes declared in the derived context's assembly: a typed id to its <see cref="Guid"/>,
    /// a smart enumeration to its code and an enum to its name (both at most 64 characters), <c>Currency</c> to its code,
    /// <c>EmailAddress</c> to its value (at most 254 characters) and <c>Percentage</c> to its value, each also in its nullable form.
    /// </summary>
    /// <param name="configurationBuilder">The builder of the conventions of the context's model.</param>
    /// <remarks>
    /// The typed ids and smart enumerations are found on the properties of every type in the derived context's assembly and of the base
    /// classes of those types, also an unmapped base class in another assembly. A typed id or smart enumeration used only by a data class
    /// declared in another assembly is not found: convert it in the context's own override. A derived context that overrides it calls
    /// this implementation. <c>Money</c>, <c>Period</c> and <c>DateRange</c>, also on an unmapped base class, are mapped by
    /// <see cref="YafModelBuilderExtensions.ApplyYafModel"/>. An app's own value objects are mapped in its entity configuration.
    /// </remarks>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        TypedMemberConventions.Configure(configurationBuilder, GetType().Assembly);
    }
}
