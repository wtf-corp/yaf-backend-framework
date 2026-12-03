using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Core.Ids;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// Before a save the tenant settings that row-level security reads go as a command of their own in the save's transaction, and every save
// has one; the first query of a transaction carries them in front of its own text (05 §4 item 2, §11; 04 §3; plan 0018, deviation 3;
// ADR-0036). The tests run as the runtime role, on the table of
// TransactionScopeHost, which the policy binds.
[Trait("Category", "Docker")]
public sealed class TransactionScopeTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Prefix =
        "SELECT set_config('yaf.tenant_ids', @yaf_tenant_ids, true), set_config('yaf.bypass_rls', @yaf_bypass_rls, true);";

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

    [Fact]
    public async Task Query_InATransaction_SeesItsTenantsRows()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        await host.SeedAsync(_tenant, "mine", _ct);
        await host.SeedAsync(TenantId.New(), "theirs", _ct);
        using var scope = host.Runtime(_tenant);

        var bodies = await scope.InTransactionAsync(() => scope.Context.Notes.Select(note => note.Body).ToListAsync(_ct), _ct);

        bodies.Should().Equal("mine");
    }

    [Fact]
    public async Task Query_CarriesTheSettingsInItsOwnCommand()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        using var scope = host.Runtime(_tenant);

        await scope.InTransactionAsync(() => scope.Context.Notes.ToListAsync(_ct), _ct);

        scope.Commands.Should().ContainSingle().Which.Text.Should().StartWith(Prefix).And.Contain("FROM notes");
    }

    [Fact]
    public async Task SecondCommand_HasNoPrefix()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        using var scope = host.Runtime(_tenant);

        await scope.InTransactionAsync(
            async () => (await scope.Context.Notes.ToListAsync(_ct).ConfigureAwait(true), await scope.Context.Notes.ToListAsync(_ct).ConfigureAwait(true)),
            _ct);

        scope.Commands.Select(command => command.Text.StartsWith(Prefix, StringComparison.Ordinal)).Should().Equal(true, false);
    }

    [Fact]
    public async Task MigrationCommand_IsLeftAlone()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        using var scope = host.Migrator(_tenant);
        var history = scope.Context.GetService<IHistoryRepository>();
        await history.CreateIfNotExistsAsync(_ct);

        await scope.InTransactionAsync(
            async () => (await history.GetAppliedMigrationsAsync(_ct).ConfigureAwait(true), await scope.Context.Notes.ToListAsync(_ct).ConfigureAwait(true)),
            _ct);

        scope.Commands.Select(command => (command.Source, command.Text.StartsWith(Prefix, StringComparison.Ordinal)))
            .Should().Equal((CommandSource.Migrations, false), (CommandSource.LinqQuery, true));
    }

    [Fact]
    public async Task NoContext_SendsNoTenant()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        using var scope = host.RuntimeWithoutContext();

        await scope.InTransactionAsync(() => scope.Context.Notes.ToListAsync(_ct), _ct);

        scope.Commands.Should().ContainSingle().Which.Parameters.Should()
            .Contain(KeyValuePair.Create<string, object?>("@yaf_tenant_ids", string.Empty))
            .And.Contain(KeyValuePair.Create<string, object?>("@yaf_bypass_rls", "off"));
    }

    [Fact]
    public async Task Values_AreParameters()
    {
        var other = TenantId.New();
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        using var scope = host.Runtime(FakeExecutionContext.ForUser(UserId.New(), _tenant).WithAdditionalTenants(other));

        await scope.InTransactionAsync(() => scope.Context.Notes.ToListAsync(_ct), _ct);

        var command = scope.Commands.Should().ContainSingle().Subject;
        command.Text.Should().StartWith(Prefix).And.NotContain(_tenant.Value.ToString()).And.NotContain(other.Value.ToString());
        command.Parameters.Should().Contain(KeyValuePair.Create<string, object?>("@yaf_tenant_ids", $"{_tenant.Value},{other.Value}"))
            .And.Contain(KeyValuePair.Create<string, object?>("@yaf_bypass_rls", "off"));
    }
}
