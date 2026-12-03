using Microsoft.EntityFrameworkCore;
using Npgsql;
using YAF.Core.Ids;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// A command outside any transaction runs in the implicit transaction of its own batch, read-only and with the tenant settings in front, so
// that no store command runs without a transaction (04 §3; 05 §4 item 2, §11; plan 0018, T31). The tests run as the runtime role, on the
// table of TransactionScopeHost, which the policy binds.
[Trait("Category", "Docker")]
public sealed class ImplicitTransactionTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task Query_WithoutATransaction_SeesItsTenantsRows()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        await host.SeedAsync(_tenant, "mine", _ct);
        await host.SeedAsync(TenantId.New(), "theirs", _ct);
        using var scope = host.Runtime(_tenant);

        var bodies = await scope.Context.Notes.Select(note => note.Body).ToListAsync(_ct);

        bodies.Should().Equal("mine");
    }

    [Fact]
    public async Task Write_WithoutATransaction_IsRefusedAsReadOnly()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        await host.SeedAsync(_tenant, "mine", _ct);
        using var scope = host.Runtime(_tenant);

        var delete = () => scope.Context.Notes.ExecuteDeleteAsync(_ct);

        (await delete.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.ReadOnlySqlTransaction);
        (await host.StoredAsync(_tenant, _ct)).Should().Equal("mine");
    }

    [Fact]
    public async Task NextCommand_OnTheSameConnection_HasNoTenant()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        await host.SeedAsync(_tenant, "mine", _ct);
        using var scope = host.Runtime(_tenant);
        await scope.Context.Database.OpenConnectionAsync(_ct);

        var bodies = await scope.Context.Notes.Select(note => note.Body).ToListAsync(_ct);
        var next = await CountWithoutInterceptorsAsync(scope.Context);

        bodies.Should().Equal("mine");
        next.Should().Be(0);
    }

    // Counts the notes with a command of its own on the context's open connection, past EF Core and so past its interceptors.
    private async Task<long> CountWithoutInterceptorsAsync(TransactionScopeHost.NoteContext context)
    {
        var command = context.Database.GetDbConnection().CreateCommand();
        await using (command.ConfigureAwait(true))
        {
            command.CommandText = "SELECT count(*) FROM notes";
            return (long)(await command.ExecuteScalarAsync(_ct).ConfigureAwait(true))!;
        }
    }
}
