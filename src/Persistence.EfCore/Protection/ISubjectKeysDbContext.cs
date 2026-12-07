using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the table of per-subject data keys, <c>yaf_subject_keys</c> (<c>05</c> §2, §6). Field protection
/// encrypts the personal members of a data-subject-owned memento with its subject's data key, kept in this table wrapped by the key ring, and
/// erasure destroys that key.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps <see cref="SubjectKeyRow"/> for a context that implements this interface, and
/// none for another; the service's next <c>dotnet ef migrations add</c> creates the table. The rows belong to tenants, so the migration calls
/// <c>EnableYafRowLevelSecurity("yaf_subject_keys")</c> after <c>CreateTable</c>, as for a table of the service's own. Implement it on the
/// unit-of-work context. The service never reads or writes the rows itself.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class CatalogDbContext(DbContextOptions&lt;CatalogDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), ISubjectKeysDbContext
/// {
///     public DbSet&lt;SubjectKeyRow&gt; SubjectKeys => Set&lt;SubjectKeyRow&gt;();
/// }
/// </code>
/// </example>
public interface ISubjectKeysDbContext
{
    /// <summary>Gets the rows of <c>yaf_subject_keys</c>: one per data subject and tenant whose data key exists, and those destroyed.</summary>
    DbSet<SubjectKeyRow> SubjectKeys { get; }
}
