using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Infrastructure;
using YAF.Infrastructure.Security;
using YAF.Testing;

namespace Infrastructure.Tests.Security;

public sealed class SecurityEventRecorderTests : IDisposable
{
    private const string Resource = "Speaker 0001";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("8f0c2f51-7b0e-4d43-9a43-2d7f6b8f0a01"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("3a3e9c7d-1f6b-4c55-8d0e-6a2b9f4e1c02"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("b5d1e2f3-0a4c-4e6b-9c7d-1e2f3a4b5c03"));
    private static readonly FakeExecutionContext s_context =
        FakeExecutionContext.ForSystem("job:send-reminders", s_tenant, s_user).WithCorrelation(s_correlation);

    private static readonly SecurityEvent s_denied = new()
    {
        Type = SecurityEventTypes.AuthzDenied,
        Severity = SecurityEventSeverity.Warning,
        Outcome = SecurityEventOutcome.Denied,
        Resource = Resource,
        Reason = "core.authorization.forbidden",
    };

    private readonly SecurityEventCapture _capture = new();
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero));

    [Fact]
    public void AddYafInfrastructure_ReplacesTheDefaultRecorder()
    {
        var services = new ServiceCollection().AddYafApplication(_ => { });

        services.AddYafInfrastructure().AddYafInfrastructure();

        var recorder = services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(ISecurityEventRecorder)).Subject;
        recorder.ImplementationType.Should().Be<SecurityEventRecorder>();
        recorder.Lifetime.Should().Be(ServiceLifetime.Scoped);
    }

    [Fact]
    public void AddYafInfrastructure_OwnRecorder_IsKept()
    {
        var own = new OwnRecorder();
        var services = new ServiceCollection().AddSingleton<ISecurityEventRecorder>(own).AddYafApplication(_ => { });

        services.AddYafInfrastructure();

        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(ISecurityEventRecorder))
            .Which.ImplementationInstance.Should().BeSameAs(own);
    }

    [Fact]
    public void Record_WritesOneLogRecordInTheSecurityCategory()
    {
        Recorder().Record(s_denied);

        var record = _capture.Logs.Should().ContainSingle().Subject;
        record.Category.Should().Be("YAF.Security");
        record.Level.Should().Be(LogLevel.Warning);
        record.Id.Id.Should().Be(4002);
        record.Message.Should().Contain("authz.denied").And.Contain("Denied").And.Contain("core.authorization.forbidden");
    }

    [Fact]
    public void Record_CountsByTypeAndSeverity()
    {
        var recorder = Recorder();

        recorder.Record(s_denied);
        recorder.Record(s_denied with { Type = SecurityEventTypes.TenantViolation, Severity = SecurityEventSeverity.Critical });

        _capture.Counts.Select(count => (count.Value, Tags: count.Tags.ToDictionary())).Should().BeEquivalentTo(
        [
            (1L, new Dictionary<string, object?> { ["type"] = "authz.denied", ["severity"] = "warning" }),
            (1L, new Dictionary<string, object?> { ["type"] = "tenant.violation", ["severity"] = "critical" }),
        ]);
    }

    [Fact]
    public void Record_FillsIdTimeAndContext()
    {
        var sink = new CapturingSink();
        using var activity = new Activity("test");
        activity.SetIdFormat(ActivityIdFormat.W3C).Start();

        Recorder(sink).Record(s_denied);

        var recorded = sink.Recorded.Should().ContainSingle().Subject;
        recorded.Id.Version.Should().Be(7);
        recorded.Time.Should().Be(_clock.Now);
        recorded.Tenant.Should().Be(s_tenant);
        recorded.Actor.Should().Be(s_context.Actor);
        recorded.Initiator.Should().Be(new PrincipalRef(PrincipalKind.User, s_user));
        recorded.Origin.Should().Be("test");
        recorded.CorrelationId.Should().Be(s_correlation);
        recorded.TraceId.Should().Be(activity.TraceId.ToHexString());
        recorded.Resource.Should().Be(Resource);
    }

    [Fact]
    public void Record_CallsEverySink()
    {
        var first = new CapturingSink();
        var second = new CapturingSink();

        Recorder(first, second).Record(s_denied);

        first.Recorded.Should().ContainSingle().Which.Type.Should().Be(SecurityEventTypes.AuthzDenied);
        second.Recorded.Should().Equal(first.Recorded);
    }

    [Fact]
    public void ThrowingSink_DoesNotStopTheOthers()
    {
        var sink = new CapturingSink();
        var recorder = Recorder(new ThrowingSink(), sink);

        var record = () => recorder.Record(s_denied);

        record.Should().NotThrow();
        sink.Recorded.Should().ContainSingle();
        var failure = _capture.Logs.Should().ContainSingle(log => log.Level == LogLevel.Error).Subject;
        failure.Id.Id.Should().Be(4004);
        failure.Message.Should().Contain(nameof(ThrowingSink));
        failure.Exception.Should().BeOfType<InvalidOperationException>();
    }

    public void Dispose() => _capture.Dispose();

    private SecurityEventRecorder Recorder(params ISecurityEventSink[] sinks) =>
        new(_capture, _capture, _clock.TimeProvider, [s_context], sinks);

    private sealed class CapturingSink : ISecurityEventSink
    {
        public List<SecurityEvent> Recorded { get; } = [];

        public void Write(SecurityEvent securityEvent) => Recorded.Add(securityEvent);
    }

    private sealed class ThrowingSink : ISecurityEventSink
    {
        public void Write(SecurityEvent securityEvent) => throw new InvalidOperationException("The incident tool is unreachable.");
    }

    private sealed class OwnRecorder : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent)
        {
        }
    }
}
