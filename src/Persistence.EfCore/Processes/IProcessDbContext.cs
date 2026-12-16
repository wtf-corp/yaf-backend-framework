namespace YAF.Persistence.EfCore.Processes;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the store of process managers' state (<c>05</c> §2, <c>04</c> §9): the table
/// <c>yaf_process_state</c>, one row per process, written in the transaction of the unit of work that handles the process's message.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps <see cref="ProcessStateRow"/> for a context that implements this interface, and
/// not for another; the service's next <c>dotnet ef migrations add</c> creates the table and its unique index. The rows belong to tenants, so
/// the migration calls <c>EnableYafRowLevelSecurity("yaf_process_state")</c> after <c>CreateTable</c>. The call is not generated: on
/// PostgreSQL the migrator refuses to finish when it is missing (with <c>Persistence:DisableRowLevelSecurity</c> it only warns), and
/// <c>RowLevelSecurityAssert</c> of <c>YAF.Testing.Integration</c> fails a service's test. The interface shows no set of rows: the service
/// never reads or writes them itself. Implement it on the unit-of-work context.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class RegistrationsDbContext(DbContextOptions&lt;RegistrationsDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), IProcessDbContext;
/// </code>
/// </example>
public interface IProcessDbContext;
