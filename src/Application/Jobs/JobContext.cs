using YAF.Core.Ids;

namespace YAF.Application.Jobs;

/// <summary>What the job runner knows of the job an <see cref="IJobHandler{TJob}"/> runs.</summary>
/// <param name="JobId">The job's id, the id of its row; the same at every attempt, so it serves as the idempotency key of an external call.</param>
/// <param name="Name">The job's name (<see cref="JobAttribute"/>).</param>
/// <param name="Queue">The queue the job runs on, such as <c>default</c>.</param>
/// <param name="Attempt">Which attempt this is; 1 at the first.</param>
public sealed record JobContext(JobId JobId, string Name, string Queue, int Attempt);
