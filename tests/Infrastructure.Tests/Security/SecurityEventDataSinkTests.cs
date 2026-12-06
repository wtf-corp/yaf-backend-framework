using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Classification;
using YAF.Infrastructure.Security;
using YAF.Testing;

namespace Infrastructure.Tests.Security;

// 09 §8 (data); 11 §3; plan 0020, T21.
public sealed class SecurityEventDataSinkTests : IDisposable
{
    private const string Email = "attendee-0001@example.test";
    private const string Redacted = "{\"Email\":\"7:redacted\",\"Track\":\"track-0001\"}";

    private readonly SecurityEventCapture _capture = new();
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero));

    [Fact]
    public void Record_DataWithAPersonalMember_ReachesTheSinkRedacted()
    {
        var data = new Attendee(Email, "track-0001");
        var sink = new CapturingSink();
        var formatter = new RecordingFormatter();
        var recorder = new SecurityEventRecorder(_capture, _capture, _clock.TimeProvider, [], [sink], formatter);

        recorder.Record(new SecurityEvent
        {
            Type = SecurityEventTypes.AuthzDenied,
            Severity = SecurityEventSeverity.Warning,
            Outcome = SecurityEventOutcome.Denied,
            Reason = "core.authorization.forbidden",
            Data = data,
        });

        formatter.Formatted.Should().ContainSingle().Which.Should().BeSameAs(data);
        var recorded = sink.Recorded.Should().ContainSingle().Subject;
        recorded.Data.Should().Be(Redacted);
        recorded.Data!.ToString().Should().NotContain(Email);
        _capture.Logs.Should().ContainSingle().Which.Message.Should().NotContain(Email).And.NotContain(Redacted);
    }

    public void Dispose() => _capture.Dispose();

    private sealed record Attendee([property: PersonalData(PersonalDataCategory.Contact)] string Email, [property: PublicData] string Track);

    private sealed class RecordingFormatter : IRedactingFormatter
    {
        public List<object> Formatted { get; } = [];

        public string Format(object value)
        {
            Formatted.Add(value);
            return Redacted;
        }
    }

    private sealed class CapturingSink : ISecurityEventSink
    {
        public List<SecurityEvent> Recorded { get; } = [];

        public void Write(SecurityEvent securityEvent) => Recorded.Add(securityEvent);
    }
}
