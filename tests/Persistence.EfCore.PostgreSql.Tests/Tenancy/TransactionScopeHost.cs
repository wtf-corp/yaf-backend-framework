using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// A database with a small tenant-owned table of its own under row-level security, created without a migration, so that the tests of the
// transaction-scope interceptor read and write a table the policy binds before the shared fixture gets it (plan 0018, T30 and T88). Each
// scope registers the context as an app does.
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

        // RuntimeGrants granted the tables that existed before this one; the same grant, again, covers it.
        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(true);
        await context.Database.ExecuteSqlAsync($"SELECT set_config('yaf_test.runtime_role', {database.RuntimeRole}, false)", ct)
            .ConfigureAwait(true);
        await context.Database.ExecuteSqlAsync(
            $"""
            DO $$ BEGIN
                EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO %I', current_setting('yaf_test.runtime_role'));
            END $$
            """,
            ct).ConfigureAwait(true);
        return host;
    }

    public Scope Runtime(TenantId tenant) => new(_database.RuntimeConnectionString, FakeExecutionContext.ForUser(UserId.New(), tenant));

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

        public Scope(string connectionString, FakeExecutionContext context)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:notes", connectionString)]);
            builder.Services.AddSingleton<IExecutionContextAccessor>(context);
            builder.Services.AddSingleton(new TestClock().TimeProvider);
            builder.Services.AddYafApplication(_ => { });
            builder.AddYafPostgres<NoteContext>("notes");
            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = new NoteContext(
                _scope.ServiceProvider.GetRequiredService<DbContextOptions<NoteContext>>(),
                _scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        }

        public NoteContext Context { get; }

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

        public void Dispose()
        {
            Context.Dispose();
            _scope.Dispose();
            _services.Dispose();
        }
    }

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
}
