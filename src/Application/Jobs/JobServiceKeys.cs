namespace YAF.Application.Jobs;

// The service keys the jobs' packages share (plan 0032, T4). YAF.Infrastructure registers the runners' local signal under LocalSignal, and the
// listener of YAF.Persistence.EfCore.PostgreSql resolves it there, so that a notification it receives wakes the local runners and never sends
// another. Both read the one constant through the grants of ADR-0041, as they read OutboxServiceKeys, so the key cannot drift apart.
internal static class JobServiceKeys
{
    internal const string LocalSignal = "yaf.jobs.local";
}
