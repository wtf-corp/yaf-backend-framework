using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Messaging;

namespace Infrastructure.Tests.Telemetry;

// 12 §5; plan 0035, T5, research §1. One host builds a telemetry class more than once, in hosted services that start together. Two that
// create one instrument at the same moment must publish it once, or a listener may keep the instrument nobody records to (#2024).
public sealed class InstrumentCreationTests
{
    private const int Rounds = 500;

    [Theory]
    [InlineData(nameof(JobsTelemetry))]
    [InlineData(nameof(MessagingTelemetry))]
    public void TwoBuiltAtOnce_PublishEachInstrumentOnce(string telemetry)
    {
        var build = Builder(telemetry);

        var twice = Enumerable.Range(0, Rounds).SelectMany(_ => PublishedTwice(build)).ToList();

        twice.Should().BeEmpty();
    }

    private static Action<IMeterFactory> Builder(string telemetry) => telemetry switch
    {
        nameof(JobsTelemetry) => factory => _ = new JobsTelemetry(factory),
        _ => factory => _ = new MessagingTelemetry(factory),
    };

    // Two threads released together each build one on a new meter factory; returns the names of the instruments of that factory published
    // more than once.
    private static List<string> PublishedTwice(Action<IMeterFactory> build)
    {
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var factory = services.GetRequiredService<IMeterFactory>();
        var published = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, _) =>
        {
            if (ReferenceEquals(instrument.Meter.Scope, factory))
            {
                published.AddOrUpdate(instrument.Name, 1, (_, count) => count + 1);
            }
        };
        listener.Start();
        using var start = new Barrier(2);

        var threads = Enumerable.Range(0, 2).Select(_ => new Thread(() =>
        {
            start.SignalAndWait();
            build(factory);
        })).ToList();
        threads.ForEach(thread => thread.Start());
        threads.ForEach(thread => thread.Join());

        return [.. published.Where(entry => entry.Value > 1).Select(entry => entry.Key)];
    }
}
