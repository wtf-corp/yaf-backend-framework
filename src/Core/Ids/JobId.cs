namespace YAF.Core.Ids;

/// <summary>Identifies one scheduled job: the id of its row in the job store, which its handler reads from the job context.</summary>
[TypedId]
public readonly partial record struct JobId;
