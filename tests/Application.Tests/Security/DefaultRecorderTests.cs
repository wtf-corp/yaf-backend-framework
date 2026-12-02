using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Testing;

namespace Application.Tests.Security;

public sealed class DefaultRecorderTests : IDisposable
{
    private const string Resource = "Speaker 0001";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("8f0c2f51-7b0e-4d43-9a43-2d7f6b8f0a01"));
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

    [Fact]
    public void AddYafApplication_RegistersARecorder()
    {
        using var provider = Host(services => services.AddLogging().AddMetrics()).BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using var scope = provider.CreateScope();

        var recorder = scope.ServiceProvider.GetService<ISecurityEventRecorder>();

        recorder.Should().NotBeNull();
    }

    [Fact]
    public void Record_WritesOneLogRecordInTheSecurityCategory()
    {
        Record(Host(services => Observed(services)), s_denied);

        var record = _capture.Logs.Should().ContainSingle().Subject;
        record.Level.Should().Be(LogLevel.Warning);
        record.Id.Id.Should().Be(4002);
        record.Message.Should().Contain("authz.denied").And.Contain("Denied").And.Contain("core.authorization.forbidden");
        record.Message.Should().NotContain(Resource);
        record.State.Should().NotContain(value => (value.Value as string ?? string.Empty).Contains(Resource, StringComparison.Ordinal));
    }

    [Fact]
    public void Record_CountsByTypeAndSeverity()
    {
        Record(Host(services => Observed(services)), s_denied);

        var (value, tags) = _capture.Counts.Should().ContainSingle().Subject;
        value.Should().Be(1);
        tags.Should().BeEquivalentTo(new Dictionary<string, object?> { ["type"] = "authz.denied", ["severity"] = "warning" });
    }

    [Fact]
    public void Record_FillsIdTimeAndContext()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero));
        var context = FakeExecutionContext.ForSystem("job:send-reminders", s_tenant, s_user).WithCorrelation(s_correlation);
        using var activity = new Activity("test");
        activity.SetIdFormat(ActivityIdFormat.W3C).Start();
        using var provider = Host(services => Observed(services).AddSingleton(clock.TimeProvider).AddScoped<IExecutionContextAccessor>(_ => context))
            .BuildServiceProvider();
        using var scope = provider.CreateScope();
        var recorder = (DefaultSecurityEventRecorder)scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>();

        var completed = recorder.Writer.Write(s_denied);

        completed.Id.Version.Should().Be(7);
        completed.Time.Should().Be(clock.Now);
        completed.Tenant.Should().Be(s_tenant);
        completed.Actor.Should().Be(context.Actor);
        completed.Initiator.Should().Be(new PrincipalRef(PrincipalKind.User, s_user));
        completed.Origin.Should().Be("test");
        completed.CorrelationId.Should().Be(s_correlation);
        completed.TraceId.Should().Be(activity.TraceId.ToHexString());
        completed.Resource.Should().Be(Resource);
    }

    [Fact]
    public void Record_LogsNoTenantPrincipalOrCorrelation()
    {
        var context = FakeExecutionContext.ForSystem("job:send-reminders", s_tenant, s_user).WithCorrelation(s_correlation);
        using var activity = new Activity("test");
        activity.SetIdFormat(ActivityIdFormat.W3C).Start();

        Record(Host(services => Observed(services).AddScoped<IExecutionContextAccessor>(_ => context)), s_denied);

        var record = _capture.Logs.Should().ContainSingle().Subject;
        record.State.Select(pair => pair.Key).Should().BeEquivalentTo("SecurityEventType", "Outcome", "SecurityEventId", "Reason", "{OriginalFormat}");
        record.Message.Should().NotContainAny(
            s_tenant.Value.ToString(), s_user.Value.ToString(), s_correlation.Value.ToString(), activity.TraceId.ToHexString(), "job:send-reminders");
    }

    [Fact]
    public void Record_WithoutAContext_StillRecords()
    {
        var empty = Host(services => Observed(services).AddScoped<IExecutionContextAccessor>(_ => new ExecutionContextScope()));

        Record(empty, s_denied);

        _capture.Logs.Should().ContainSingle().Which.Message.Should().Contain("authz.denied");
        _capture.Counts.Should().ContainSingle();
    }

    [Fact]
    public void UnstartedProviderWithoutThem_ThrowsWhenTheRecorderIsResolved()
    {
        using var provider = Host(_ => { }).BuildServiceProvider();
        using var scope = provider.CreateScope();

        var resolve = () => scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>();

        resolve.Should().Throw<InvalidOperationException>().WithMessage("*ILoggerFactory*");
    }

    [Fact]
    public void Recorder_HasNoNullFallback()
    {
        Record(
            Host(services => Observed(services)),
            s_denied with { Severity = SecurityEventSeverity.Information },
            s_denied,
            s_denied with { Type = SecurityEventTypes.TenantViolation, Severity = SecurityEventSeverity.Critical });

        _capture.Logs.Select(record => (record.Id.Id, record.Level)).Should().Equal(
            (4001, LogLevel.Information), (4002, LogLevel.Warning), (4003, LogLevel.Critical));
        _capture.Counts.Select(count => count.Tags.Single(tag => tag.Key == "severity").Value).Should().Equal("information", "warning", "critical");
    }

    [Fact]
    public void OwnRecorderRegisteredFirst_IsKept()
    {
        var own = new OwnRecorder();
        using var provider = Host(services => services.AddSingleton<ISecurityEventRecorder>(own).AddLogging().AddMetrics()).BuildServiceProvider();

        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>().Record(s_denied);

        own.Recorded.Should().Equal(s_denied);
        _capture.Logs.Should().BeEmpty();
    }

    public void Dispose() => _capture.Dispose();

    private static IServiceCollection Host(Action<IServiceCollection> arrange)
    {
        var services = new ServiceCollection();
        arrange(services);
        return services.AddYafApplication(_ => { });
    }

    private IServiceCollection Observed(IServiceCollection services) => services.AddLogging(logging => logging.AddProvider(_capture)).AddMetrics();

    private void Record(IServiceCollection services, params SecurityEvent[] events)
    {
        using var provider = services.BuildServiceProvider();
        _capture.Listen(provider.GetRequiredService<IMeterFactory>());
        using var scope = provider.CreateScope();
        var recorder = scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>();
        Array.ForEach(events, recorder.Record);
    }

    private sealed class OwnRecorder : ISecurityEventRecorder
    {
        public List<SecurityEvent> Recorded { get; } = [];

        public void Record(SecurityEvent securityEvent) => Recorded.Add(securityEvent);
    }
}
