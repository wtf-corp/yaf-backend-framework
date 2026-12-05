using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace YAF.Testing.Integration.Telemetry;

/// <summary>
/// Collects the measurements of every instrument of the <c>YAF.*</c> meters that one test host created through its
/// <see cref="IMeterFactory"/>, from the host's start until it stops (15 §3.2). Read it through
/// <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.Metrics"/>.
/// </summary>
/// <remarks>
/// It watches the instruments being created with a <see cref="MeterListener"/> and collects each one with a
/// <see cref="MetricCollector{T}"/>, which stamps its measurements with the host's clock. A meter the app creates with <c>new Meter(…)</c> instead of through the host's
/// <see cref="IMeterFactory"/> belongs to no host and is not collected. Observable instruments are not polled.
/// </remarks>
/// <example>
/// <code>
/// await client.GetAsync(new Uri("/status", UriKind.Relative), ct);
///
/// var durations = app.Metrics.GetMeasurements&lt;double&gt;("yaf.request.duration");
/// durations.Should().ContainSingle().Which.Tags["yaf.request.outcome"].Should().Be("success");
/// </code>
/// </example>
public sealed class MetricsCollector : IDisposable
{
    private readonly ConcurrentQueue<IDisposable> _collectors = new();
    private readonly MeterListener _listener;

    internal MetricsCollector(IMeterFactory meterFactory, TimeProvider timeProvider)
    {
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, meterFactory)
                    && instrument.Meter.Name.StartsWith("YAF.", StringComparison.Ordinal))
                {
                    Collect(instrument, timeProvider);
                }
            },
        };
        _listener.Start();
    }

    /// <summary>Returns the measurements recorded so far on the instruments named <paramref name="instrumentName"/> whose values are
    /// of type <typeparamref name="T"/>; a copy, taken at each call.</summary>
    /// <typeparam name="T">The instrument's value type, such as <see cref="long"/> for a counter or <see cref="double"/> for a
    /// duration.</typeparam>
    /// <param name="instrumentName">The instrument's name, such as <c>yaf.request.duration</c>.</param>
    /// <returns>The measurements with their tags, in the order each instrument recorded them; empty when none was recorded.</returns>
    /// <exception cref="ArgumentException"><paramref name="instrumentName"/> is empty.</exception>
    public IReadOnlyList<CollectedMeasurement<T>> GetMeasurements<T>(string instrumentName)
        where T : struct
    {
        ArgumentException.ThrowIfNullOrEmpty(instrumentName);
        return [.. _collectors.OfType<MetricCollector<T>>()
            .Where(collector => collector.Instrument?.Name == instrumentName)
            .SelectMany(collector => collector.GetMeasurementSnapshot())];
    }

    /// <summary>Stops listening; the host disposes the collector when it stops.</summary>
    public void Dispose()
    {
        _listener.Dispose();
        foreach (var collector in _collectors)
        {
            collector.Dispose();
        }
    }

    // One MetricCollector<T> per instrument, created as the instrument is published and so before its first measurement.
    private void Collect(Instrument instrument, TimeProvider timeProvider)
    {
        switch (instrument)
        {
            case Instrument<byte> typed: Collect(typed, timeProvider); break;
            case Instrument<short> typed: Collect(typed, timeProvider); break;
            case Instrument<int> typed: Collect(typed, timeProvider); break;
            case Instrument<long> typed: Collect(typed, timeProvider); break;
            case Instrument<float> typed: Collect(typed, timeProvider); break;
            case Instrument<double> typed: Collect(typed, timeProvider); break;
            case Instrument<decimal> typed: Collect(typed, timeProvider); break;
        }
    }

    private void Collect<T>(Instrument<T> instrument, TimeProvider timeProvider)
        where T : struct
    {
        var collector = new MetricCollector<T>(instrument, timeProvider);
        try
        {
            _collectors.Enqueue(collector);
            collector = null;
        }
        finally
        {
            collector?.Dispose();
        }
    }
}
