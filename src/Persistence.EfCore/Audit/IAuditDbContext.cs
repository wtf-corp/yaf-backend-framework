using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the audit trail (<c>05</c> §2, §7): the tables <c>yaf_audit</c>, <c>yaf_audit_seals</c>,
/// <c>yaf_audit_checkpoints</c> and <c>yaf_audit_anchor</c>, and the auditing of its changes. In a context that implements it, every
/// aggregate data class and its children are audited unless marked <see cref="NotAuditedAttribute"/>, and any other entity class marked
/// <see cref="AuditedAttribute"/>; a context without it audits nothing.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps the four row types for a context that implements this interface, and none for
/// another; the service's next <c>dotnet ef migrations add</c> creates the tables. The rows belong to tenants, so the migration calls
/// <c>EnableYafRowLevelSecurity</c> for each of the four tables after <c>CreateTable</c>, as for a table of the service's own.
/// <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext"/> registers <see cref="AuditOptions"/> for such a context. Implement it
/// on the unit-of-work context. The service never writes the rows itself: the tables are append-only.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class CatalogDbContext(DbContextOptions&lt;CatalogDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), IAuditDbContext
/// {
///     public DbSet&lt;AuditRow&gt; AuditRows => Set&lt;AuditRow&gt;();
///
///     public DbSet&lt;AuditSealRow&gt; AuditSeals => Set&lt;AuditSealRow&gt;();
///
///     public DbSet&lt;AuditCheckpointRow&gt; AuditCheckpoints => Set&lt;AuditCheckpointRow&gt;();
///
///     public DbSet&lt;AuditAnchorRow&gt; AuditAnchors => Set&lt;AuditAnchorRow&gt;();
/// }
/// </code>
/// </example>
public interface IAuditDbContext
{
    /// <summary>Gets the rows of <c>yaf_audit</c>: one per insert, update and delete of an audited entity.</summary>
    DbSet<AuditRow> AuditRows { get; }

    /// <summary>Gets the rows of <c>yaf_audit_seals</c>: one per sealed audit row, the links of each tenant's hash chain.</summary>
    DbSet<AuditSealRow> AuditSeals { get; }

    /// <summary>Gets the rows of <c>yaf_audit_checkpoints</c>: the signed head of each tenant's chain at the end of a month.</summary>
    DbSet<AuditCheckpointRow> AuditCheckpoints { get; }

    /// <summary>Gets the rows of <c>yaf_audit_anchor</c>: the verified chain heads the default anchor recorded.</summary>
    DbSet<AuditAnchorRow> AuditAnchors { get; }
}
