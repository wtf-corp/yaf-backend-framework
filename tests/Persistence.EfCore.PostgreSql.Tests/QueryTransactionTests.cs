using Microsoft.EntityFrameworkCore;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Pipeline;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Core.Ids;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests;

// A write in a query is refused by the store (04 §11, 05 §11 transactions): the pipeline runs the query in a READ ONLY transaction.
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
}
