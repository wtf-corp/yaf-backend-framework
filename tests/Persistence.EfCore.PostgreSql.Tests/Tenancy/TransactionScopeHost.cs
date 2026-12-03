using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// A database with a small tenant-owned table of its own under row-level security, created without a migration, so that the tests of the
// transaction-scope interceptor read and write a table the policy binds before the shared fixture gets it (plan 0018, T30 and T88). Each
// scope registers the context as an app does and records the reader commands and the non-query commands, other than a migration's, that EF
// Core sends, after YAF's interceptors changed them.
internal sealed class TransactionScopeHost
{
    private readonly YafTestDatabase _database;

    private TransactionScopeHost(YafTestDatabase database) => _database = database;

    // Creates the database with the two logins, then, as the migrator, the table of NoteContext, its policy and the runtime role's grant.
    public static async Task<TransactionScopeHost> CreateAsync(YafPostgreSqlFixture postgres, CancellationToken ct)
    {
        var database = await RuntimeGrants.CreateDatabaseAsync(postgres, $"transaction_scope_{Guid.CreateVersion7():N}", ct)
            .ConfigureAwait(true);
        var host = new TransactionScopeHost(database);
        using var scope = host.Migrator(TenantId.New());
        var context = scope.Context;
        await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(ct).ConfigureAwait(true);
        var policy = new MigrationBuilder(context.Database.ProviderName)
            .EnableYafRowLevelSecurity(context.Model.FindEntityType(typeof(NoteData))!.GetTableName()!);
        foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(policy.Operations))
        {
            await command.ExecuteNonQueryAsync(context.GetService<IRelationalConnection>(), cancellationToken: ct).ConfigureAwait(true);
        }

        // RuntimeGrants granted the tables that existed before this one; the same grant, again, covers it, in a transaction, since a
        // command outside one runs read-only (T31).
        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(true);
        await context.Database.ExecuteSqlAsync($"SELECT set_config('yaf_test.runtime_role', {database.RuntimeRole}, false)", ct)
            .ConfigureAwait(true);
        await scope.InTransactionAsync(
            () => context.Database.ExecuteSqlAsync(
                $"""
                DO $$ BEGIN
                    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO %I', current_setting('yaf_test.runtime_role'));
                END $$
                """,
                ct),
            ct).ConfigureAwait(true);
        return host;
    }

    public Scope Runtime(TenantId tenant) => Runtime(FakeExecutionContext.ForUser(UserId.New(), tenant));

    public Scope Runtime(FakeExecutionContext context) => new(_database.RuntimeConnectionString, context);

    // A scope whose accessor is the one AddYafApplication registers, with no execution context set.
    public Scope RuntimeWithoutContext() => new(_database.RuntimeConnectionString, null);

    // A scope whose context is registered with AddYafDbContext and UseNpgsql alone, so it has no TransactionScopeInterceptor.
    public Scope RuntimeWithoutInterceptor(TenantId tenant)
        => new(_database.RuntimeConnectionString, FakeExecutionContext.ForUser(UserId.New(), tenant), postgres: false);

    public Scope Migrator(TenantId tenant) => new(_database.MigratorConnectionString, FakeExecutionContext.ForUser(UserId.New(), tenant));

    // Stores a note of the tenant as the runtime role, with the tenant set for the whole session, so that the seed does not depend on the
    // interceptor under test.
    public async Task SeedAsync(TenantId tenant, string body, CancellationToken ct)
    {
        using var scope = await SessionAsync(tenant, ct).ConfigureAwait(true);
        scope.Context.Notes.Add(new NoteData { Id = Guid.CreateVersion7(), Body = body });
        await scope.Context.SaveChangesAsync(ct).ConfigureAwait(true);
    }

    // Reads the bodies of the tenant's notes as the runtime role, with the tenant set for the whole session, as SeedAsync writes them.
    public async Task<List<string>> StoredAsync(TenantId tenant, CancellationToken ct)
    {
        using var scope = await SessionAsync(tenant, ct).ConfigureAwait(true);
        return await scope.Context.Notes.Select(note => note.Body).ToListAsync(ct).ConfigureAwait(true);
    }

    private async Task<Scope> SessionAsync(TenantId tenant, CancellationToken ct)
    {
        var scope = Runtime(tenant);
        await scope.Context.Database.OpenConnectionAsync(ct).ConfigureAwait(true);
        await scope.Context.Database.ExecuteSqlAsync($"SELECT set_config('yaf.tenant_ids', {tenant.Value.ToString()}, false)", ct)
            .ConfigureAwait(true);
        return scope;
    }

    internal sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;
        private readonly CommandRecorder _recorder = new();

        public Scope(string connectionString, FakeExecutionContext? context, bool postgres = true)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:notes", connectionString)]);
            if (context is not null)
            {
                builder.Services.AddSingleton<IExecutionContextAccessor>(context);
            }

            builder.Services.AddSingleton(new TestClock().TimeProvider);
            builder.Services.AddYafApplication(_ => { });
            if (postgres)
            {
                builder.AddYafPostgres<NoteContext>("notes");
            }
            else
            {
                builder.Services.AddYafDbContext<NoteContext>(options => options.UseNpgsql(connectionString));
            }

            builder.Services.ConfigureDbContext<NoteContext>(options => options.AddInterceptors(_recorder));
            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = new NoteContext(
                _scope.ServiceProvider.GetRequiredService<DbContextOptions<NoteContext>>(),
                _scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        }

        public NoteContext Context { get; }

        public IReadOnlyList<RecordedCommand> Commands => _recorder.Commands;

        // Runs the work in a transaction of its own, under the context's execution strategy, and commits it.
        public Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken ct)
            => Context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                var transaction = await Context.Database.BeginTransactionAsync(ct).ConfigureAwait(true);
                await using (transaction.ConfigureAwait(true))
                {
                    var result = await work().ConfigureAwait(true);
                    await transaction.CommitAsync(ct).ConfigureAwait(true);
                    return result;
                }
            });

        // Runs the work in the scope's query transaction, over the context that transaction belongs to.
        public ValueTask<TResult> InQueryTransactionAsync<TResult>(Func<NoteContext, CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
            where TResult : IResult
        {
            var context = _scope.ServiceProvider.GetRequiredService<NoteContext>();
            return _scope.ServiceProvider.GetRequiredService<IQueryTransaction>().ExecuteAsync(token => work(context, token), ct);
        }

        public void Dispose()
        {
            Context.Dispose();
            _scope.Dispose();
            _services.Dispose();
        }
    }

    internal sealed record RecordedCommand(CommandSource Source, string Text, IReadOnlyDictionary<string, object?> Parameters);

    internal sealed class NoteData : AggregateData
    {
        public string Body { get; set; } = string.Empty;
    }

    internal sealed class NoteContext(DbContextOptions<NoteContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        public DbSet<NoteData> Notes => Set<NoteData>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<NoteData>().Property(note => note.Body).HasMaxLength(200);
            modelBuilder.ApplyYafModel(this);
        }
    }

    // Registered after YAF's interceptors, so it sees each reader and non-query command as it goes to the database. A migration's non-query
    // commands, such as creating the history table, are not recorded.
    private sealed class CommandRecorder : DbCommandInterceptor
    {
        public List<RecordedCommand> Commands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Record(command, eventData);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command, eventData);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            if (eventData.CommandSource != CommandSource.Migrations)
            {
                Record(command, eventData);
            }

            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(NonQueryExecuting(command, eventData, result));

        private void Record(DbCommand command, CommandEventData eventData) => Commands.Add(new RecordedCommand(
            eventData.CommandSource,
            command.CommandText,
            command.Parameters.Cast<DbParameter>().ToDictionary(parameter => parameter.ParameterName, parameter => (object?)parameter.Value)));
    }
}
