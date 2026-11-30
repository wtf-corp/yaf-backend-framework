namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The repository of the test model, as an application declares one (05 §3); the store tests implement it on the repository base.
internal interface ICourseRepository
{
    ValueTask<Course?> FindAsync(CourseId id, CancellationToken ct);

    ValueTask AddAsync(Course course, CancellationToken ct);

    ValueTask UpdateAsync(Course course, CancellationToken ct);

    ValueTask RemoveAsync(Course course, CancellationToken ct);
}
