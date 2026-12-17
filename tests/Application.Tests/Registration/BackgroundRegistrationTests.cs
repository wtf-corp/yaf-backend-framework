using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Application.Jobs;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain.Events;

namespace Application.Tests.Registration;

public sealed class BackgroundRegistrationTests
{
    [Fact]
    public async Task JobHandler_InvokesItsHandlerFromTheScope()
    {
        var registration = JobHandlerRegistration.Create<SendReminder, SendReminderHandler>();
        var handler = new SendReminderHandler();
        await using var provider = new ServiceCollection().AddScoped(_ => handler).BuildServiceProvider();

        var result = await registration.InvokeAsync(provider, new SendReminder(), Context(), TestContext.Current.CancellationToken)
            .ConfigureAwait(true);

        result.IsSuccess.Should().BeTrue();
        handler.Runs.Should().Be(1);
        registration.JobType.Should().Be<SendReminder>();
        registration.HandlerType.Should().Be<SendReminderHandler>();
    }

    [Fact]
    public async Task JobHandler_OfAnotherJobType_Throws()
    {
        var registration = JobHandlerRegistration.Create<SendReminder, SendReminderHandler>();
        await using var provider = new ServiceCollection().AddScoped(_ => new SendReminderHandler()).BuildServiceProvider();

        var invoke = async () => await registration.InvokeAsync(provider, new CloseSession(), Context(), TestContext.Current.CancellationToken)
            .ConfigureAwait(true);

        (await invoke.Should().ThrowAsync<ArgumentException>().ConfigureAwait(true)).Which.ParamName.Should().Be("job");
    }

    [Fact]
    public async Task CronJob_CarriesItsNameAndDefaultSchedule()
    {
        var registration = CronJobRegistration.Create<CloseFinishedSessions>("catalog.close-finished-sessions", "0 */15 * * * *");
        var cronJob = new CloseFinishedSessions();
        await using var provider = new ServiceCollection().AddScoped(_ => cronJob).BuildServiceProvider();

        var result = await registration.InvokeAsync(provider, new StubCronContext(), TestContext.Current.CancellationToken).ConfigureAwait(true);

        registration.Name.Should().Be("catalog.close-finished-sessions");
        registration.DefaultSchedule.Should().Be("0 */15 * * * *");
        registration.CronJobType.Should().Be<CloseFinishedSessions>();
        result.IsSuccess.Should().BeTrue();
        cronJob.Runs.Should().Be(1);
    }

    [Fact]
    public async Task ProcessManager_ListsItsMessageTypesAndTimeouts()
    {
        var registration = OrderRegistration();
        var router = new RecordingRouter();
        await using var provider = new ServiceCollection().AddSingleton<IProcessRouter>(router).BuildServiceProvider();

        var result = await registration.InvokeAsync(provider, new OrderTimedOut(), TestContext.Current.CancellationToken).ConfigureAwait(true);

        registration.ProcessType.Should().Be<OrderProcess>();
        registration.StateType.Should().Be<OrderProcess.State>();
        registration.Name.Should().Be("process:Application.Tests.Registration.BackgroundRegistrationTests+OrderProcess");
        registration.StartMessageTypes.Should().Equal(typeof(OrderPlaced));
        registration.MessageTypes.Should().Equal(typeof(OrderPlaced), typeof(OrderPaid));
        registration.TimeoutTypes.Should().Equal(typeof(OrderTimedOut));
        result.IsSuccess.Should().BeTrue();
        router.Routed.Should().Equal((typeof(OrderProcess), typeof(OrderTimedOut)));
    }

    [Fact]
    public void Registry_WithoutTheNewMembers_ListsNone()
    {
        IHandlerRegistry registry = new HandBuiltRegistry();

        registry.JobHandlers.Should().BeEmpty();
        registry.CronJobs.Should().BeEmpty();
        registry.ProcessManagers.Should().BeEmpty();
    }

    [Fact]
    public async Task HostWithAProcessManagerAndNoRouter_FailsTheStartNamingAddYafJobs()
    {
        var services = Services(new ProcessRegistry([OrderRegistration()]));

        var act = () => StartingAsync(services);

        (await act.Should().ThrowAsync<OptionsValidationException>()).WithMessage($"*{typeof(OrderProcess).FullName}*AddYafJobs*");
    }

    [Fact]
    public async Task HostWithoutProcessManagers_NeedsNoRouter()
    {
        var services = Services(new ProcessRegistry([]));

        var act = () => StartingAsync(services);

        await act.Should().NotThrowAsync();
    }

    private static ProcessManagerRegistration OrderRegistration() =>
        ProcessManagerRegistration.Create<OrderProcess, OrderProcess.State>("process:" + typeof(OrderProcess).FullName)
            .StartedBy<OrderPlaced>()
            .Handles<OrderPaid>()
            .HandlesTimeout<OrderTimedOut>();

    private static JobContext Context() => new(JobId.New(), "catalog.send-reminder", "default", 1);

    /// <summary>The services <c>AddYafApplication</c> registers, over the given registry.</summary>
    private static IServiceCollection Services(IHandlerRegistry registry)
    {
        var services = new ServiceCollection().AddLogging().AddMetrics().AddYafApplication(_ => { });
        var registrations = services.Single(descriptor => descriptor.ServiceType == typeof(ApplicationRegistrations)).ImplementationInstance;
        ((ApplicationRegistrations)registrations!).Add(registry);
        return services;
    }

    /// <summary>Runs every startup validator, as a host does before it starts any hosted service.</summary>
    private static async Task StartingAsync(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        foreach (var validator in provider.GetServices<IAsyncStartupValidator>())
        {
            await validator.ValidateAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }

    [Job("catalog.send-reminder")]
    internal sealed record SendReminder : IJob;

    [Job("catalog.close-session")]
    internal sealed record CloseSession : IJob;

    /// <summary>
    /// Messages only listed by their types, so they are abstract; domain events, as a process manager takes no other message but a timeout.
    /// </summary>
    internal abstract record OrderPlaced : DomainEvent;

    internal abstract record OrderPaid : DomainEvent;

    internal sealed record OrderTimedOut;

    internal sealed class SendReminderHandler : IJobHandler<SendReminder>
    {
        public int Runs { get; private set; }

        public ValueTask<Result> HandleAsync(SendReminder job, JobContext context, CancellationToken ct)
        {
            Runs++;
            return ValueTask.FromResult(Result.Success());
        }
    }

    [CronJob("catalog.close-finished-sessions", DefaultSchedule = "0 */15 * * * *")]
    internal sealed class CloseFinishedSessions : ICronJob
    {
        public int Runs { get; private set; }

        public ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
        {
            Runs++;
            return ValueTask.FromResult(Result.Success());
        }
    }

    internal sealed class OrderProcess : ProcessManager<OrderProcess.State>,
        IStartedBy<OrderPlaced>, IHandles<OrderPaid>, IHandlesTimeout<OrderTimedOut>
    {
        public ValueTask<Result> HandleAsync(OrderPlaced message, IProcessContext context, CancellationToken ct) =>
            ValueTask.FromResult(Result.Success());

        public ValueTask<Result> HandleAsync(OrderPaid message, IProcessContext context, CancellationToken ct) =>
            ValueTask.FromResult(Result.Success());

        public ValueTask<Result> HandleAsync(OrderTimedOut timeout, IProcessContext context, CancellationToken ct) =>
            ValueTask.FromResult(Result.Success());

        protected override void Correlate(ICorrelationBuilder c) => c
            .On<OrderPlaced>(_ => "order")
            .On<OrderPaid>(_ => "order");

        internal sealed class State : ProcessState;
    }

    private sealed class RecordingRouter : IProcessRouter
    {
        public List<(Type Process, Type Message)> Routed { get; } = [];

        public ValueTask<Result> RouteAsync<TProcess, TMessage>(TMessage message, CancellationToken ct)
            where TProcess : class
            where TMessage : notnull
        {
            Routed.Add((typeof(TProcess), typeof(TMessage)));
            return ValueTask.FromResult(Result.Success());
        }
    }

    private sealed class StubCronContext : CronContext
    {
        public override string Name => "catalog.close-finished-sessions";

        public override DateTimeOffset ScheduledFor => DateTimeOffset.UnixEpoch;

        public override ValueTask ForEachTenantAsync(
            IReadOnlyCollection<TenantId> tenants,
            Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule,
            CancellationToken ct) => ValueTask.CompletedTask;
    }

    /// <summary>A registry that lists process managers and nothing else.</summary>
    private sealed class ProcessRegistry(IReadOnlyCollection<ProcessManagerRegistration> processManagers) : IHandlerRegistry
    {
        public IReadOnlyCollection<Type> DeclaredRequests => [];

        public IReadOnlyCollection<Type> HandledRequests => [];

        public IReadOnlyCollection<IntegrationEventHandlerRegistration> IntegrationEventHandlers => [];

        public IReadOnlyCollection<ProcessManagerRegistration> ProcessManagers => processManagers;

        public void Register(IServiceCollection services)
        {
        }

        public bool TrySend<TResult>(IRequest<TResult> request, IRequestRunner runner, CancellationToken ct, out ValueTask<TResult> result) =>
            throw new NotSupportedException();

        public bool TryStream<TItem>(IStreamQuery<TItem> query, IRequestRunner runner, CancellationToken ct, out IAsyncEnumerable<TItem> items) =>
            throw new NotSupportedException();

        public bool TryPublish(IDomainEvent domainEvent, IRequestRunner runner, CancellationToken ct, out ValueTask<Result> result) =>
            throw new NotSupportedException();
    }
}
