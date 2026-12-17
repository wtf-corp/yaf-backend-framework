using YAF.Infrastructure.Workers;

namespace IntegrationTestApp.Workers;

// The singleton worker of the test app (07 §5 item 4; plan 0032, T63): it counts its runs on this host and does nothing else. Only the hosts of
// SingletonWorkerAcceptanceTests register it (#1838).
internal sealed class CountingWorker : ISingletonWorker
{
    public const string WorkerName = "testapp.counting";

    private int _runs;

    public string Name => WorkerName;

    public TimeSpan Interval => TimeSpan.FromMinutes(1);

    public int Runs => Volatile.Read(ref _runs);

    public ValueTask RunAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _runs);
        return ValueTask.CompletedTask;
    }
}
