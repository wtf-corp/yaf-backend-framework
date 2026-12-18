using YAF.Application.Authorization;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.CloseFinishedSessions;

/// <summary>An elevation that records its reasons and whether it is open.</summary>
internal sealed class RecordingElevation : ITenantElevation
{
    private readonly List<string> _reasons = [];

    public bool IsOpen { get; private set; }

    public IReadOnlyList<string> Reasons => _reasons;

    public ValueTask<IAsyncDisposable> CrossTenantAsync(string reason, CancellationToken ct)
    {
        IsOpen = true;
        _reasons.Add(reason);
        return ValueTask.FromResult<IAsyncDisposable>(Scope.Of(this));
    }

    // Disposing the scope closes the elevation.
    private sealed class Scope(RecordingElevation elevation) : IAsyncDisposable
    {
        public static Scope Of(RecordingElevation elevation) => new Scope(elevation);

        public ValueTask DisposeAsync()
        {
            elevation.IsOpen = false;
            return ValueTask.CompletedTask;
        }
    }
}
