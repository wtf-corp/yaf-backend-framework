using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Input;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;

namespace Infrastructure.Tests.Jobs;

// 07 §1 (who a job runs as), §1.1 (own scope and unit of work, outcomes); 04 §6 (the reduced pipeline, dispatching only [SystemOnly]), §7
// (the table); plan 0032, Q2, "Who a job runs as", "Outcomes", "Claims" and T22.
public sealed class JobExecutionTests : IDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004"));
    private static readonly PrincipalRef s_initiator = new(PrincipalKind.User, UserId.From(Guid.Parse("0192aa00-0000-7000-8000-000000000002")));

    private readonly JobHost _host = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Handler_SeesTheRowsTenantTheSystemActorAndTheInitiator()
    {
        var job = await _host.ClaimAsync(Row(new Probe("ok")), Ct);

        await _host.RunAsync(job, Ct);

        var run = _host.Runs.All.Should().ContainSingle().Subject;
        (run.Context.Actor.Kind, run.Context.Actor.Name, run.Context.Actor.UserId).Should()
            .Be((PrincipalKind.System, "job:tests.probe", (UserId?)null));
        (run.Context.TenantId, run.Context.CorrelationId, run.Context.Initiator, run.Context.Origin).Should()
            .Be(((TenantId?)s_tenant, s_correlation, s_initiator, "job"));
        run.Job.Should().Be(new JobContext(job.Id, "tests.probe", "default", 1));
    }

    [Fact]
    public async Task Success_CompletesTheRowInTheHandlersUnitOfWork()
    {
        var outcome = await _host.RunAsync(await _host.ClaimAsync(Row(new Probe("ok")), Ct), Ct);

        outcome.Kind.Should().Be(JobOutcomeKind.Completed);
        _host.CommittedStates.Should().ContainSingle().Which.Should().Equal(JobStatus.Succeeded);
    }

    [Fact]
    public async Task FailedResult_RollsBackAndCompletesNothing()
    {
        var outcome = await _host.RunAsync(await _host.ClaimAsync(Row(new Probe("fail")), Ct), Ct);

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.Failed, ApplicationErrors.ConcurrencyConflict.Code));
        (_host.UnitOfWork.Commits, _host.UnitOfWork.Rollbacks).Should().Be((0, 1));
        _host.Store.Rows.Should().ContainSingle().Which.Status.Should().Be(JobStatus.Running);
    }

    // Q2: the runner completes it from its own scope after the commit (T25).
    [Fact]
    public async Task JobWithoutATenant_IsNotCompletedInTheUnitOfWork()
    {
        var outcome = await _host.RunAsync(await _host.ClaimAsync(Row(new Probe("ok"), withTenant: false), Ct), Ct);

        outcome.Kind.Should().Be(JobOutcomeKind.Succeeded);
        _host.Runs.All.Should().ContainSingle().Which.Context.TenantId.Should().BeNull();
        _host.CommittedStates.Should().ContainSingle().Which.Should().Equal(JobStatus.Running);
    }

    [Fact]
    public async Task RetryAndAbandon_AreReportedAsOutcomes()
    {
        var retry = await _host.RunAsync(await _host.ClaimAsync(Row(new Probe("retry")), Ct), Ct);
        var abandon = await _host.RunAsync(await _host.ClaimAsync(Row(new Probe("abandon")), Ct), Ct);

        (retry.Kind, retry.RetryAfter).Should().Be((JobOutcomeKind.Retry, TimeSpan.FromMinutes(5)));
        (abandon.Kind, abandon.LastError).Should().Be((JobOutcomeKind.Abandoned, JobErrors.Abandon.Code));
        _host.UnitOfWork.Rollbacks.Should().Be(2);
    }

    [Fact]
    public async Task PayloadWithAnInvalidString_IsReportedForParking()
    {
        var outcome = await _host.RunAsync(await _host.ClaimAsync(Row(new Probe("ok"), payload: "{\"action\":\"ok\\u0007\"}"), Ct), Ct);

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.InvalidPayload, "core.input.invalid_characters"));
        _host.Runs.All.Should().BeEmpty();
    }

    // The guard read the payload and refused nothing; the handler ran and returned the guard's code itself, so it is retried with backoff,
    // not parked (07 §1.1; #1713 F1).
    [Fact]
    public async Task HandlerThatReturnsInvalidCharacters_IsRetried()
    {
        var registry = new JobRegistry();
        registry.Add(JobHandlerRegistration.Create<Probe, InvalidCharactersHandler<Probe>>());
        var execution = ActivatorUtilities.CreateInstance<JobExecution>(
            _host.Services, registry, new HandlerScopes(_host.Services.GetRequiredService<IServiceScopeFactory>()));

        var outcome = await execution.RunAsync(await _host.ClaimAsync(Row(new Probe("ok")), Ct), Ct);

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.Failed, InputErrors.InvalidCharacters.Code));
        _host.UnitOfWork.Rollbacks.Should().Be(1);
    }

    // The handler's type allows 60 seconds; the row allows 2.
    [Fact]
    public async Task RowTimeout_LimitsTheHandler()
    {
        var job = await _host.ClaimAsync(Row(new Probe("wait")) with { Timeout = TimeSpan.FromSeconds(2) }, Ct);

        var pending = _host.RunAsync(job, Ct).AsTask();
        await _host.Runs.Started.Task.WaitAsync(Ct).ConfigureAwait(true);
        _host.Clock.Advance(TimeSpan.FromSeconds(2));
        var outcome = await pending.ConfigureAwait(true);

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.Failed, ApplicationErrors.RequestTimeout.Code));
    }

    [Fact]
    public async Task UserScopedRequestDispatchedFromTheHandler_IsRefused()
    {
        var outcome = await _host.RunAsync(await _host.ClaimAsync(Row(new Probe("dispatch")), Ct), Ct);

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.Failed, AuthorizationErrors.SystemActor.Code));
    }

    [Fact]
    public async Task UnknownJobName_IsAFailureNotACrash()
    {
        var outcome = await _host.RunAsync(await _host.ClaimAsync(Row(new Probe("ok"), name: "tests.renamed"), Ct), Ct);

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.Failed, typeof(InvalidOperationException).ToString()));
        outcome.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("tests.renamed");
        _host.Runs.All.Should().BeEmpty();
    }

    // The claim expired and another run took the row: the late handler's completion finds it lost.
    [Fact]
    public async Task CompleteThatFindsTheClaimLost_RollsBackTheHandlersChanges()
    {
        var late = await _host.ClaimAsync(Row(new Probe("ok")), Ct);
        _host.Clock.Advance(JobHost.ClaimDuration + TimeSpan.FromSeconds(1));
        var current = await _host.ClaimAgainAsync("default", Ct);

        var outcome = await _host.RunAsync(late, Ct);

        outcome.Kind.Should().Be(JobOutcomeKind.ClaimLost);
        (_host.UnitOfWork.Commits, _host.UnitOfWork.Rollbacks).Should().Be((0, 1));
        var row = _host.Store.Rows.Should().ContainSingle().Subject;
        (row.Status, row.Job.ClaimNumber).Should().Be((JobStatus.Running, current.ClaimNumber));
    }

    // A row as the scheduler writes it, in the tenant (or none) with the correlation id and the initiator above; a payload or a name given
    // stands in for the scheduler's.
    private StoredJob Row(Probe probe, bool withTenant = true, string? payload = null, string name = "tests.probe") =>
        new(JobId.From(Guid.CreateVersion7()), withTenant ? s_tenant : null, name, "default",
            payload ?? _host.Services.GetRequiredService<JobPayloadSerializer>().Write(probe, "tests.probe"), s_correlation, 3, _host.Clock.Now)
        {
            Initiator = s_initiator,
        };

    // Generic, as ProbeHandler is, so that the generated registry of this assembly does not list it.
    private sealed class InvalidCharactersHandler<TJob> : IJobHandler<TJob>
        where TJob : IJob
    {
        public ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct) =>
            ValueTask.FromResult(Result.Failure(InputErrors.InvalidCharacters.At("Note")));
    }

    // The host's scopes, which resolve InvalidCharactersHandler as well.
    private sealed class HandlerScopes(IServiceScopeFactory inner) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new Scope(inner.CreateAsyncScope());

        private sealed class Scope(AsyncServiceScope scope) : IServiceScope, IServiceProvider, IAsyncDisposable
        {
            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type serviceType) =>
                serviceType == typeof(InvalidCharactersHandler<Probe>)
                    ? new InvalidCharactersHandler<Probe>()
                    : scope.ServiceProvider.GetService(serviceType);

            public void Dispose() => scope.Dispose();

            public ValueTask DisposeAsync() => scope.DisposeAsync();
        }
    }
}
