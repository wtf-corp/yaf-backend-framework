using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Testing;

namespace Application.Tests.Security;

public sealed class SecurityEventWriterTests : IDisposable
{
    private const string Resource = "Speaker 0001";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("8f0c2f51-7b0e-4d43-9a43-2d7f6b8f0a01"));
    private static readonly TenantId s_otherTenant = TenantId.From(Guid.Parse("8f0c2f51-7b0e-4d43-9a43-2d7f6b8f0a09"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("3a3e9c7d-1f6b-4c55-8d0e-6a2b9f4e1c02"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("b5d1e2f3-0a4c-4e6b-9c7d-1e2f3a4b5c03"));

    private static readonly SecurityEvent s_denied = new()
    {
        Type = SecurityEventTypes.AuthzDenied,
        Severity = SecurityEventSeverity.Warning,
        Outcome = SecurityEventOutcome.Denied,
        Resource = Resource,
        Reason = "core.authorization.forbidden",
    };

    private readonly SecurityEventCapture _capture = new();
    private readonly ServiceProvider _metrics = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly Meter _meter;
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero));
    private readonly FakeExecutionContext _context = FakeExecutionContext.ForSystem("job:send-reminders", s_tenant, s_user).WithCorrelation(s_correlation);

    public SecurityEventWriterTests() => _meter = _metrics.GetRequiredService<IMeterFactory>().Create("YAF.Application");

    [Fact]
    public void Write_ReturnsTheCompletedEvent()
    {
        using var activity = new Activity("test");
        activity.SetIdFormat(ActivityIdFormat.W3C).Start();

        var completed = Writer(_context).Write(s_denied);

        completed.Id.Version.Should().Be(7);
        completed.Time.Should().Be(_clock.Now);
        completed.Tenant.Should().Be(s_tenant);
        completed.Actor.Should().Be(_context.Actor);
        completed.Initiator.Should().Be(new PrincipalRef(PrincipalKind.User, s_user));
        completed.Origin.Should().Be("test");
        completed.CorrelationId.Should().Be(s_correlation);
        completed.TraceId.Should().Be(activity.TraceId.ToHexString());
        completed.Resource.Should().Be(Resource);
    }

    [Fact]
    public void Write_KeepsWhatTheCallerSet()
    {
        var id = Guid.Parse("0193a1b2-c3d4-7e5f-8a6b-7c8d9e0f1a2b");
        var time = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        var set = s_denied with
        {
            Id = id,
            Time = time,
            Tenant = s_otherTenant,
            Origin = "caller",
            TraceId = "0af7651916cd43dd8448eb211c80319c",
        };

        var completed = Writer(_context).Write(set);

        completed.Should().Be(set with
        {
            Actor = _context.Actor,
            Initiator = new PrincipalRef(PrincipalKind.User, s_user),
            CorrelationId = s_correlation,
        });
    }

    [Fact]
    public void Write_LogsOnceWithoutValuesAndCountsOnce()
    {
        var completed = Writer(_context).Write(s_denied);

        var record = _capture.Logs.Should().ContainSingle().Subject;
        record.Id.Id.Should().Be(4002);
        record.Level.Should().Be(LogLevel.Warning);
        record.State.Select(pair => pair.Key).Should().BeEquivalentTo("SecurityEventType", "Outcome", "SecurityEventId", "Reason", "{OriginalFormat}");
        record.Message.Should().Contain(completed.Id.ToString());
        record.Message.Should().NotContainAny(
            Resource, s_tenant.Value.ToString(), s_user.Value.ToString(), s_correlation.Value.ToString(), "job:send-reminders");
        var (value, tags) = _capture.Counts.Should().ContainSingle().Subject;
        value.Should().Be(1);
        tags.Should().BeEquivalentTo(new Dictionary<string, object?> { ["type"] = "authz.denied", ["severity"] = "warning" });
    }

    [Fact]
    public void Constructor_WithoutALoggerCounterOrClock_Throws()
    {
        var logger = _capture.CreateLogger("YAF.Security");
        var events = Counter();

        var withoutLogger = () => new SecurityEventWriter(null!, events, _clock.TimeProvider, null);
        var withoutCounter = () => new SecurityEventWriter(logger, null!, _clock.TimeProvider, null);
        var withoutClock = () => new SecurityEventWriter(logger, events, null!, null);

        withoutLogger.Should().Throw<ArgumentNullException>().WithParameterName("logger");
        withoutCounter.Should().Throw<ArgumentNullException>().WithParameterName("events");
        withoutClock.Should().Throw<ArgumentNullException>().WithParameterName("timeProvider");
    }

    public void Dispose()
    {
        _capture.Dispose();
        _meter.Dispose();
        _metrics.Dispose();
    }

    private SecurityEventWriter Writer(IExecutionContextAccessor? accessor)
    {
        var events = Counter();
        _capture.Listen(_metrics.GetRequiredService<IMeterFactory>());
        return new SecurityEventWriter(_capture.CreateLogger("YAF.Security"), events, _clock.TimeProvider, accessor);
    }

    private Counter<long> Counter() => _meter.CreateCounter<long>("yaf.security.events");
}
