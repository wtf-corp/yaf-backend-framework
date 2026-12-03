using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.UnitOfWork;

// The query transaction on PostgreSQL (04 §3, 05 §4): each test runs one query's work in a scope of its own database and reads the
// transaction's access mode from the store.
[Trait("Category", "Docker")]
public sealed class EfQueryTransactionTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task Execute_RunsInAReadOnlyTransaction()
    {
        using var host = await CreateHostAsync();
        using var scope = host.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();

        var result = await scope.ServiceProvider.GetRequiredService<IQueryTransaction>()
            .ExecuteAsync(async ct => Result.Success(await ReadOnlyAsync(context, ct).ConfigureAwait(true)), _ct);

        result.ShouldSucceed().Should().Be("on");
    }

    [Fact]
    public async Task Execute_AlwaysEndsTheTransaction()
    {
        using var host = await CreateHostAsync();
        using var scope = host.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        var transaction = scope.ServiceProvider.GetRequiredService<IQueryTransaction>();
        DateTimeOffset? inWork = null;

        var execute = async () => await transaction.ExecuteAsync<Result>(
            async ct =>
            {
                inWork = await TransactionStartedAsync(context, ct).ConfigureAwait(true);
                throw new InvalidOperationException("Work failed");
            },
            _ct).ConfigureAwait(true);

        await execute.Should().ThrowAsync<InvalidOperationException>();
        context.Database.CurrentTransaction.Should().BeNull();
        (await TransactionStartedAsync(context, _ct)).Should().NotBe(inWork!.Value);
        (await ReadOnlyAsync(context, _ct)).Should().Be("on");
    }

    [Fact]
    public async Task Execute_InsideAUnitOfWork_RunsInItsTransaction()
    {
        using var host = await CreateHostAsync();
        using var scope = host.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        var transaction = scope.ServiceProvider.GetRequiredService<IQueryTransaction>();

        var result = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            ct => transaction.ExecuteAsync(async token => Result.Success(await ReadOnlyAsync(context, token).ConfigureAwait(true)), ct),
            _ct);

        result.ShouldSucceed().Should().Be("off");
    }

    [Fact]
    public async Task Stream_HoldsTheTransactionUntilDisposed()
    {
        using var host = await CreateHostAsync();
        using var scope = host.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        var items = scope.ServiceProvider.GetRequiredService<IQueryTransaction>()
            .Stream(ct => ReadOnlyTwiceAsync(context, ct), _ct).GetAsyncEnumerator(_ct);

        (await items.MoveNextAsync()).Should().BeTrue();
        var first = items.Current;
        (await items.MoveNextAsync()).Should().BeTrue();
        var second = items.Current;
        var heldWhileEnumerated = context.Database.CurrentTransaction;
        await items.DisposeAsync();

        first.Should().Be("on");
        second.Should().Be("on");
        heldWhileEnumerated.Should().NotBeNull();
        context.Database.CurrentTransaction.Should().BeNull();
    }

    private async Task<UnitOfWorkHost> CreateHostAsync()
    {
        var connectionString = await UnitOfWorkHost.SeedAsync(postgres, _tenant, Course.Create(CourseId.New(), "Course"), _ct)
            .ConfigureAwait(true);
        return new UnitOfWorkHost(connectionString, _tenant, new CourseChangedHandler.Reaction());
    }

    // The access mode of the transaction the context's next command runs in: "on" in a read-only one.
    private static async Task<string> ReadOnlyAsync(CourseContext context, CancellationToken ct) =>
        (await context.Database.SqlQueryRaw<string>("SHOW transaction_read_only").ToListAsync(ct).ConfigureAwait(true)).Single();

    // When the transaction the context's next command runs in started: PostgreSQL keeps the value for the whole of a transaction.
    private static async Task<DateTimeOffset> TransactionStartedAsync(CourseContext context, CancellationToken ct) =>
        (await context.Database.SqlQueryRaw<DateTimeOffset>("SELECT transaction_timestamp()").ToListAsync(ct).ConfigureAwait(true)).Single();

    private static async IAsyncEnumerable<string> ReadOnlyTwiceAsync(CourseContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return await ReadOnlyAsync(context, ct).ConfigureAwait(true);
        yield return await ReadOnlyAsync(context, ct).ConfigureAwait(true);
    }
}
