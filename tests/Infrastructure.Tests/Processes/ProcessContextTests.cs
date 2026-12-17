using Infrastructure.Tests.Jobs.Fixtures;
using Infrastructure.Tests.Processes.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Jobs;
using YAF.Application.Messaging;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain.Events;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Infrastructure.Processes;
using YAF.Testing;

namespace Infrastructure.Tests.Processes;

// 04 §9 (IProcessContext: Publish, RequestTimeout, Complete); plan 0032, T34 and "Send and timeouts of a process manager". A message is routed
// in a unit of work and a context of the test; a timeout runs as its claimed job through JobExecution, in the context built from its row. The
// state store and the publisher exist only inside the unit of work, and the store reads only the rows of its context's tenant.
public sealed class ProcessContextTests : IDisposable
{
    private const string Visit = "visit-0001";
    private const string ProcessType = "process:Infrastructure.Tests.Processes.VisitProcess";

    private readonly TestClock _clock = new();
    private readonly Dictionary<(TenantId? Tenant, string Type, string Key), StoredProcess> _rows = [];
    private readonly RecordingIntegrationEventPublisher _published = new();
    private readonly UnitOfWork _work = new();
    private readonly TenantId _tenant = TenantId.New();
    private readonly InMemoryJobStore _jobs;
    private readonly IHost _caller;
    private readonly IHost _runner;

    public ProcessContextTests()
    {
        _jobs = new InMemoryJobStore(_clock.TimeProvider);
        var caller = Builder();
        caller.Services.AddScoped<IExecutionContextAccessor>(_ => FakeExecutionContext.ForSystem("consumer:tests", _tenant));
        (_caller, _runner) = (caller.Build(), Builder().Build());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private StoredProcess Row => _rows[(_tenant, ProcessType, Visit)];

    public void Dispose()
    {
        _caller.Dispose();
        _runner.Dispose();
    }

    [Fact]
    public async Task RequestTimeout_SchedulesAJobDueAfterTheDelay()
    {
        (await RouteAsync(new VisitStarted(Visit))).ShouldSucceed();

        var job = _jobs.Rows.Should().ContainSingle().Which.Job;
        (job.Name, job.Tenant, job.NotBefore).Should().Be(("yaf.process.timeout", _tenant, _clock.Now + VisitProcess.Patience));
    }

    [Fact]
    public async Task Timeout_IsRoutedToItsHandlerWithTheState()
    {
        await RouteAsync(new VisitStarted(Visit));
        _clock.Advance(TimeSpan.FromMinutes(1));
        await RouteAsync(new VisitStarted("visit-0002"));

        var outcome = await RunTimeoutAsync();

        outcome.Should().Be(JobOutcome.Completed);
        Row.Should().Be(new StoredProcess(ProcessType, Visit, """{"steps":["started","nobody came"]}""", StoredProcess.Active, Version: 2));
        _rows[(_tenant, ProcessType, "visit-0002")].Version.Should().Be(1);
    }

    [Fact]
    public async Task TimeoutForACompletedProcess_IsIgnored()
    {
        await RouteAsync(new VisitStarted(Visit));
        await RouteAsync(new VisitChanged(Visit, "complete"));
        var completed = Row;

        var outcome = await RunTimeoutAsync();

        (outcome, Row).Should().Be((JobOutcome.Completed, completed));
    }

    // A timeout, then a process manager, that was renamed while the row was in flight, and a type that exists and is no timeout of the process.
    [Theory]
    [InlineData(ProcessType, "Tests.Renamed", "Tests.Renamed")]
    [InlineData(ProcessType, "System.String", "System.String")]
    [InlineData("process:Tests.Renamed", "Infrastructure.Tests.Processes.VisitExpired", "process:Tests.Renamed")]
    public async Task TimeoutJob_WithANameTheHostDoesNotRegister_Fails(string process, string timeout, string named)
    {
        await InWorkAsync(services =>
        {
            services.GetRequiredService<IJobScheduler>().Schedule(new ProcessTimeoutJob(process, Visit, timeout, "\"content\""));
            return ValueTask.FromResult(Result.Success());
        });

        var outcome = await RunTimeoutAsync();

        outcome.Kind.Should().Be(JobOutcomeKind.Failed);
        outcome.Exception.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().Contain(named).And.NotContain(Visit).And.NotContain("content");
    }

    [Fact]
    public async Task Publish_GoesThroughTheOutboxPublisher()
    {
        await RouteAsync(new VisitStarted(Visit));

        await RouteAsync(new VisitChanged(Visit, "publish"));

        _published.Published().Should().ContainSingle().Which.Event.Should().Be(new TicketIssuedV1(Visit));
    }

    [Fact]
    public async Task PublishWithOptions_PassesThePartitionKeyToThePublisher()
    {
        await RouteAsync(new VisitStarted(Visit));

        await RouteAsync(new VisitChanged(Visit, "publish with key"));

        _published.Published().Should().ContainSingle().Which.Should().Be((new TicketIssuedV1(Visit), new PublishOptions(PartitionKey: Visit)));
    }

    [Fact]
    public async Task PublishWithOptions_FromAFailedHandler_PublishesNothing()
    {
        await RouteAsync(new VisitStarted(Visit));

        (await RouteAsync(new VisitChanged(Visit, "fail publishing with key"))).ShouldFailWith(ApplicationErrors.ConcurrencyConflict);

        _published.Published().Should().BeEmpty();
    }

    [Fact]
    public async Task PublishWithOptions_NullOptions_Throws()
    {
        await RouteAsync(new VisitStarted(Visit));

        var route = () => RouteAsync(new VisitChanged(Visit, "publish with null options"));

        (await route.Should().ThrowAsync<ArgumentNullException>()).Which.ParamName.Should().Be("options");
        _published.Published().Should().BeEmpty();
    }

    [Fact]
    public async Task Complete_EndsTheProcess()
    {
        await RouteAsync(new VisitStarted(Visit));

        await RouteAsync(new VisitChanged(Visit, "complete"));
        await RouteAsync(new VisitChanged(Visit, "publish"));

        Row.Should().Be(new StoredProcess(ProcessType, Visit, """{"steps":["started","complete"]}""", StoredProcess.Completed, Version: 2));
        _published.Published().Should().BeEmpty();
    }

    // Both handlers ask for every output and then fail: one of a message, and one of a timeout.
    [Fact]
    public async Task Outputs_OfAFailedHandler_AreNotWritten()
    {
        await RouteAsync(new VisitStarted(Visit, Reason: "fail"));
        var before = Row;

        (await RouteAsync(new VisitChanged(Visit, "fail"))).ShouldFailWith(ApplicationErrors.ConcurrencyConflict);
        (await RunTimeoutAsync()).LastError.Should().Be(ApplicationErrors.ConcurrencyConflict.Code);

        Row.Should().Be(before);
        _jobs.Rows.Should().ContainSingle("only the start asked for a timeout and succeeded");
        _published.Published().Should().BeEmpty();
    }

    // The job's own check of its strings would see a control character only escaped, inside the payload.
    [Theory]
    [InlineData("negative delay", typeof(ArgumentOutOfRangeException))]
    [InlineData("unhandled type", typeof(InvalidOperationException))]
    [InlineData("control character", typeof(ArgumentException))]
    public async Task RequestTimeout_ThatCannotBeDelivered_ThrowsAtTheCall(string action, Type expected)
    {
        await RouteAsync(new VisitStarted(Visit));

        var route = () => RouteAsync(new VisitChanged(Visit, action));

        (await route.Should().ThrowAsync<Exception>()).Which.Should().BeOfType(expected);
    }

    // The payload is written with public fields too, which the input guard does not read.
    [Fact]
    public async Task TimeoutWithAControlCharacterInAPublicField_IsRefused()
    {
        await RouteAsync(new VisitStarted(Visit));

        var route = () => RouteAsync(new VisitChanged(Visit, "control character in a field"));

        await route.Should().ThrowAsync<ArgumentException>();
        _jobs.Rows.Should().ContainSingle("only the start asked for a timeout");
    }

    // Beside a classified member: one whose content its declaration does not show, so that the check cannot see it, and one that would be lost.
    [Fact]
    public async Task TimeoutWithAClassifiedMember_FailsTheStart()
    {
        var builder = Builder();
        builder.Services.AddSingleton(new ProcessRegistry([Listed(new GuestExpired("")), Listed(new OpenExpired(0)), Listed(new VisitExpired(""))]));
        using var host = builder.Build();

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .ContainAll("GuestExpired.Email", "OpenExpired.Anything", "OpenExpired.Seats").And.NotContain(nameof(VisitExpired));
    }

    // Takes an instance, so that the analyzers see each timeout type used (CA1812).
    private static ProcessManagerRegistration Listed<TTimeout>(TTimeout timeout)
        where TTimeout : notnull =>
        ProcessManagerRegistration.Create<ListedTimeoutProcess<TTimeout>, OrderProcess.State>($"tests.{timeout.GetType().Name}").HandlesTimeout<TTimeout>();

    private Task<Result> RouteAsync<TMessage>(TMessage message)
        where TMessage : notnull =>
        InWorkAsync(services => services.GetRequiredService<IProcessRouter>().RouteAsync<VisitProcess, TMessage>(message, Ct));

    private async Task<Result> InWorkAsync(Func<IServiceProvider, ValueTask<Result>> work)
    {
        using var scope = _caller.Services.CreateScope();
        return await _work.ExecuteAsync(_ => work(scope.ServiceProvider), Ct).ConfigureAwait(false);
    }

    // Runs the first timeout once it is due, as the runner would.
    private async Task<JobOutcome> RunTimeoutAsync()
    {
        _clock.Advance(VisitProcess.Patience);
        var job = (await _jobs.ClaimAsync(new JobClaim(JobHost.Holder, "default", 1, JobHost.ClaimDuration), Ct).ConfigureAwait(false)).Single();
        return await _runner.Services.GetRequiredService<JobExecution>().RunAsync(job, Ct).ConfigureAwait(false);
    }

    private HostApplicationBuilder Builder()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider)
            .AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddSingleton<IJobStore>(_jobs)
            .AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(_clock.TimeProvider))
            .AddSingleton<IUnitOfWork>(_work)
            .AddScoped<IIntegrationEventPublisher>(_ => _work.Opened(_published))
            .AddScoped<IProcessStateStore>(scope => _work.Opened(new InMemoryProcessStateStore(_rows, scope.GetRequiredService<IExecutionContextAccessor>())))
            .AddYafApplication(application => application.AddHandlersFrom<ProcessContextTests>());
        builder.AddYafJobs(_ => { });
        return builder;
    }

    private sealed class UnitOfWork : IUnitOfWork
    {
        private bool _isOpen;

        public T Opened<T>(T service) => _isOpen ? service : throw new InvalidOperationException("No unit of work is active.");

        public async ValueTask<TResult> ExecuteAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
            where TResult : IResult
        {
            _isOpen = true;
            var result = await work(ct).ConfigureAwait(false);
            _isOpen = false;
            return result;
        }
    }
}

internal sealed record VisitStarted(string Visit, string Reason = "nobody came") : DomainEvent;

internal sealed record VisitChanged(string Visit, string Action) : DomainEvent;

internal sealed record VisitExpired(string Reason);

// Its note is a public field, which the serializer writes.
internal sealed record NoteExpired
{
    public string Note = "";
}

internal sealed record GuestExpired([property: PersonalData(PersonalDataCategory.Contact)] string Email);

internal sealed record OpenExpired(object Anything)
{
    public List<int> Seats { get; } = [];
}

// The process manager of the context's tests: its start asks for a timeout, a change does what its action says.
internal sealed class VisitProcess : ProcessManager<VisitProcess.State>, IStartedBy<VisitStarted>, IHandles<VisitChanged>, IHandlesTimeout<VisitExpired>,
    IHandlesTimeout<NoteExpired>
{
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);

    public ValueTask<Result> HandleAsync(VisitStarted message, IProcessContext context, CancellationToken ct) =>
        Handled("started", () => context.RequestTimeout(new VisitExpired(message.Reason), Patience));

    public ValueTask<Result> HandleAsync(VisitChanged message, IProcessContext context, CancellationToken ct) => Handled(message.Action, message.Action switch
    {
        "publish" => () => context.Publish(new TicketIssuedV1(message.Visit)),
        "publish with key" or "fail publishing with key" =>
            () => context.Publish(new TicketIssuedV1(message.Visit), new PublishOptions(PartitionKey: message.Visit)),
        "publish with null options" => () => context.Publish(new TicketIssuedV1(message.Visit), null!),
        "complete" => context.Complete,
        "negative delay" => () => context.RequestTimeout(new VisitExpired(""), TimeSpan.FromTicks(-1)),
        "unhandled type" => () => context.RequestTimeout("a string", Patience),
        "control character" => () => context.RequestTimeout(new VisitExpired("\u0001"), Patience),
        "control character in a field" => () => context.RequestTimeout(new NoteExpired { Note = "\u0001" }, Patience),
        _ => () => Everything(context),
    });

    public ValueTask<Result> HandleAsync(VisitExpired timeout, IProcessContext context, CancellationToken ct) =>
        Handled(timeout.Reason, timeout.Reason == "fail" ? () => Everything(context) : () => { });

    public ValueTask<Result> HandleAsync(NoteExpired timeout, IProcessContext context, CancellationToken ct) => Handled(timeout.Note, () => { });

    protected override void Correlate(ICorrelationBuilder c) => c.On<VisitStarted>(e => e.Visit).On<VisitChanged>(e => e.Visit);

    private static void Everything(IProcessContext context)
    {
        context.Publish(new TicketIssuedV1("t-1"));
        context.RequestTimeout(new VisitExpired("again"), Patience);
        context.Complete();
    }

    private ValueTask<Result> Handled(string step, Action output)
    {
        Data.Steps.Add(step);
        output();
        return ValueTask.FromResult(step.StartsWith("fail", StringComparison.Ordinal)
            ? Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError())
            : Result.Success());
    }

    internal sealed class State : ProcessState
    {
        public List<string> Steps { get; set; } = [];
    }
}

// Abstract, so that the generated registry of this assembly does not list it: the test of the start check does.
internal abstract class ListedTimeoutProcess<TTimeout> : ProcessManager<OrderProcess.State>, IHandlesTimeout<TTimeout>
    where TTimeout : notnull
{
    public abstract ValueTask<Result> HandleAsync(TTimeout timeout, IProcessContext context, CancellationToken ct);
}
