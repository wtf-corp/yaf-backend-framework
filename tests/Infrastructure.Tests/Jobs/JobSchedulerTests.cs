using System.Diagnostics;
using System.Text.Json.Serialization;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §1 (Schedule in the unit of work, the context columns, the payload check, deduplication), §5 item 1; plan 0032, Q2, "Queues" and T20.
public sealed class JobSchedulerTests : IDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("0192aa00-0000-7000-8000-000000000002"));
    private static readonly SendReminder s_job = new(SessionId.From(Guid.Parse("0193c000-0000-7000-8000-000000000003")), "Hall A");

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 15, 9, 30, 0, 125, TimeSpan.Zero));
    private readonly List<(IUnitOfWork Unit, int RowsAdded)> _committed = [];
    private readonly InMemoryJobStore _store;
    private IHost? _host;
    private IServiceScope? _scope;

    public JobSchedulerTests() => _store = new InMemoryJobStore(_clock.TimeProvider);

    public void Dispose()
    {
        _scope?.Dispose();
        _host?.Dispose();
    }

    [Fact]
    public void Schedule_WritesTenantInitiatorCorrelationAndTraceOfTheContext()
    {
        using var activity = new Activity("tests.command");
        activity.SetIdFormat(ActivityIdFormat.W3C).Start();
        var context = FakeExecutionContext.ForUser(s_user, s_tenant);

        Scheduler(context).Schedule(s_job, new JobOptions(NotBefore: _clock.Now.AddHours(1), MaxAttempts: 3, DeduplicationKey: "hall-a"));

        var job = _store.Rows.Should().ContainSingle().Subject.Job;
        (job.Tenant, job.Initiator, job.CorrelationId, job.TraceParent).Should()
            .Be((s_tenant, new PrincipalRef(PrincipalKind.User, s_user), context.CorrelationId, activity.Id));
        (job.Name, job.Queue, job.MaxAttempts, job.DeduplicationKey, job.NotBefore, job.CreatedAt).Should()
            .Be(("tests.send-reminder", "default", 3, "hall-a", _clock.Now.AddHours(1), _clock.Now));
        _scope!.ServiceProvider.GetRequiredService<JobPayloadSerializer>().Read(job.Payload, typeof(SendReminder)).Should().Be(s_job);
    }

    [Fact]
    public void Initiator_OfAsynchronousWork_IsCarriedOn()
    {
        Scheduler(FakeExecutionContext.ForSystem("consumer:tests", s_tenant, s_user)).Schedule(s_job);

        _store.Rows.Should().ContainSingle().Which.Job.Initiator.Should().Be(new PrincipalRef(PrincipalKind.User, s_user));
    }

    [Fact]
    public void Schedule_OfAnUnregisteredType_Throws()
    {
        var schedule = () => Scheduler().Schedule(new CloseSession(s_job.SessionId));

        schedule.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain(nameof(CloseSession)).And.Contain("AddYafJobs");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public void PayloadWithAControlCharacter_Throws()
    {
        var schedule = () => Scheduler().Schedule(s_job with { Hall = "Hall\u0007A" });

        schedule.Should().Throw<ArgumentException>().Which.Message.Should().Contain("hall").And.NotContain("Hall\u0007A");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public void PayloadOverOneMebibyte_IsRefused()
    {
        var schedule = () => Scheduler().Schedule(s_job with { Hall = new string('a', 1024 * 1024) });

        schedule.Should().Throw<ArgumentException>().Which.Message.Should().Contain("larger than 1 MiB");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public void UnknownQueue_ThrowsNamingTheKey()
    {
        var schedule = () => Scheduler().Schedule(s_job, new JobOptions(Queue: "imports"));

        schedule.Should().Throw<ArgumentException>().Which.Message.Should().Contain("Jobs:Queues:imports");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public void ReservedQueueCron_IsRefused()
    {
        var schedule = () => Scheduler().Schedule(s_job, new JobOptions(Queue: "cron"));

        schedule.Should().Throw<ArgumentException>().Which.Message.Should().Contain("reserved for the cron trigger");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public void WithoutATenantAndWithoutElevation_Throws()
    {
        var schedule = () => Scheduler(FakeExecutionContext.ForSystem("cron:tests", s_tenant).WithoutTenant()).Schedule(s_job);

        schedule.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("elevation");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutATenantInsideAnElevation_WritesARowWithoutTenant()
    {
        var scheduler = Scheduler(FakeExecutionContext.ForSystem("cron:tests", s_tenant).WithoutTenant());
        var elevation = _scope!.ServiceProvider.GetRequiredService<ITenantElevation>();

        await using (await elevation.CrossTenantAsync("schedule maintenance", TestContext.Current.CancellationToken).ConfigureAwait(true))
        {
            scheduler.Schedule(s_job, new JobOptions(Queue: "maintenance"));
        }

        _store.Rows.Should().ContainSingle().Which.Job.Tenant.Should().BeNull();
    }

    [Fact]
    public void DuplicateKey_IsANoOp()
    {
        var scheduler = Scheduler();
        scheduler.Schedule(s_job, new JobOptions(DeduplicationKey: "hall-a"));

        scheduler.Schedule(s_job with { Hall = "Hall B" }, new JobOptions(DeduplicationKey: "hall-a"));

        _store.Rows.Should().ContainSingle().Which.Job.Payload.Should().Contain("Hall A");
    }

    [Fact]
    public async Task ScheduleDetachedAsync_CommitsInATransactionOfItsOwn()
    {
        var context = FakeExecutionContext.ForUser(s_user, s_tenant);

        await Scheduler(context).ScheduleDetachedAsync(s_job, null, TestContext.Current.CancellationToken).ConfigureAwait(true);

        var (unit, rowsAdded) = _committed.Should().ContainSingle().Subject;
        (unit == _scope!.ServiceProvider.GetRequiredService<IUnitOfWork>(), rowsAdded).Should().Be((false, 1));
        _store.Rows.Should().ContainSingle().Which.Job.CorrelationId.Should().Be(context.CorrelationId);
    }

    // Without a context of its own, each scope's accessor gives a new one, so the detached scope differs from the caller's unless it begins with it.
    [Fact]
    public async Task ScheduleDetachedAsync_BeginsTheNewScopeWithTheCallersContext()
    {
        var begun = new List<(IServiceProvider Scope, ExecutionContextSeed Seed)>();
        var scheduler = Scheduler(begun: begun);
        var caller = _scope!.ServiceProvider.GetRequiredService<IExecutionContextAccessor>().Current;

        await scheduler.ScheduleDetachedAsync(s_job, null, TestContext.Current.CancellationToken).ConfigureAwait(true);

        var (scope, seed) = begun.Should().ContainSingle().Subject;
        (scope == _scope.ServiceProvider, seed.TenantId, seed.Actor, seed.Initiator, seed.CorrelationId, seed.Origin).Should()
            .Be((false, caller.TenantId, caller.Actor, caller.Initiator, caller.CorrelationId, caller.Origin));
    }

    [Fact]
    public async Task ScheduleDetachedAsync_WithoutATenant_Throws()
    {
        var scheduler = Scheduler(FakeExecutionContext.ForSystem("cron:tests", s_tenant).WithoutTenant());
        var ct = TestContext.Current.CancellationToken;

        await using (await _scope!.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync("schedule maintenance", ct).ConfigureAwait(true))
        {
            var schedule = () => scheduler.ScheduleDetachedAsync(s_job, new JobOptions(Queue: "maintenance"), ct).AsTask();

            (await schedule.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true)).Which.Message.Should().Contain("use Schedule");
        }

        (_store.Rows.Count, _committed.Count).Should().Be((0, 0));
    }

    // The clock does not move: Guid.CreateVersion7 alone would order the two ids at random.
    [Fact]
    public void Ids_OfOneScope_SortInScheduleOrder()
    {
        var scheduler = Scheduler();

        scheduler.Schedule(s_job);
        scheduler.Schedule(s_job);

        _store.Rows.Select(row => row.Job.Id.ToString()).Should().BeInAscendingOrder(StringComparer.Ordinal).And.OnlyHaveUniqueItems();
    }

    // The scheduler of a scope of a host with AddYafJobs, the store and a unit of work that records what it committed; with begun, each scope's
    // execution context factory records the seed it begins with.
    private IJobScheduler Scheduler(FakeExecutionContext? context = null, List<(IServiceProvider, ExecutionContextSeed)>? begun = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider).AddSingleton<IJobStore>(_store)
            .AddScoped<IExecutionContextAccessor>(_ => context ?? FakeExecutionContext.ForUser(s_user, s_tenant))
            .AddScoped<IUnitOfWork>(_ => new RecordingUnitOfWork(_store, _committed))
            .AddSingleton(JobHandlerRegistration.Create<SendReminder, SendReminderHandler>())
            .AddYafApplication(_ => { });
        if (begun is not null)
        {
            builder.Services.AddScoped<IExecutionContextScopeFactory>(provider => new RecordingScopeFactory(provider, begun));
        }

        builder.AddYafJobs(_ => { });
        _host = builder.Build();
        _scope = _host.Services.CreateScope();
        return _scope.ServiceProvider.GetRequiredService<IJobScheduler>();
    }

    private sealed class RecordingScopeFactory(IServiceProvider scope, List<(IServiceProvider, ExecutionContextSeed)> begun)
        : IExecutionContextScopeFactory
    {
        public IDisposable Begin(ExecutionContextSeed seed)
        {
            begun.Add((scope, seed));
            return new Ended();
        }

        private sealed class Ended : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class RecordingUnitOfWork(InMemoryJobStore store, List<(IUnitOfWork, int)> committed) : IUnitOfWork
    {
        public async ValueTask<TResult> ExecuteAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
            where TResult : IResult
        {
            var before = store.Rows.Count;
            var result = await work(ct).ConfigureAwait(false);
            committed.Add((this, store.Rows.Count - before));
            return result;
        }
    }
}

[Job("tests.send-reminder")]
internal sealed record SendReminder(SessionId SessionId, string Hall) : IJob;

// Abstract, so that the generated registry of this assembly does not list it (see SampleJobs).
internal abstract class SendReminderHandler : IJobHandler<SendReminder>
{
    public abstract ValueTask<Result> HandleAsync(SendReminder job, JobContext context, CancellationToken ct);
}

[JsonSerializable(typeof(SendReminder))]
internal sealed partial class SchedulerJobsContext : JsonSerializerContext;
