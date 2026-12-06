using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Classification;
using YAF.Testing;

namespace Application.Tests.Security;

// 09 §8 (data); 11 §3; plan 0018 Q10 (the minimal log record); plan 0020, T21.
public sealed class SecurityEventDataTests : IDisposable
{
    private const string Email = "attendee-0001@example.test";
    private const string Redacted = "{\"Email\":\"7:redacted\"}";

    private static readonly SecurityEvent s_denied = new()
    {
        Type = SecurityEventTypes.AuthzDenied,
        Severity = SecurityEventSeverity.Warning,
        Outcome = SecurityEventOutcome.Denied,
        Reason = "core.authorization.forbidden",
        Data = new Attendee(Email),
    };

    private readonly SecurityEventCapture _capture = new();
    private readonly ServiceProvider _metrics = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly Meter _meter;
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero));

    public SecurityEventDataTests() => _meter = _metrics.GetRequiredService<IMeterFactory>().Create("YAF.Application");

    [Fact]
    public void Write_Data_IsNotInTheLogRecord()
    {
        var completed = Writer(new FixedFormatter()).Write(s_denied);

        completed.Data.Should().Be(Redacted);
        var record = _capture.Logs.Should().ContainSingle().Subject;
        record.State.Select(pair => pair.Key).Should().BeEquivalentTo("SecurityEventType", "Outcome", "SecurityEventId", "Reason", "{OriginalFormat}");
        record.State.Select(pair => pair.Value).Should().NotContain(value => ReferenceEquals(value, s_denied.Data) || Equals(value, Redacted));
        record.Message.Should().NotContain(Email).And.NotContain(Redacted);
    }

    [Fact]
    public void Write_NoFormatter_DropsTheData()
    {
        var completed = Writer(formatter: null).Write(s_denied);

        completed.Data.Should().BeNull();
        _capture.Logs.Should().ContainSingle().Which.Message.Should().NotContain(Email);
    }

    public void Dispose()
    {
        _capture.Dispose();
        _meter.Dispose();
        _metrics.Dispose();
    }

    private SecurityEventWriter Writer(IRedactingFormatter? formatter)
    {
        var events = _meter.CreateCounter<long>("yaf.security.events");
        _capture.Listen(_metrics.GetRequiredService<IMeterFactory>());
        return new SecurityEventWriter(_capture.CreateLogger("YAF.Security"), events, _clock.TimeProvider, null, formatter);
    }

    private sealed record Attendee([property: PersonalData(PersonalDataCategory.Contact)] string Email);

    private sealed class FixedFormatter : IRedactingFormatter
    {
        public string Format(object value) => Redacted;
    }
}
