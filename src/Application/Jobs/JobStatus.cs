namespace YAF.Application.Jobs;

/// <summary>Where a job stands in the job store (<c>07</c> §1), as <see cref="IJobAdmin"/> shows it.</summary>
public enum JobStatus
{
    /// <summary>Waiting to run, from its <see cref="JobInfo.NotBefore"/> on.</summary>
    Pending = 0,

    /// <summary>Claimed by a runner, which runs its handler.</summary>
    Running = 1,

    /// <summary>Its handler succeeded. Kept for <c>Jobs:Retention</c>, then purged.</summary>
    Succeeded = 2,

    /// <summary>Not tried again: its handler returned <see cref="JobErrors.Abandon"/>, or an operator cancelled it.</summary>
    Failed = 3,

    /// <summary>Set aside after its last attempt failed, until an operator requeues or cancels it.</summary>
    Parked = 4,
}
