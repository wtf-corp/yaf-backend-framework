using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Application.Authorization;
using YAF.Core.Ids;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// The tenant settings stay right for every kind of command and through the whole transaction: a scalar command gets its own value back, a
// non-query command reports its own rows, and the settings go again after a rollback to a savepoint, when an elevation opens or closes and
// in a retried transaction (05 §4 item 2, §11; 04 §7; plan 0018, research §6). The tests run as the runtime role, on the table of
// TransactionScopeHost, which the policy binds.
[Trait("Category", "Docker")]
public sealed class TransactionScopeCommandTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Bypass = "SELECT current_setting('yaf.bypass_rls', true)";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task Scalar_AsFirstCommand_ReturnsTheQuerysValue()
    {
        var host = await SeededAsync();
        using var scope = host.Runtime(_tenant);

        var count = await scope.InTransactionAsync(() => ScalarAsync(scope.Context, "SELECT count(*) FROM notes"), _ct);

        count.Should().Be(2L);
    }

    [Fact]
    public async Task ExecuteUpdate_AsFirstCommand_ReportsItsRows()
    {
        var host = await SeededAsync();
        using var scope = host.Runtime(_tenant);

        var rows = await scope.InTransactionAsync(
            () => scope.Context.Notes.ExecuteUpdateAsync(setters => setters.SetProperty(note => note.Body, "changed"), _ct),
            _ct);

        rows.Should().Be(2);
    }

    [Fact]
    public async Task ExecuteSqlRaw_AsFirstCommand_SeesItsTenant()
    {
        var host = await SeededAsync();
        using var scope = host.Runtime(_tenant);

        var rows = await scope.InTransactionAsync(
            () => scope.Context.Database.ExecuteSqlRawAsync("UPDATE notes SET body = 'changed'", _ct),
            _ct);

        rows.Should().Be(2);
        (await host.StoredAsync(_tenant, _ct)).Should().Equal("changed", "changed");
    }

    [Fact]
    public async Task RollbackToSavepoint_SendsThemAgain()
    {
        var host = await SeededAsync();
        using var scope = host.Runtime(_tenant);

        var bodies = await scope.InTransactionAsync(
            async () =>
            {
                var transaction = scope.Context.Database.CurrentTransaction!;
                await transaction.CreateSavepointAsync("before", _ct).ConfigureAwait(true);
                await scope.Context.Notes.ToListAsync(_ct).ConfigureAwait(true);
                await transaction.RollbackToSavepointAsync("before", _ct).ConfigureAwait(true);
                return await scope.Context.Notes.Select(note => note.Body).ToListAsync(_ct).ConfigureAwait(true);
            },
            _ct);

        bodies.Should().Equal("mine", "mine");
    }

    [Fact]
    public async Task Elevation_OpenedMidTransaction_TurnsBypassOn()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        using var scope = host.Runtime(FakeExecutionContext.ForSystem("test:elevation", _tenant));

        var bypass = await scope.InTransactionAsync(
            async () =>
            {
                await scope.Context.Notes.ToListAsync(_ct).ConfigureAwait(true);
                await using (await ElevateAsync(scope).ConfigureAwait(true))
                {
                    return await ScalarAsync(scope.Context, Bypass).ConfigureAwait(true);
                }
            },
            _ct);

        bypass.Should().Be("on");
    }

    [Fact]
    public async Task Elevation_Closed_TurnsBypassOff()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct);
        using var scope = host.Runtime(FakeExecutionContext.ForSystem("test:elevation", _tenant));

        var bypass = await scope.InTransactionAsync(
            async () =>
            {
                await using (await ElevateAsync(scope).ConfigureAwait(true))
                {
                    await scope.Context.Notes.ToListAsync(_ct).ConfigureAwait(true);
                }

                return await ScalarAsync(scope.Context, Bypass).ConfigureAwait(true);
            },
            _ct);

        bypass.Should().Be("off");
    }

    [Fact]
    public async Task RetriedTransaction_SendsThemAgain()
    {
        var host = await SeededAsync();
        using var scope = host.Runtime(_tenant);
        var attempts = new Queue<Func<Task<List<string>>>>(
        [
            async () =>
            {
                await scope.Context.Notes.ToListAsync(_ct).ConfigureAwait(true);
                await scope.Context.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE EXCEPTION 'retry' USING ERRCODE = '40001'; END $$", _ct)
                    .ConfigureAwait(true);
                return [];
            },
            () => scope.Context.Notes.Select(note => note.Body).ToListAsync(_ct),
        ]);

        var bodies = await scope.InTransactionAsync(() => attempts.Dequeue()(), _ct);

        bodies.Should().Equal("mine", "mine");
    }

    // A database with two notes of the test's tenant and one of another.
    private async Task<TransactionScopeHost> SeededAsync()
    {
        var host = await TransactionScopeHost.CreateAsync(postgres, _ct).ConfigureAwait(true);
        await host.SeedAsync(_tenant, "mine", _ct).ConfigureAwait(true);
        await host.SeedAsync(_tenant, "mine", _ct).ConfigureAwait(true);
        await host.SeedAsync(TenantId.New(), "theirs", _ct).ConfigureAwait(true);
        return host;
    }

    // Opens a cross-tenant elevation in the scope, through the ITenantElevation that AddYafApplication registers.
    private ValueTask<IAsyncDisposable> ElevateAsync(TransactionScopeHost.Scope scope)
        => scope.Context.GetService<ITenantElevation>().CrossTenantAsync("read every tenant", _ct);

    // Runs the text as a scalar command through EF Core, so that the interceptors see it as one.
    private Task<object?> ScalarAsync(DbContext context, string sql)
        => context.GetService<IRawSqlCommandBuilder>().Build(sql).ExecuteScalarAsync(
            new RelationalCommandParameterObject(
                context.GetService<IRelationalConnection>(),
                null,
                null,
                context,
                context.GetService<IRelationalCommandDiagnosticsLogger>()),
            _ct);
}
