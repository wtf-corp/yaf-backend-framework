namespace YAF.Infrastructure.Jobs;

/// <summary>The settings of one queue of the job runner, bound from <c>Jobs:Queues:&lt;name&gt;</c> (<c>07</c> §1.1).</summary>
public sealed class JobQueueOptions
{
    /// <summary>Gets or sets how many jobs of the queue an instance runs at once (key <c>Jobs:Queues:&lt;name&gt;:MaxConcurrency</c>). The default is 4; at least 1.</summary>
    public int MaxConcurrency { get; set; } = 4;
}
