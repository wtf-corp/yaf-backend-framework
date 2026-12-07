namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Marks an entity class that is not an aggregate's data class, or a child of one, as audited (<c>05</c> §7): in a context that implements
/// <see cref="IAuditDbContext"/> each insert, update and delete of it writes a row to <c>yaf_audit</c>. Aggregate data classes and their
/// children are audited without it.
/// </summary>
/// <example>
/// <code language="csharp">
/// [Audited]
/// internal sealed class PriceListData : ITenantOwnedMemento
/// {
///     public Guid Id { get; set; }
///
///     public Guid TenantId { get; set; }
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AuditedAttribute : Attribute;
