using Infrastructure.Tests.Jobs.Fixtures;
using Infrastructure.Tests.Processes.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Jobs;
using YAF.Application.Processes;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain.Events;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Processes;
using YAF.Testing;

namespace Infrastructure.Tests.Processes;

// 04 §9 (IProcessContext.Send), 09 §4 item 4; plan 0032, T67 and deviation 8. The process does with its context what the test's message says; the
// job it leaves runs as claimed through JobExecution, with the default pipeline around the command.
public sealed class ProcessSendTests : IDisposable
{
    private readonly TestClock _clock = new();
    private readonly Dictionary<(TenantId? Tenant, string Type, string Key), StoredProcess> _rows = [];
    private readonly SentCommands _sent = new();
    private readonly TenantId _tenant = TenantId.New();
    private readonly InMemoryJobStore _jobs;
    private readonly IHost _caller;
    private readonly IHost _runner;

    // The tenant of the context in which the next message is routed.
    private TenantId _routed;

    public ProcessSendTests()
    {
        (_jobs, _routed) = (new InMemoryJobStore(_clock.TimeProvider), _tenant);
        var caller = Builder();
        caller.Services.AddScoped<IExecutionContextAccessor>(_ => FakeExecutionContext.ForSystem("consumer:tests", _routed));
        (_caller, _runner) = (caller.Build(), Builder().Build());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A type outside the registry, a [SystemOnly] command no registry lists, and a registered [SystemOnly] query.
    public static TheoryData<string> NotSendable() => [typeof(string).ToString(), typeof(Unlisted<int>).ToString(), new CountSeats().GetType().ToString()];

    public void Dispose()
    {
        _caller.Dispose();
        _runner.Dispose();
    }

    [Fact]
    public async Task Send_SchedulesAJobThatDispatchesTheCommandAsTheSystemPrincipal()
    {
        (await RouteAsync(_tenant, context => context.Send(new ReleaseSeat(7) { Note = "a < b" }))).ShouldSucceed();
        _jobs.Rows.Should().ContainSingle().Which.Job.Name.Should().Be("yaf.process.send");

        var outcome = await RunNextAsync();

        outcome.Should().Be(JobOutcome.Completed);
        var (command, context) = _sent.All.Should().ContainSingle().Subject;
        command.Should().Be(new ReleaseSeat(7) { Note = "a < b" });
        (context.Actor.Kind, context.Actor.Name).Should().Be((PrincipalKind.System, "job:yaf.process.send"));
    }

    [Fact]
    public async Task SendJob_OfACommandThatFails_FailsWithItsError()
    {
        await RouteAsync(_tenant, context => context.Send(new ReleaseSeat(-1)));

        var outcome = await RunNextAsync();

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.Failed, ApplicationErrors.ConcurrencyConflict.Code));
    }

    [Fact]
    public async Task Send_OfACommandThatIsNotSystemOnly_ThrowsAtTheCallAndIsRefusedAgainWhenItRuns()
    {
        (await ThrownByAsync<InvalidOperationException>(new CancelOwnTicket())).Should().Contain(nameof(CancelOwnTicket)).And.Contain("[SystemOnly]");

        await ScheduleAsync(new ProcessSendJob(typeof(CancelOwnTicket).ToString(), "{}"));
        (await RunNextAsync()).Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain(nameof(CancelOwnTicket));
    }

    // Beside a classified member: one whose content its declaration does not show, and one that would be lost.
    [Fact]
    public async Task Send_OfACommandWithAClassifiedMember_ThrowsBeforeAnythingIsWritten()
    {
        (await ThrownByAsync<InvalidOperationException>(new Unlisted<Guest>(new Guest("guest-0001@example.test"))))
            .Should().Contain(".Email").And.NotContain("guest-0001");
        (await ThrownByAsync<InvalidOperationException>(new Unlisted<Door>(new Door("code-0001")))).Should().Contain(".Code").And.NotContain("code-0001");
        (await ThrownByAsync<InvalidOperationException>(new Unlisted<object>("anything"))).Should().Contain("Content");
        (await ThrownByAsync<InvalidOperationException>(new Unlisted<Computed>(new Computed(1)))).Should().Contain("Content.IsFull");
    }

    // A property, a public field and a dictionary key: each is written to the payload, and the text is in no message.
    [Fact]
    public async Task Send_OfACommandWithAControlCharacter_ThrowsAtTheCall()
    {
        (await ThrownByAsync<ArgumentException>(new Unlisted<string>("text\u0001"))).Should().NotContain("text");
        await ThrownByAsync<ArgumentException>(new ReleaseSeat(7) { Note = "text\u0001" });
        await ThrownByAsync<ArgumentException>(new ReleaseSeat(7) { Note = "text\ud800" });
        await ThrownByAsync<ArgumentException>(new Unlisted<Dictionary<string, int>>(new() { ["text\u0001"] = 1 }));
    }

    // Only the command is written to the payload: a classified member of its result type is not stored.
    [Fact]
    public async Task CommandWhoseResultTypeHasAClassifiedMember_IsSent()
    {
        (await RouteAsync(_tenant, context => context.Send(new FindGuest(7)))).ShouldSucceed();

        var outcome = await RunNextAsync();

        outcome.Should().Be(JobOutcome.Completed);
    }

    [Fact]
    public async Task Send_OfACommandTheHostDoesNotRegister_ThrowsAtTheCallAndWritesNothing()
    {
        (await ThrownByAsync<InvalidOperationException>(new Unlisted<int>(1))).Should().Contain("Unlisted").And.Contain("AddHandlersFrom");

        var route = () => RouteAsync(_tenant, context => context.Send(new Unlisted<int>(1)));

        await route.Should().ThrowAsync<InvalidOperationException>();
        (_jobs.Rows.Count, _rows.Count).Should().Be((0, 0));
    }

    [Theory]
    [MemberData(nameof(NotSendable))]
    public async Task SendJob_ResolvesItsCommandOnlyAmongRegisteredSystemOnlyRequests(string type)
    {
        await ScheduleAsync(new ProcessSendJob(type, "{}"));

        var outcome = await RunNextAsync();

        outcome.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain(type);
        _sent.All.Should().BeEmpty();
    }

    [Fact]
    public async Task SendJob_WithANameTheHostDoesNotRegister_Fails()
    {
        await ScheduleAsync(new ProcessSendJob("Tests.Renamed", "\"content\""));

        var outcome = await RunNextAsync();

        outcome.Kind.Should().Be(JobOutcomeKind.Failed);
        outcome.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("Tests.Renamed").And.NotContain("content");
    }

    [Fact]
    public async Task Send_FromAFailedHandler_WritesNothing()
    {
        var result = await RouteAsync(_tenant, context => context.Send(new ReleaseSeat(7)), fails: true);

        result.ShouldFailWith(ApplicationErrors.ConcurrencyConflict);
        (_jobs.Rows.Count, _rows.Count).Should().Be((0, 0));
    }

    [Fact]
    public async Task SendJob_RunsInTheProcessesTenant()
    {
        var other = TenantId.New();
        await RouteAsync(_tenant, context => context.Send(new ReleaseSeat(1)));
        await RouteAsync(other, context => context.Send(new ReleaseSeat(2)));

        await RunNextAsync();
        await RunNextAsync();

        _sent.All.Select(sent => (sent.Command.Seat, sent.Context.TenantId)).Should().BeEquivalentTo(new[] { (1, (TenantId?)_tenant), (2, other) });
    }

    // The message of the exception the call itself throws; nothing is written.
    private async Task<string> ThrownByAsync<TException>(ICommand<Result> command)
        where TException : Exception
    {
        TException? thrown = null;
        await RouteAsync(_tenant, context => thrown = Assert.Throws<TException>(() => context.Send(command)), fails: true).ConfigureAwait(false);
        _jobs.Rows.Should().BeEmpty();
        return thrown!.Message;
    }

    private Task<Result> RouteAsync(TenantId tenant, Action<IProcessContext> output, bool fails = false) => InScopeAsync(tenant, services =>
        services.GetRequiredService<IProcessRouter>().RouteAsync<SendingProcess, SendRequested>(new SendRequested(output, fails), Ct));

    private Task<Result> ScheduleAsync(ProcessSendJob job) => InScopeAsync(_tenant, services =>
    {
        services.GetRequiredService<IJobScheduler>().Schedule(job);
        return ValueTask.FromResult(Result.Success());
    });

    private async Task<Result> InScopeAsync(TenantId tenant, Func<IServiceProvider, ValueTask<Result>> work)
    {
        _routed = tenant;
        using var scope = _caller.Services.CreateScope();
        return await work(scope.ServiceProvider).ConfigureAwait(false);
    }

    private async Task<JobOutcome> RunNextAsync()
    {
        var job = (await _jobs.ClaimAsync(new JobClaim(JobHost.Holder, "default", 1, JobHost.ClaimDuration), Ct).ConfigureAwait(false)).Single();
        return await _runner.Services.GetRequiredService<JobExecution>().RunAsync(job, Ct).ConfigureAwait(false);
    }

    private HostApplicationBuilder Builder()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider)
            .AddSingleton<IJobStore>(_jobs)
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddScoped<IProcessStateStore>(scope => new InMemoryProcessStateStore(_rows, scope.GetRequiredService<IExecutionContextAccessor>()))
            .AddYafApplication(application => application.AddHandlersFrom<ProcessSendTests>().UsePipeline(pipeline => pipeline.UseDefaults()))

            // After the generated registrations, which these replace.
            .AddScoped<IRequestHandler<ReleaseSeat, Result>>(scope => new ReleaseSeatHandler(_sent, scope.GetRequiredService<IExecutionContextAccessor>()))
            .AddScoped<IRequestHandler<CountSeats, Result>>(_ => new CountSeatsHandler())
            .AddScoped<IRequestHandler<FindGuest, Result<Guest>>>(_ => new FindGuestHandler());
        builder.AddYafJobs(_ => { });
        return builder;
    }
}

internal sealed record SendRequested(Action<IProcessContext> Output, bool Fails) : DomainEvent;

internal sealed class SendingProcess : ProcessManager<SendingProcess.State>, IStartedBy<SendRequested>
{
    public ValueTask<Result> HandleAsync(SendRequested message, IProcessContext context, CancellationToken ct)
    {
        message.Output(context);
        return ValueTask.FromResult(message.Fails ? Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError()) : Result.Success());
    }

    protected override void Correlate(ICorrelationBuilder c) => c.On<SendRequested>(_ => "seat-0001");

    internal sealed class State : ProcessState;
}

// Its note is a public field, which the serializer writes and the input guard does not read.
[SystemOnly]
internal sealed record ReleaseSeat(int Seat) : ICommand<Result>
{
    public string Note = "";
}

// Its result type has a classified member; the command has none.
[SystemOnly]
internal sealed record FindGuest(int Seat) : ICommand<Result<Guest>>;

[SystemOnly]
internal sealed record CountSeats : IQuery<Result>;

// Generic, so that the generated registry of this assembly does not list it.
[SystemOnly]
internal sealed record Unlisted<TContent>(TContent Content) : ICommand<Result>;

internal sealed record Guest([property: PersonalData(PersonalDataCategory.Contact)] string Email);

internal sealed record Door([property: SecretData] string Code);

internal sealed record Computed(int Seats)
{
    public bool IsFull => Seats > 1;
}

internal sealed class SentCommands
{
    public List<(ReleaseSeat Command, IExecutionContext Context)> All { get; } = [];
}

internal sealed class ReleaseSeatHandler(SentCommands sent, IExecutionContextAccessor accessor) : IRequestHandler<ReleaseSeat, Result>
{
    public ValueTask<Result> HandleAsync(ReleaseSeat request, CancellationToken ct)
    {
        sent.All.Add((request, accessor.Current));
        return ValueTask.FromResult(request.Seat < 0 ? Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError()) : Result.Success());
    }
}

internal sealed class FindGuestHandler : IRequestHandler<FindGuest, Result<Guest>>
{
    public ValueTask<Result<Guest>> HandleAsync(FindGuest request, CancellationToken ct) => ValueTask.FromResult(Result.Success(new Guest("guest-0001@example.test")));
}

internal sealed class CountSeatsHandler : IRequestHandler<CountSeats, Result>
{
    public ValueTask<Result> HandleAsync(CountSeats request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
}
