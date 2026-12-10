using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the inbox (<c>05</c> §2, <c>06</c> §4, §6): the table <c>yaf_inbox</c>, one row per message a
/// consumer has handled, written in the handler's transaction, and the table <c>yaf_inbox_dead</c>, where the consumer runtime keeps the
/// messages it dead-letters on a transport without <c>DeadLetter</c>.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps <see cref="InboxRow"/> and <see cref="InboxDeadRow"/> for a context that
/// implements this interface, and not for another; the service's next <c>dotnet ef migrations add</c> creates both tables. The rows belong to
/// tenants, so the migration calls <c>EnableYafRowLevelSecurity</c> for each table after its <c>CreateTable</c>. Implement it on the
/// unit-of-work context and name that context in <see cref="YafMessagingPersistenceExtensions.UseInbox{TContext}"/>. The service never reads
/// or writes the rows itself.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class RegistrationsDbContext(DbContextOptions&lt;RegistrationsDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), IInboxDbContext
/// {
///     public DbSet&lt;InboxRow&gt; Inbox => Set&lt;InboxRow&gt;();
///
///     public DbSet&lt;InboxDeadRow&gt; InboxDead => Set&lt;InboxDeadRow&gt;();
/// }
/// </code>
/// </example>
public interface IInboxDbContext
{
    /// <summary>Gets the rows of <c>yaf_inbox</c>: one per message a consumer has handled.</summary>
    DbSet<InboxRow> Inbox { get; }

    /// <summary>Gets the rows of <c>yaf_inbox_dead</c>: one per message dead-lettered on a transport without <c>DeadLetter</c>.</summary>
    DbSet<InboxDeadRow> InboxDead { get; }
}
