using System.Text.Json;
using Infrastructure.Tests.Jobs.Fixtures;
using Infrastructure.Tests.Processes.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Processes;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Processes;
using YAF.Testing;

namespace Infrastructure.Tests.Processes;

// 04 §9; ADR-0048, follow-up 1. A timeout and a command sent by a process carry a UserId of YAF.Core and a BadgeId of this assembly: the stored
// payload holds each as its guid string, and the job hands back the same ids. Built as ProcessContextTests and ProcessSendTests build their hosts.
public sealed class ProcessTypedIdTests : IDisposable
{
    private readonly TestClock _clock = new();
    private readonly Dictionary<(TenantId? Tenant, string Type, string Key), StoredProcess> _rows = [];
    private readonly SeenBadges _seen = new();
    private readonly TenantId _tenant = TenantId.New();
    private readonly UserId _user;
    private readonly BadgeId _badge;
    private readonly InMemoryJobStore _jobs;
    private readonly IHost _caller;
    private readonly IHost _runner;

    public ProcessTypedIdTests()
    {
        var ids = new TestIds();
        (_user, _badge, _jobs) = (ids.Next<UserId>(), ids.Next<BadgeId>(), new InMemoryJobStore(_clock.TimeProvider));
        var caller = Builder();
        caller.Services.AddScoped<IExecutionContextAccessor>(_ => FakeExecutionContext.ForSystem("consumer:tests", _tenant));
        (_caller, _runner) = (caller.Build(), Builder().Build());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Ids => $$"""{"user":"{{_user.Value:D}}","badge":"{{_badge.Value:D}}"}""";

    public void Dispose()
    {
        _caller.Dispose();
        _runner.Dispose();
    }

    [Fact]
    public async Task Timeout_WithATypedId_IsWrittenAndReadBack()
    {
        (await RouteAsync(new BadgeRequested(_user, _badge))).ShouldSucceed();
        Payload().Should().Be(Ids);

        var outcome = await RunNextAsync(TypedIdProcess.Patience);

        outcome.Should().Be(JobOutcome.Completed);
        _seen.All.Should().Equal((_user, _badge));
    }

    [Fact]
    public async Task Send_CommandWithATypedId_IsWrittenAndReadBack()
    {
        (await RouteAsync(new BadgePrintRequested(_user, _badge))).ShouldSucceed();
        Payload().Should().Be(Ids);

        var outcome = await RunNextAsync(TimeSpan.Zero);

        outcome.Should().Be(JobOutcome.Completed);
        _seen.All.Should().Equal((_user, _badge));
    }

    // The message inside the payload of the one job the process left, a ProcessTimeoutJob or a ProcessSendJob.
    private string? Payload() =>
        JsonElement.Parse(_jobs.Rows.Should().ContainSingle().Which.Job.Payload).GetProperty("payload").GetString();

    private async Task<Result> RouteAsync<TMessage>(TMessage message)
        where TMessage : notnull
    {
        using var scope = _caller.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IProcessRouter>().RouteAsync<TypedIdProcess, TMessage>(message, Ct).ConfigureAwait(false);
    }

    private async Task<JobOutcome> RunNextAsync(TimeSpan due)
    {
        _clock.Advance(due);
        var job = (await _jobs.ClaimAsync(new JobClaim(JobHost.Holder, "default", 1, JobHost.ClaimDuration), Ct).ConfigureAwait(false)).Single();
        return await _runner.Services.GetRequiredService<JobExecution>().RunAsync(job, Ct).ConfigureAwait(false);
    }

    private HostApplicationBuilder Builder()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider).AddSingleton(_seen)
            .AddSingleton<IJobStore>(_jobs)
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddScoped<IProcessStateStore>(scope => new InMemoryProcessStateStore(_rows, scope.GetRequiredService<IExecutionContextAccessor>()))
            .AddYafApplication(application => application.AddHandlersFrom<ProcessTypedIdTests>().UsePipeline(pipeline => pipeline.UseDefaults()))

            // After the generated registration, which this replaces.
            .AddScoped<IRequestHandler<PrintBadge, Result>>(_ => new PrintBadgeHandler(_seen));
        builder.AddYafJobs(_ => { });
        return builder;
    }
}
