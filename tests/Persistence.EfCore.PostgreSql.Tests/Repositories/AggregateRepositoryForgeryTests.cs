using Microsoft.EntityFrameworkCore;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Repositories;

// A version forged through IAggregateStateSync is refused: the repository compares with the version the store read (deviation 11,
// condition 2). This file calls SyncVersion on purpose; .editorconfig turns YAF2011 off for it alone.
[Trait("Category", "Docker")]
public sealed class AggregateRepositoryForgeryTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    [Fact]
    public async Task UpdateAsync_VersionForgedThroughSyncVersion_ThrowsConcurrencyConflict()
    {
        var ct = TestContext.Current.CancellationToken;
        var tenant = TenantId.New();
        var id = CourseId.New();
        var connectionString = await CourseScope.SeedAsync(postgres, tenant, Course.Create(id, "Original"), ct);
        using (var scope = new CourseScope(connectionString, tenant))
        {
            var course = (await scope.Repository.FindAsync(id, ct))!;
            ((IAggregateStateSync)course).SyncVersion(AggregateVersion.From(Guid.CreateVersion7()));
            course.Rename("Forged");

            var update = () => scope.Repository.UpdateAsync(course, ct).AsTask();

            await update.Should().ThrowAsync<ConcurrencyConflictException>();
            await scope.Context.SaveChangesAsync(ct);
        }

        using var later = new CourseScope(connectionString, tenant);
        var stored = await later.Context.Courses.AsNoTracking().SingleAsync(ct);
        stored.Title.Should().Be("Original");
    }
}
