using System.Text.Json.Serialization;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Jobs;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.Jobs.Fixtures;

// The job type of the job store's tests (07 §1). Its handler is only listed, through a JobHandlerRegistration service, never run, so it is
// abstract and the generated registry of this assembly does not list it.
[Job("tests.course-reminder")]
internal sealed record CourseReminder(CourseId CourseId) : IJob;

// The scheduler writes a payload with the metadata of a JsonSerializerContext of the job type's assembly.
[JsonSerializable(typeof(CourseReminder))]
internal sealed partial class CourseJobsContext : JsonSerializerContext;

internal abstract class CourseReminderHandler : IJobHandler<CourseReminder>
{
    public abstract ValueTask<Result> HandleAsync(CourseReminder job, JobContext context, CancellationToken ct);
}
