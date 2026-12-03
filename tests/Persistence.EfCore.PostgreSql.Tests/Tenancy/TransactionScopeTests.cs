using YAF.Core.Ids;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// Before a save the tenant settings that row-level security reads go as a command of their own in the save's transaction, and every save
// has one (05 §4 item 2, §11; 04 §3; plan 0018, deviation 3; ADR-0036). The tests run as the runtime role, on the table of
// TransactionScopeHost, which the policy binds.
[Trait("Category", "Docker")]
public sealed class TransactionScopeTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task Save_AsFirstCommand_WritesItsRows()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        using var scope = host.Runtime(_tenant);
        scope.Context.Notes.Add(new TransactionScopeHost.NoteData { Id = Guid.CreateVersion7(), Body = "written" });

        await scope.InTransactionAsync(() => scope.Context.SaveChangesAsync(_ct), _ct);

        (await host.StoredAsync(_tenant, _ct)).Should().Equal("written");
    }

    [Fact]
    public async Task Save_WithoutAnExplicitTransaction_GetsOne()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        using var scope = host.Runtime(_tenant);
        scope.Context.Notes.Add(new TransactionScopeHost.NoteData { Id = Guid.CreateVersion7(), Body = "written" });

        await scope.Context.SaveChangesAsync(_ct);

        (await host.StoredAsync(_tenant, _ct)).Should().Equal("written");
    }
}
