using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using Infrastructure.Tests.Jobs.Fixtures;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Results;
using YAF.Domain.Events;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §3 (trigger, catch-up), §4 (heartbeat), §5 item 3; 05 §4 (standing elevation); plan 0032, "Cron" and T28. Time is the test's clock: the
// trigger waits on it, never on the wall clock. Cron:TickInterval is 30 s and Cron:CatchUpWindow 1 h unless a test sets them.
public sealed class CronTriggerTests : IDisposable
{
    private const string EveryMinute = "tests.every-minute";
    private const string Marker = "tests.marker";

    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset s_nine = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly InMemoryCronOccurrenceStore _store;
    private readonly SignalRecorder _signal;
    private readonly ConcurrentQueue<SecurityEvent> _events = new();
    private readonly List<IHost> _hosts = [];
    private HeartbeatRecorder? _heartbeats;
    private IConfigurationRoot? _configuration;

    public CronTriggerTests()
    {
        _store = new InMemoryCronOccurrenceStore(_clock.TimeProvider);
        _signal = new SignalRecorder(_store);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _hosts.ForEach(host => host.Dispose());

    [Fact]
    public async Task DueOccurrence_BecomesOneJobOfQueueCron()
    {
        Recorded(EveryMinute, s_nine);
        _clock.SetNow(s_nine.AddSeconds(70));

        await StartAsync([], Job(EveryMinute, "* * * * *"));
        await _store.UntilAsync(store => store.Jobs.Count == 1, Ct);

        var job = _store.Jobs.Single();
        (job.Name, job.Queue, job.Tenant, job.Payload).Should().Be((EveryMinute, "cron", null, "{\"scheduledFor\":\"2026-12-14T09:01:00.000Z\"}"));
        _store.Occurrences.Should().ContainSingle(occurrence => occurrence.JobId != null)
            .Which.Should().Be(new CronOccurrence(EveryMinute, s_nine.AddMinutes(1), "triggered", job.Id, _clock.Now));
    }

    [Fact]
    public async Task SecondInstance_TriggersNothingForTheSameOccurrence()
    {
        Recorded(EveryMinute, s_nine);
        _clock.SetNow(s_nine.AddSeconds(70));

        await StartAsync([], Job(EveryMinute, "* * * * *"));
        await StartAsync([], Job(EveryMinute, "* * * * *"));
        await AdvanceOneTickAsync(reads: 4, hosts: 2);

        _store.Jobs.Should().ContainSingle();
        _store.Occurrences.Where(occurrence => occurrence.JobId is not null).Should().ContainSingle()
            .Which.ScheduledFor.Should().Be(s_nine.AddMinutes(1));
        _signal.JobsAtNotify.Should().Equal(1);
    }

    [Fact]
    public async Task MissedOccurrences_CollapseToTheLatestInTheWindow()
    {
        Recorded(EveryMinute, s_nine.AddMinutes(-45));
        _clock.SetNow(s_nine.AddSeconds(70));

        await StartAsync([], Job(EveryMinute, "*/15 * * * *"));
        await _store.UntilAsync(store => store.Jobs.Count == 1, Ct);

        _store.Occurrences.Select(occurrence => (occurrence.ScheduledFor.Minute, occurrence.Status))
            .Should().BeEquivalentTo([(15, "triggered"), (30, "skipped"), (45, "skipped"), (0, "triggered")]);
        _store.Occurrences.Should().ContainSingle(occurrence => occurrence.JobId == _store.Jobs.Single().Id)
            .Which.ScheduledFor.Should().Be(s_nine);
    }

    [Fact]
    public async Task OlderThanTheWindow_AreRecordedAsSkipped()
    {
        Recorded(EveryMinute, s_nine.AddHours(-2));
        _clock.SetNow(s_nine.AddMinutes(30));

        await StartAsync([KeyValuePair.Create("Cron:CatchUpWindow", (string?)"00:01:00")], Job(EveryMinute, "0 * * * *"));
        await AdvanceOneTickAsync(reads: 2);

        _store.Jobs.Should().BeEmpty();
        _store.Occurrences.Where(occurrence => occurrence.Status == "skipped").Select(occurrence => occurrence.ScheduledFor)
            .Should().Equal(s_nine.AddHours(-1), s_nine);
    }

    // Another instance records missed occurrences after this one read the last: of EveryMinute's two the first, of Marker's both. Log 5020
    // gives the number this instance wrote, and none for Marker (#1936).
    [Fact]
    public async Task SkippedLog_GivesTheNumberWritten()
    {
        Recorded(EveryMinute, s_nine.AddMinutes(-45));
        Recorded(Marker, s_nine.AddMinutes(-45));
        _clock.SetNow(s_nine.AddSeconds(70));

        await StartAsync([], jobs =>
        {
            JobsRegistration.Cron(jobs.Services).Add(Job(EveryMinute, "*/15 * * * *"));
            JobsRegistration.Cron(jobs.Services).Add(Job(Marker, "*/15 * * * *"));
        }, beforeSkip: (jobName, scheduledFor) =>
        {
            foreach (var instant in jobName == Marker ? scheduledFor : scheduledFor.Take(scheduledFor.Count / 2))
            {
                _store.Record(jobName, instant, "skipped", _clock.Now);
            }
        });
        await _store.UntilAsync(store => store.Jobs.Count == 2, Ct);

        _hosts.Single().Services.GetFakeLogCollector().GetSnapshot().Where(record => record.Id.Id == TelemetryCatalog.CronOccurrencesSkipped)
            .Select(record => (record.GetStructuredStateValue("JobName"), record.GetStructuredStateValue("Count")))
            .Should().Equal((EveryMinute, "1"));
    }

    [Fact]
    public async Task JobWithoutARecordedOccurrence_StartsAtItsNext()
    {
        _clock.SetNow(s_nine.AddSeconds(10));

        await StartAsync([], Job(EveryMinute, "* * * * *"));
        await AdvanceOneTickAsync(reads: 2);
        var beforeItsNext = _store.Occurrences.Count;
        await AdvanceOneTickAsync(reads: 3);
        await _store.UntilAsync(store => store.Jobs.Count == 1, Ct);

        beforeItsNext.Should().Be(0);
        _store.Occurrences.Should().ContainSingle().Which.Should().Be(
            new CronOccurrence(EveryMinute, s_nine.AddMinutes(1), "triggered", _store.Jobs.Single().Id, _clock.Now));
    }

    [Fact]
    public async Task DisabledJob_IsNotTriggered()
    {
        Recorded(EveryMinute, s_nine);
        Recorded(Marker, s_nine);
        _clock.SetNow(s_nine.AddSeconds(70));

        await StartAsync([KeyValuePair.Create($"Cron:Jobs:{EveryMinute}:Enabled", (string?)"false")],
            Job(EveryMinute, "* * * * *"), Job(Marker, "* * * * *"));
        await AdvanceOneTickAsync(reads: 2);

        _store.Jobs.Should().ContainSingle().Which.Name.Should().Be(Marker);
    }

    [Fact]
    public async Task ConfiguredSchedule_OverridesTheDefault()
    {
        Recorded(EveryMinute, s_nine);
        _clock.SetNow(s_nine.AddSeconds(70));

        await StartAsync([KeyValuePair.Create($"Cron:Jobs:{EveryMinute}", (string?)"* * * * *")], Job(EveryMinute, "0 0 1 1 *"));
        await _store.UntilAsync(store => store.Jobs.Count == 1, Ct);

        _store.Occurrences.Should().Contain(occurrence => occurrence.Status == "triggered" && occurrence.ScheduledFor == s_nine.AddMinutes(1));
    }

    [Fact]
    public async Task ScheduleChangedByAReload_IsUsedFromTheNextTick()
    {
        Recorded(EveryMinute, s_nine);
        _clock.SetNow(s_nine.AddSeconds(40));
        await StartAsync([], Job(EveryMinute, "0 * * * *"));
        await AdvanceOneTickAsync(reads: 2);
        var beforeTheReload = _store.Jobs.Count;

        _configuration![$"Cron:Jobs:{EveryMinute}"] = "* * * * *";
        _configuration.Reload();
        await AdvanceOneTickAsync(reads: 3);
        await _store.UntilAsync(store => store.Jobs.Count == 1, Ct);

        beforeTheReload.Should().Be(0);
        _store.Occurrences.Should().Contain(occurrence => occurrence.Status == "triggered" && occurrence.ScheduledFor == s_nine.AddMinutes(1));
    }

    // The trigger's transaction is the store's own, not a unit of work: it signals after the store has written the job.
    [Fact]
    public async Task TriggeredOccurrence_SignalsTheRunnersOfQueueCron()
    {
        Recorded(EveryMinute, s_nine);
        _clock.SetNow(s_nine.AddSeconds(10));

        await StartAsync([], Job(EveryMinute, "* * * * *"));
        await AdvanceOneTickAsync(reads: 2);
        var beforeTheOccurrence = _signal.JobsAtNotify.Count;
        await AdvanceOneTickAsync(reads: 3);
        await AdvanceOneTickAsync(reads: 4);

        beforeTheOccurrence.Should().Be(0);
        _signal.JobsAtNotify.Should().Equal(1);
    }

    // The latest occurrence of a weekly job stays through the purge although older than Jobs:Retention (3 days), so the Monday missed while
    // no instance ran is still caught up within the window.
    [Fact]
    public async Task MissedOccurrenceOfAScheduleLongerThanTheRetention_IsCaughtUpFromTheKeptOccurrence()
    {
        var monday = new DateTimeOffset(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);
        _store.Record(EveryMinute, monday.AddDays(-14), "triggered", monday.AddDays(-14));
        _store.Record(EveryMinute, monday.AddDays(-7), "triggered", monday.AddDays(-7));
        _clock.SetNow(monday.AddMinutes(20));
        var purged = await _store.PurgeAsync(_clock.Now.AddDays(-3), Ct);

        await StartAsync([], Job(EveryMinute, "0 3 * * 1"));
        await _store.UntilAsync(store => store.Jobs.Count == 1, Ct);

        purged.Should().Be(1);
        _store.Occurrences.Select(occurrence => (occurrence.ScheduledFor, occurrence.Status))
            .Should().Equal((monday.AddDays(-7), "triggered"), (monday, "triggered"));
    }

    // Idle, the trigger beats on each tick, so four intervals after registration its heartbeat is not stalled.
    [Fact]
    public async Task Trigger_BeatsItsHeartbeat()
    {
        _clock.SetNow(s_nine);
        await StartAsync([], Job(EveryMinute, "0 0 1 1 *"));
        await _store.UntilAsync(store => store.Reads == 1, Ct);
        var heartbeat = _heartbeats!.Registered["yaf.cron-trigger"];

        await AdvanceOneTickAsync(reads: 2);
        await AdvanceOneTickAsync(reads: 3);
        await AdvanceOneTickAsync(reads: 4);
        await AdvanceOneTickAsync(reads: 5);

        heartbeat.IsStalled().Should().BeFalse();
        _heartbeats.Interval["yaf.cron-trigger"].Should().Be(s_tick);
    }

    [Fact]
    public async Task Elevation_IsRecordedOnceAtStart()
    {
        Recorded(EveryMinute, s_nine);
        _clock.SetNow(s_nine.AddSeconds(10));
        await StartAsync([], Job(EveryMinute, "* * * * *"));

        await AdvanceOneTickAsync(reads: 2);
        await AdvanceOneTickAsync(reads: 3);
        await _store.UntilAsync(store => store.Jobs.Count == 1, Ct);

        _events.Where(e => e.Type == SecurityEventTypes.ElevationStarted && e.Reason == "cron-trigger").Should().ContainSingle();
    }

    // A job whose store call keeps failing is logged and passed over; the jobs after it are still triggered.
    [Fact]
    public async Task JobWhoseStoreFails_DoesNotStopTheJobsAfterIt()
    {
        Recorded(Marker, s_nine);
        _store.FailReadsOf(EveryMinute);
        _clock.SetNow(s_nine.AddSeconds(70));

        await StartAsync([], Job(EveryMinute, "* * * * *"), Job(Marker, "* * * * *"));
        await _store.UntilAsync(store => store.Jobs.Count == 1, Ct);

        _store.Jobs.Single().Name.Should().Be(Marker);
    }

    // The message of a store's exception may hold a value (12 §2 rule 3), so the record holds the exception's type and the job's name, each a
    // property of its own; the job is tried again on each tick, and the jobs after it are read.
    [Fact]
    public async Task FailingTick_IsLoggedByTypeAndTriedAgainOnTheNextTick()
    {
        _store.FailReadsOf(EveryMinute);
        _clock.SetNow(s_nine.AddSeconds(10));

        await StartAsync([], Job(EveryMinute, "* * * * *"), Job(Marker, "0 0 1 1 *"));
        await AdvanceOneTickAsync(reads: 2);

        var failures = _hosts.Single().Services.GetFakeLogCollector().GetSnapshot()
            .Where(record => record.Id.Id == TelemetryCatalog.CronTriggerFailed).ToList();
        failures.Should().HaveCount(2).And.OnlyContain(record => record.Level == LogLevel.Error && record.Exception == null
            && record.GetStructuredStateValue("ExceptionType") == typeof(InvalidOperationException).ToString()
            && record.GetStructuredStateValue("JobName") == EveryMinute
            && record.GetStructuredStateValue("Then") == "it is tried again on the next tick"
            && !record.Message.Contains("The store failed", StringComparison.Ordinal));
    }

    // A migrator host runs no trigger: no read, no job row, no heartbeat and no elevation.
    [Fact]
    public async Task MigratorHostWithCronJobs_RunsNoTrigger()
    {
        Recorded(EveryMinute, s_nine);
        _clock.SetNow(s_nine.AddSeconds(70));

        await StartAsync([], jobs => JobsRegistration.Cron(jobs.Services).Add(Job(EveryMinute, "* * * * *")), migrator: true);
        await TriggerOf(_hosts.Single()).ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        (_store.Reads, _store.Jobs.Count).Should().Be((0, 0));
        _heartbeats!.Registered.Should().NotContainKey("yaf.cron-trigger");
        _events.Should().NotContain(e => e.Reason == "cron-trigger");
    }

    // The registry refuses two cron jobs of one name when it is resolved; a migrator host does not resolve it, so its trigger ends without
    // a fault.
    [Fact]
    public async Task MigratorHostWithTwoCronJobsOfOneName_RunsNoTriggerAndDoesNotFault()
    {
        await StartAsync([], jobs =>
        {
            JobsRegistration.Cron(jobs.Services).Add(Job(EveryMinute, "* * * * *"));
            jobs.Services.AddSingleton(CronJobRegistration.Create<OtherCronJob>(EveryMinute, "* * * * *"));
        }, migrator: true);
        var trigger = TriggerOf(_hosts.Single());
        await trigger.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        trigger.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        _store.Reads.Should().Be(0);
    }

    // The cron jobs of an assembly reach the trigger through AddHandlersFrom and its generated registry, here a stand-in that lists one. The
    // cron job the host registered itself is kept (created here, it is seen as used: CA1812).
    [Fact]
    public async Task CronJobOfAnAssembly_IsRegisteredByAddHandlersFromAndTriggered()
    {
        Recorded(EveryMinute, s_nine);
        _clock.SetNow(s_nine.AddSeconds(70));

        await StartAsync([], jobs =>
        {
            jobs.Services.AddScoped(_ => new StandInCronJob<OneCronJobRegistry>());
            AddHandlersFrom(jobs, new OneCronJobRegistry());
        });
        await _store.UntilAsync(store => store.Jobs.Count == 1, Ct);

        _store.Jobs.Single().Name.Should().Be(EveryMinute);
        _hosts.Single().Services.GetRequiredService<CronRegistry>().Jobs.Select(job => job.CronJobType).Should()
            .BeEquivalentTo([typeof(StandInCronJob<OneCronJobRegistry>), typeof(JobsPurge)]);
    }

    [Fact]
    public void AddHandlersFrom_RegistersTheCronJobAsAScopedServiceOfItsType()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());

        builder.AddYafJobs(jobs => AddHandlersFrom(jobs, new OneCronJobRegistry()));

        builder.Services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(StandInCronJob<OneCronJobRegistry>))
            .Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
    }

    [Fact]
    public void AddHandlersFrom_TwoCronJobsWithOneName_Throws()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());

        var add = () => builder.AddYafJobs(jobs => AddHandlersFrom(jobs, new DuplicateCronJobRegistry()));

        add.Should().Throw<TargetInvocationException>().WithInnerExceptionExactly<InvalidOperationException>()
            .Which.Message.Should().Contain(EveryMinute).And.Contain(nameof(ListedCronJob)).And.Contain(nameof(OtherCronJob));
    }

    // The plan's "A host without a store": a host with cron jobs needs the occurrence store, which UseJobs registers.
    [Fact]
    public async Task HostWithCronJobsAndNoOccurrenceStore_FailsTheStartNamingUseJobs()
    {
        var start = () => StartAsync([], jobs => JobsRegistration.Cron(jobs.Services).Add(Job(EveryMinute, "* * * * *")), withOccurrenceStore: false);

        (await start.Should().ThrowAsync<Microsoft.Extensions.Options.OptionsValidationException>()).Which.Message.Should()
            .Contain(nameof(ICronOccurrenceStore)).And.Contain("UseJobs");
    }

    private static CronTrigger TriggerOf(IHost host) => host.Services.GetServices<IHostedService>().OfType<CronTrigger>().Single();

    private static CronJobRegistration Job(string name, string defaultSchedule) => CronJobRegistration.Create<ListedCronJob>(name, defaultSchedule);

    private void Recorded(string jobName, DateTimeOffset scheduledFor) => _store.Record(jobName, scheduledFor, "triggered", scheduledFor);

    // Moves the clock by one tick and waits until the store has been read that many times in all, so the tick before has ended; each host
    // reads once per tick for each enabled job.
    private async Task AdvanceOneTickAsync(int reads, int hosts = 1)
    {
        await _store.UntilAsync(store => store.Reads >= reads - hosts, Ct).ConfigureAwait(false);
        _clock.Advance(s_tick);
        await _store.UntilAsync(store => store.Reads >= reads, Ct).ConfigureAwait(false);
    }

    // A host with AddYafApplication and AddYafJobs with the cron jobs, the test's clock, security events, signal and occurrence store, and a
    // heartbeat registry of its own, logging to a collector, and a migrator when asked; beforeSkip runs before the store records occurrences as
    // skipped. The purge AddYafJobs registers is disabled, so that the
    // reads counted are those of the test's cron jobs.
    private Task StartAsync(KeyValuePair<string, string?>[] settings, params CronJobRegistration[] cronJobs) =>
        StartAsync(settings, jobs => Array.ForEach(cronJobs, JobsRegistration.Cron(jobs.Services).Add));

    private async Task StartAsync(KeyValuePair<string, string?>[] settings, Action<YafJobsBuilder> configure, bool withOccurrenceStore = true,
        bool migrator = false, Action<string, IReadOnlyCollection<DateTimeOffset>>? beforeSkip = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create($"Cron:Jobs:{JobsPurge.Name}:Enabled", (string?)"false"), .. settings]);
        _heartbeats = new HeartbeatRecorder(new HeartbeatRegistry(_clock.TimeProvider));
        builder.Logging.AddFakeLogging();
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(new EventRecorder(_events))
            .AddSingleton<IHeartbeatRegistry>(_heartbeats)
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton<IJobStore>(new InMemoryJobStore(_clock.TimeProvider))
            .AddSingleton<IJobSignal>(_signal)
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        if (withOccurrenceStore)
        {
            builder.Services.AddSingleton<ICronOccurrenceStore>(beforeSkip is null ? _store : new SkipInterceptingStore(_store, beforeSkip));
        }

        builder.AddYafJobs(configure);
        if (migrator)
        {
            builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));
        }

        var host = builder.Build();
        _hosts.Add(host);
        _configuration = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();
        await host.StartAsync(Ct).ConfigureAwait(false);
    }

    // Calls AddHandlersFrom with a marker of a dynamic assembly whose [YafHandlers] names the registry's type, as the generator's attribute
    // does; AddHandlersFrom creates its own instance (the one given here is seen as used: CA1812).
    private static void AddHandlersFrom(YafJobsBuilder jobs, StandInRegistry registry)
    {
        var type = registry.GetType();
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName($"CronStandIn.{type.Name}"), AssemblyBuilderAccess.Run,
            [new CustomAttributeBuilder(typeof(YafHandlersAttribute).GetConstructor([typeof(Type)])!, [type])]);
        var marker = assembly.DefineDynamicModule("CronStandIn").DefineType("Marker", TypeAttributes.Public).CreateType();
        typeof(YafJobsBuilder).GetMethod(nameof(YafJobsBuilder.AddHandlersFrom))!.MakeGenericMethod(marker).Invoke(jobs, null);
    }

    private sealed class EventRecorder(ConcurrentQueue<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Enqueue(securityEvent);
    }

    private sealed class SkipInterceptingStore(InMemoryCronOccurrenceStore inner, Action<string, IReadOnlyCollection<DateTimeOffset>> beforeSkip)
        : ICronOccurrenceStore
    {
        public ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct) => inner.LastAsync(jobName, ct);

        public ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct) =>
            inner.TryTriggerAsync(jobName, scheduledFor, job, ct);

        public ValueTask<int> RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct)
        {
            beforeSkip(jobName, scheduledFor);
            return inner.RecordSkippedAsync(jobName, scheduledFor, ct);
        }

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => inner.PurgeAsync(before, ct);
    }

    // Records, for each Notify, how many job rows the store held at that moment.
    private sealed class SignalRecorder(InMemoryCronOccurrenceStore store) : IJobSignal
    {
        private readonly ConcurrentQueue<int> _jobsAtNotify = new();

        public IReadOnlyList<int> JobsAtNotify => [.. _jobsAtNotify];

        public void Notify() => _jobsAtNotify.Enqueue(store.Jobs.Count);
    }

    // The registry of the host, which keeps each heartbeat and its interval by name.
    private sealed class HeartbeatRecorder(HeartbeatRegistry inner) : IHeartbeatRegistry
    {
        public ConcurrentDictionary<string, Heartbeat> Registered { get; } = new(StringComparer.Ordinal);

        public ConcurrentDictionary<string, TimeSpan> Interval { get; } = new(StringComparer.Ordinal);

        public Heartbeat Register(string name, TimeSpan interval)
        {
            var heartbeat = inner.Register(name, interval);
            Registered[name] = heartbeat;
            Interval[name] = interval;
            return heartbeat;
        }
    }

    // Abstract, so that the generated registry of this assembly does not list it; the trigger never runs a cron job (T29 does).
    private abstract class ListedCronJob : ICronJob
    {
        public abstract ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct);
    }

    private abstract class OtherCronJob : ListedCronJob;

    // Generic, so that the generated registry of this assembly does not list it, and concrete, so that a host can be built with it.
    private sealed class StandInCronJob<TRegistry> : ICronJob
        where TRegistry : StandInRegistry
    {
        public ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct) => ValueTask.FromResult(Result.Success());
    }

    // What a generated registry gives AddHandlersFrom: here only cron jobs.
    private abstract class StandInRegistry : IHandlerRegistry
    {
        public IReadOnlyCollection<Type> DeclaredRequests => [];

        public IReadOnlyCollection<Type> HandledRequests => [];

        public IReadOnlyCollection<IntegrationEventHandlerRegistration> IntegrationEventHandlers => [];

        public abstract IReadOnlyCollection<CronJobRegistration> CronJobs { get; }

        public void Register(IServiceCollection services)
        {
        }

        public bool TrySend<TResult>(IRequest<TResult> request, IRequestRunner runner, CancellationToken ct, out ValueTask<TResult> result)
        {
            result = default;
            return false;
        }

        public bool TryStream<TItem>(IStreamQuery<TItem> query, IRequestRunner runner, CancellationToken ct, out IAsyncEnumerable<TItem> items)
        {
            items = AsyncEnumerable.Empty<TItem>();
            return false;
        }

        public bool TryPublish(IDomainEvent domainEvent, IRequestRunner runner, CancellationToken ct, out ValueTask<Result> result)
        {
            result = default;
            return false;
        }
    }

    private sealed class OneCronJobRegistry : StandInRegistry
    {
        public override IReadOnlyCollection<CronJobRegistration> CronJobs =>
            [CronJobRegistration.Create<StandInCronJob<OneCronJobRegistry>>(EveryMinute, "* * * * *")];
    }

    private sealed class DuplicateCronJobRegistry : StandInRegistry
    {
        public override IReadOnlyCollection<CronJobRegistration> CronJobs =>
            [Job(EveryMinute, "* * * * *"), CronJobRegistration.Create<OtherCronJob>(EveryMinute, "* * * * *")];
    }
}
