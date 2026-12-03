using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing.Integration;
using ChangeCourse = Persistence.EfCore.PostgreSql.Tests.Pipeline.ChangeCourseHandler.Command;

namespace Persistence.EfCore.PostgreSql.Tests;

// The tenant of an insert (05 §2, §11 tenant, the part M3 builds): a row of another tenant than the execution context's is refused when the
// unit of work saves, and the command writes nothing. Filters and row-level security come with M4.
[Trait("Category", "Docker")]
public sealed class TenantTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    [Fact]
    public async Task InsertWithForeignTenant_IsRefusedAndWritesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var tenant = TenantId.New();
        var id = CourseId.New();
        var foreign = CourseId.New();
        using var host = new UnitOfWorkHost(
            await UnitOfWorkHost.SeedAsync(postgres, tenant, Course.Create(id, "Course"), ct), tenant, new CourseChangedHandler.Reaction());
        using var scope = host.CreateScope();
        var courses = scope.ServiceProvider.GetRequiredService<ICourseRepository>();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();

        var send = () => dispatcher.SendAsync(
            new ChangeCourse(id, async (course, token) =>
            {
                course.Rename("Renamed");
                await courses.AddAsync(Course.Create(foreign, "Foreign"), token).ConfigureAwait(true);
                context.Courses.Local.Single(data => data.Id == foreign.Value).TenantId = TenantId.New().Value;
                return Result.Success();
            }),
            ct).AsTask();

        await send.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage($"A row of {nameof(CourseData)} belongs to another tenant than the execution context; the save is refused.");
        (await host.StoredAsync(id, ct))!.Title.Should().Be("Course");
        (await host.StoredAsync(foreign, ct)).Should().BeNull();
    }
}
