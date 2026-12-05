using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace YAF.Testing.Integration.Telemetry;

/// <summary>
/// Collects the finished spans of the <c>YAF.*</c> activity sources that one test host started, with an <see cref="ActivityListener"/>
/// (research §7 of plan 0020). Activity sources are process-wide, so a span belongs to the host when it ends in a flow the host marked: a
/// request through the host's pipeline (the middleware this startup filter puts first) or <see cref="Track"/>.
/// </summary>
internal sealed class SpanCollector : IStartupFilter, IDisposable
{
    private readonly AsyncLocal<bool> _tracked = new();
    private readonly ConcurrentQueue<Activity> _spans = new();
    private readonly ActivityListener _listener;

    public SpanCollector()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("YAF.", StringComparison.Ordinal),
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (_tracked.Value)
                {
                    _spans.Enqueue(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>Gets the spans collected so far, in the order they ended; a copy, taken at each read.</summary>
    public IReadOnlyList<Activity> Spans => [.. _spans];

    /// <summary>Marks the rest of the caller's flow as the host's, so that the spans that end in it are collected.</summary>
    public void Track() => _tracked.Value = true;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            Track();
            await nextMiddleware(context).ConfigureAwait(false);
        });
        next(app);
    };

    public void Dispose() => _listener.Dispose();
}
