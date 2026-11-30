using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain;
using YAF.Testing;
using YAF.Testing.Integration;
using ChangeCourse = Persistence.EfCore.PostgreSql.Tests.Pipeline.ChangeCourseHandler.Command;

namespace Persistence.EfCore.PostgreSql.Tests;

// A version forged through IAggregateStateSync fails the save through the pipeline and overwrites nothing (deviation 11, condition 2).
// The forged version is the one the store holds after another command committed, the one a forger would need to overwrite that change.
// This file calls SyncVersion on purpose; .editorconfig turns YAF2011 off for it alone.
[Trait("Category", "Docker")]
public sealed class ForgedVersionTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    [Fact]
    public async Task ForgedVersion_FailsWithConflictAndOverwritesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var tenant = TenantId.New();
        var id = CourseId.New();
        using var host = new UnitOfWorkHost(
            await UnitOfWorkHost.SeedAsync(postgres, tenant, Course.Create(id, "Course"), ct), tenant, new CourseChangedHandler.Reaction());
        Guid stored = default;

        var result = await host.SendAsync(
            new ChangeCourse(id, async (course, token) =>
            {
                (await host.SendAsync(ChangeCourse.Applying(id, other => other.Rename("Renamed by another command")), token).ConfigureAwait(true))
                    .ShouldSucceed();
                stored = (await host.StoredAsync(id, token).ConfigureAwait(true))!.Version;
                ((IAggregateStateSync)course).SyncVersion(AggregateVersion.From(stored));
                course.Rename("Forged");
                return Result.Success();
            }),
            ct);

        result.ShouldFailWith(ApplicationErrors.ConcurrencyConflict);
        var row = (await host.StoredAsync(id, ct))!;
        row.Title.Should().Be("Renamed by another command");
        row.Version.Should().Be(stored);
    }
}
