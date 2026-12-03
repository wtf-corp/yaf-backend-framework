using Microsoft.EntityFrameworkCore;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Pipeline;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests;

// A write in a query is refused by the store (04 §11, 05 §11 transactions): the pipeline runs the query in a READ ONLY transaction. With
// AddYafPostgres its first query carries the access mode, so it costs no round trip of its own (plan 0018, T91).
[Trait("Category", "Docker")]
public sealed class QueryTransactionTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    [Fact]
    public async Task Insert_IsRefusedByTheStore()
    {
        var ct = TestContext.Current.CancellationToken;
        var tenant = TenantId.New();
        var added = CourseId.New();
        using var host = new UnitOfWorkHost(
            await UnitOfWorkHost.SeedAsync(postgres, tenant, Course.Create(CourseId.New(), "Course"), ct), tenant, new CourseChangedHandler.Reaction());

        var send = () => host.SendAsync(new AddCourseInQueryHandler.Query(added), ct);

        (await send.Should().ThrowAsync<DbUpdateException>()).WithInnerException<PostgresException>()
            .Which.SqlState.Should().Be(PostgresErrorCodes.ReadOnlySqlTransaction);
        (await host.StoredAsync(added, ct)).Should().BeNull();
    }

    [Fact]
    public async Task QueryTransaction_SendsOneCommandForItsFirstQuery()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await TransactionScopeHost.CreateAsync(postgres, ct);
        using var scope = host.Runtime(TenantId.New());

        await scope.InQueryTransactionAsync(
            async (context, token) => Result.Success(await context.Notes.ToListAsync(token).ConfigureAwait(true)),
            ct);

        scope.Commands.Should().ContainSingle().Which.Text.Should().StartWith("SET TRANSACTION READ ONLY;").And.Contain("FROM notes");
    }

    [Fact]
    public async Task QueryTransaction_WithoutTheInterceptor_StaysReadOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = await TransactionScopeHost.CreateAsync(postgres, ct);
        using var scope = host.RuntimeWithoutInterceptor(TenantId.New());

        var insert = async () => await scope.InQueryTransactionAsync(
            async (context, token) => Result.Success(
                await context.Database.ExecuteSqlAsync($"INSERT INTO notes (body) VALUES ('written')", token).ConfigureAwait(true)),
            ct).ConfigureAwait(true);

        (await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.ReadOnlySqlTransaction);
    }
}
