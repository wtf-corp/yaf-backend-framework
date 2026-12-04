using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests;

// The helper fails for a tenant-owned table of the model, a child with the shadow tenant included, that does not have row-level security
// enabled and forced and the policy yaf_tenant, and names it (05 §4; 15 §4 rule 7; plan 0018, T49). Each test builds its own database with
// the tables of ShelfContext and the policy on its two tenant-owned tables, as their migration would.
[Trait("Category", "Docker")]
[Control("S4")]
public sealed class RowLevelSecurityAssertTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProtectedModel_Passes()
    {
        using var scope = await ProtectedDatabaseAsync().ConfigureAwait(true);

        var check = () => RowLevelSecurityAssert.AllTenantTablesProtectedAsync(scope.Context, _ct);

        await check.Should().NotThrowAsync().ConfigureAwait(true);
    }

    [Fact]
    public async Task TableWithoutThePolicy_FailsNamingIt()
    {
        using var scope = await ProtectedDatabaseAsync("DROP POLICY yaf_tenant ON books").ConfigureAwait(true);

        var check = () => RowLevelSecurityAssert.AllTenantTablesProtectedAsync(scope.Context, _ct);

        await check.Should().ThrowAsync<YafAssertionException>().WithMessage("*'books'*yaf_tenant*").ConfigureAwait(true);
    }

    [Fact]
    public async Task TableWithoutForce_FailsNamingIt()
    {
        using var scope = await ProtectedDatabaseAsync("ALTER TABLE shelves NO FORCE ROW LEVEL SECURITY").ConfigureAwait(true);

        var check = () => RowLevelSecurityAssert.AllTenantTablesProtectedAsync(scope.Context, _ct);

        await check.Should().ThrowAsync<YafAssertionException>().WithMessage("*'shelves'*forced*").ConfigureAwait(true);
    }

    // The table genres has no tenant and no policy.
    [Fact]
    public async Task SharedTable_IsNotRequired()
    {
        using var scope = await ProtectedDatabaseAsync("ALTER TABLE shelves NO FORCE ROW LEVEL SECURITY").ConfigureAwait(true);

        var check = () => RowLevelSecurityAssert.AllTenantTablesProtectedAsync(scope.Context, _ct);

        (await check.Should().ThrowAsync<YafAssertionException>().ConfigureAwait(true)).Which.Message.Should().NotContain("genres");
    }

    // A new database with the tables of ShelfContext, a row in each, and the policy on shelves and books, then the statement that undoes
    // part of it, run as a migration's. Creating the rows also shows CA1812 that the data classes are used.
    private async Task<Scope> ProtectedDatabaseAsync(string? undo = null)
    {
        var scope = new Scope(await postgres.CreateDatabaseAsync($"rls_assert_{Guid.CreateVersion7():N}").ConfigureAwait(true));
        var context = scope.Context;
        await context.Database.EnsureCreatedAsync(_ct).ConfigureAwait(true);
        context.AddRange(new ShelfData { Id = Guid.CreateVersion7(), Books = { new BookData { Id = Guid.CreateVersion7() } } }, new GenreData());
        await context.SaveChangesAsync(_ct).ConfigureAwait(true);
        var policy = new MigrationBuilder(context.Database.ProviderName).EnableYafRowLevelSecurity("shelves").EnableYafRowLevelSecurity("books");
        if (undo is not null)
        {
            policy.Sql(undo);
        }

        foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(policy.Operations))
        {
            await command.ExecuteNonQueryAsync(context.GetService<IRelationalConnection>(), cancellationToken: _ct).ConfigureAwait(true);
        }

        return scope;
    }

    private sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;

        public Scope(string connectionString)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:shelves", connectionString)]);
            builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
            builder.Services.AddSingleton(new TestClock().TimeProvider);
            builder.AddYafPostgres<ShelfContext>("shelves");
            _services = builder.Services.BuildServiceProvider();
            Context = new ShelfContext(
                _services.GetRequiredService<DbContextOptions<ShelfContext>>(), _services.GetRequiredService<IYafDbContextServices>());
        }

        public ShelfContext Context { get; }

        public void Dispose()
        {
            Context.Dispose();
            _services.Dispose();
        }
    }

    private sealed class ShelfData : AggregateData
    {
        public List<BookData> Books { get; } = [];
    }

    // A child: the model gives it the shadow property TenantId.
    private sealed class BookData : OwnedEntityData;

    [SharedAcrossTenants("test fixture")]
    private sealed class GenreData
    {
        public Guid Id { get; set; }
    }

    private sealed class ShelfContext(DbContextOptions<ShelfContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ShelfData>(shelf =>
            {
                shelf.ToTable("shelves");
                shelf.HasMany(data => data.Books).WithOne().HasForeignKey("ShelfId").IsRequired();
            });
            modelBuilder.Entity<BookData>().ToTable("books");
            modelBuilder.Entity<GenreData>().ToTable("genres");
            modelBuilder.ApplyYafModel(this);
        }
    }
}
