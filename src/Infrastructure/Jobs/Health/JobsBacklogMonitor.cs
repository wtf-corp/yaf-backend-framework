using System.Collections.Concurrent;

namespace YAF.Infrastructure.Jobs.Health;

// The backlog of each queue as its runner measured it last, one per host: each runner records its measurement and JobsHealthCheck reads them.
internal sealed class JobsBacklogMonitor
{
    private readonly ConcurrentDictionary<string, JobBacklog> _last = new(StringComparer.Ordinal);

    public ICollection<JobBacklog> Last => _last.Values;

    public void Record(string queue, JobBacklog backlog) => _last[queue] = backlog;
}
