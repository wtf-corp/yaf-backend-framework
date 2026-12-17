using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Serialization;
using Infrastructure.Tests.Jobs.Fixtures;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Infrastructure.Tests.Processes.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Messaging;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Infrastructure.Processes;
using YAF.Testing;

namespace Infrastructure.Tests.Processes;

// 04 §9 (state, correlation, completed and unknown processes); plan 0032, T33, Q8 and "Process managers". A message is routed in a scope with
// the caller's tenant; the host has no IUnitOfWork, so a router that opened one would fail.
public sealed class ProcessRouterTests : IDisposable
{
    private const string Order = "order-0001";
    private const string ProcessType = "process:Infrastructure.Tests.Processes.Fixtures.OrderProcess";

    private readonly TestClock _clock = new();
    private readonly Dictionary<(TenantId? Tenant, string Type, string Key), StoredProcess> _rows = [];
    private TenantId _tenant = TenantId.New();
    private IHost? _host;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task StartMessage_CreatesTheProcessAndSavesItsData()
    {
        var result = await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));

        result.IsSuccess.Should().BeTrue();
        _rows.Should().ContainSingle();
        Row().Should().Be(new StoredProcess(ProcessType, Order, $$"""{"tenant":"{{_tenant}}","steps":["placed"]}""", "active", Version: 1));
    }

    [Fact]
    public async Task LaterMessage_LoadsTheStateByItsKey()
    {
        await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));
        await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced("order-0002"));

        await RouteAsync<OrderProcess, OrderPaid>(new OrderPaid(Order));

        Row().Data.Should().Contain("""["placed","paid"]""");
        _rows[(_tenant, ProcessType, "order-0002")].Data.Should().Contain("""["placed"]""");
    }

    [Fact]
    public async Task MessageForAnUnknownProcess_IsIgnoredAndLogged()
    {
        var result = await RouteAsync<OrderProcess, OrderPaid>(new OrderPaid(Order));

        result.IsSuccess.Should().BeTrue();
        _rows.Should().BeEmpty();
        var record = Ignored().Should().ContainSingle().Which;
        record.Level.Should().Be(LogLevel.Information);
        record.Message.Should().Contain(ProcessType).And.Contain(nameof(OrderPaid)).And.Contain("unknown");
        LogAssert.ContainsNo(_host!.Services.GetFakeLogCollector(), Order);
    }

    [Fact]
    public async Task MessageForACompletedProcess_IsIgnored()
    {
        await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));
        var completed = _rows[(_tenant, ProcessType, Order)] = Row() with { Status = StoredProcess.Completed };

        var later = await RouteAsync<OrderProcess, OrderPaid>(new OrderPaid(Order));
        var start = await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));

        (later.IsSuccess, start.IsSuccess, Row()).Should().Be((true, true, completed));
        Ignored().Should().HaveCount(2).And.OnlyContain(log => log.Message.Contains("completed"));
    }

    [Fact]
    public async Task SecondStartMessage_HandlesTheExistingProcess()
    {
        await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));

        await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));

        Row().Data.Should().Contain("""["placed","placed"]""");
    }

    [Fact]
    public async Task FailedHandler_SavesNothing()
    {
        await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));
        var before = Row();

        var result = await RouteAsync<OrderProcess, OrderPaid>(new OrderPaid(Order, Refused: true));

        result.ShouldFailWith(ApplicationErrors.ConcurrencyConflict);
        Row().Should().Be(before);
    }

    [Fact]
    public async Task Version_GrowsByOnePerMessage()
    {
        await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));
        var first = Row().Version;

        await RouteAsync<OrderProcess, OrderPaid>(new OrderPaid(Order));

        (first, Row().Version).Should().Be((1, 2));
    }

    [Fact]
    public async Task Process_RunsInTheCallersTenant()
    {
        var first = _tenant;
        await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));
        _tenant = TenantId.New();

        await RouteAsync<OrderProcess, OrderPlaced>(new OrderPlaced(Order));

        Row().Data.Should().Contain($"{_tenant}").And.Contain("""["placed"]""");
        _rows[(first, ProcessType, Order)].Data.Should().Contain($"{first}").And.Contain("""["placed"]""");
    }

    // Through the generated adapter, which the consumer runtime calls under the registration's consumer name, the inbox key.
    [Fact]
    public async Task ProcessManagerWithAnExplicitConsumerName_UsesItAsInboxKeyAndProcessType()
    {
        var handler = RoutingHost().Services.GetRequiredService<ApplicationRegistrations>().Registries
            .SelectMany(registry => registry.IntegrationEventHandlers).Single(registration => registration.Consumer == "tests.named-tickets");
        var context = new MessageContext(MessageId.New(), "ticket", handler.Consumer, 1, _clock.Now, null);

        await InScopeAsync(scope => handler.InvokeAsync(scope, new TicketIssuedV1("t-1"), context, Ct));

        _rows.Keys.Should().Equal((_tenant, "tests.named-tickets", "t-1"));
    }

    [Fact]
    public async Task StateWithAClassifiedMember_FailsTheStart()
    {
        var start = () => StartAsync(Listed<PersonalState>("tests.personal"), Listed<NestedState>("tests.nested"), Listed<OrderProcess.State>("tests.plain"));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain("PersonalState.Email").And.Contain("NestedState.Doors.Code").And.NotContain("OrderProcess");
    }

    // What such a member stores, AskGuest.Email for one, is not in its declaration, so the classification check would miss it. The serializer
    // creates the converter and the derived state; created here, they are seen as used (CA1812).
    [Fact]
    public async Task StateWithAMemberWhoseContentIsNotDeclared_FailsTheStartNamingIt()
    {
        _ = (new OpenState.AnyConverter<int>(), new OpenState.DerivedState());
        string[] members = ["Current", "Anything", "Contract", "Raw", "Node", "ByType", "ByMember", "Rest"];

        var start = () => StartAsync(Listed<OpenState>("tests.open"));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .ContainAll(members.Select(member => $"OpenState.{member},").Prepend(" OpenState,").SkipLast(1)).And.Contain("OpenState.Rest:");
    }

    // Such a member would come back empty with the second message, and the next save would overwrite what the first stored.
    [Fact]
    public async Task StateWithAMemberThatCannotBeReadBack_FailsTheStartNamingItAndTheRemedy()
    {
        var start = () => StartAsync(Listed<LossyState>("tests.lossy"));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain("LossyState.Opened").And.Contain("LossyState.Seats").And.Contain("LossyState.IsFull").And.Contain("LossyState.Rows.Number")
            .And.Contain("public setter").And.Contain("[JsonIgnore]");
    }

    [Fact]
    public async Task StateReadBackThroughSettersAndConstructors_Starts()
    {
        var start = () => StartAsync(Listed<RestorableState>("tests.restorable"));

        await start.Should().NotThrowAsync();
    }

    // The serializer writes no such member, so each message would find it empty. One with [JsonInclude], or with [JsonIgnore] as a public
    // member stores it, is not refused; nor is what the compiler generates, such as the contract of a record.
    [Fact]
    public async Task StateWithANonPublicMemberWithoutJsonInclude_FailsTheStart()
    {
        var start = () => StartAsync(Listed<HiddenState>("tests.hidden"));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain("HiddenState._opened,").And.Contain("HiddenState.Note,").And.Contain("HiddenState.Rooms.Door:")
            .And.Contain("[JsonInclude]").And.Contain("public").And.NotContainAny("Kept", "_count", "EqualityContract", "Number");
    }

    // Systems.Booking is an app's namespace, not the framework's: its type is checked as any other. It is created at run time, as this file
    // can declare no second namespace; its private field is not written, so each message would find it empty. The state created here is seen
    // as used (CA1812).
    [Fact]
    public async Task StateTypeInANamespaceThatStartsWithSystem_IsCheckedAsAnAppType()
    {
        _ = new BookingState<object>();
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("SystemsBooking"), AssemblyBuilderAccess.Run).DefineDynamicModule("SystemsBooking");
        var booking = module.DefineType("Systems.Booking.Seats", TypeAttributes.Public | TypeAttributes.Sealed);
        booking.DefineField("_held", typeof(int), FieldAttributes.Private);
        booking.DefineDefaultConstructor(MethodAttributes.Public);
        var state = typeof(BookingState<>).MakeGenericType(booking.CreateType());
        var listed = (ProcessManagerRegistration)typeof(ProcessRouterTests).GetMethod(nameof(Listed), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(state).Invoke(null, ["tests.booking"])!;

        var start = () => StartAsync(listed);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("Booking._held");
    }

    // KeyValuePair, in System.Collections.Generic, holds its key and value in private fields; the serializer writes them through Key and Value.
    [Fact]
    public async Task MemberOfATypeInSystemCollections_IsStillSkipped()
    {
        var start = () => StartAsync(Listed<PairState>("tests.pair"));

        await start.Should().NotThrowAsync();
    }

    // They would share one row per correlation key, and each would read and overwrite the other's state.
    [Fact]
    public async Task TwoProcessManagersWithOneConsumerName_FailTheStart()
    {
        var start = () => StartAsync(Listed<OrderProcess.State>("tests.shared"), Listed<RestorableState>("tests.shared"), Listed<NamedTicketProcess.State>("tests.own"));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain("tests.shared").And.Contain("ListedProcess`1[Infrastructure.Tests.Processes.Fixtures.OrderProcess+State]")
            .And.Contain("ListedProcess`1[Infrastructure.Tests.Processes.Fixtures.RestorableState]").And.Contain("[Consumer(name)]").And.NotContain("tests.own");
    }

    [Fact]
    public async Task HostWithAddYafJobsAProcessManagerAndNoStateStore_FailsTheStartNamingUseProcessState()
    {
        var start = () => StartAsync(Builder(withStore: false));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("UseProcessState").And.Contain(nameof(OrderProcess));
    }

    [Fact]
    public async Task HostWithAddYafJobsAndNoProcessManager_NeedsNoStateStore()
    {
        var builder = Builder(withStore: false);
        builder.Services.AddSingleton(new ProcessRegistry([]));

        var start = () => StartAsync(builder);

        await start.Should().NotThrowAsync();
    }

    // A migrator handles no message, as it runs no job.
    [Fact]
    public async Task MigratorHostWithAProcessManager_NeedsNoStateStore()
    {
        var builder = Builder(withStore: false);
        builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));

        var start = () => StartAsync(builder);

        await start.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ProcessManagerWhoseConsumerNameIsOverTheBound_FailsTheStartNamingConsumerAttribute()
    {
        var atTheBound = () => StartAsync(Listed<OrderProcess.State>(new string('a', 184)));
        var over = () => StartAsync(Listed<OrderProcess.State>(new string('a', 185)));

        await atTheBound.Should().NotThrowAsync();
        (await over.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("ListedProcess").And.Contain("[Consumer(name)]");
    }

    // The generated adapter delivers domain and integration events only, so such a message would be listed and never handled.
    [Fact]
    public async Task MessageThatIsNeitherAnEventNorATimeout_FailsTheStart()
    {
        var start = () => StartAsync(ProcessManagerRegistration.Create<CommandStartedProcess, OrderProcess.State>("tests.command-started")
            .StartedBy<StartOrder>().Handles<TicketIssuedV1>());

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain(typeof(CommandStartedProcess).FullName).And.Contain(typeof(StartOrder).FullName).And.NotContain(nameof(TicketIssuedV1));
    }

    // A timeout answers a process that existed; as a start message too, one that found no process would start another. The registration
    // refuses the type, as it refuses any type listed twice.
    [Fact]
    public void MessageThatIsBothATimeoutAndAStartMessage_IsRefusedByTheRegistration()
    {
        var register = () => ProcessManagerRegistration.Create<TimeoutStartedProcess, OrderProcess.State>("tests.timeout-started")
            .StartedBy<OrderTimedOut>().HandlesTimeout<OrderTimedOut>();

        register.Should().Throw<InvalidOperationException>().WithMessage($"*{typeof(TimeoutStartedProcess)} lists {typeof(OrderTimedOut)} twice*");
    }

    private static ProcessManagerRegistration Listed<TState>(string name)
        where TState : ProcessState, new() => ProcessManagerRegistration.Create<ListedProcess<TState>, TState>(name);

    private StoredProcess Row() => _rows[(_tenant, ProcessType, Order)];

    private List<FakeLogRecord> Ignored() =>
        [.. _host!.Services.GetFakeLogCollector().GetSnapshot().Where(log => log.Id.Id == TelemetryCatalog.ProcessMessageIgnored)];

    private Task<Result> RouteAsync<TProcess, TMessage>(TMessage message)
        where TProcess : class
        where TMessage : notnull =>
        InScopeAsync(scope => scope.GetRequiredService<IProcessRouter>().RouteAsync<TProcess, TMessage>(message, Ct));

    private async Task<Result> InScopeAsync(Func<IServiceProvider, ValueTask<Result>> work)
    {
        using var scope = RoutingHost().Services.CreateScope();
        return await work(scope.ServiceProvider).ConfigureAwait(false);
    }

    private IHost RoutingHost() => _host ??= Builder(withStore: true).Build();

    private Task StartAsync(params ProcessManagerRegistration[] processes)
    {
        var builder = Builder(withStore: true);
        builder.Services.AddSingleton(new ProcessRegistry(processes));
        return StartAsync(builder);
    }

    private async Task StartAsync(HostApplicationBuilder builder)
    {
        _host?.Dispose();
        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    // AddYafJobs is called twice, as two modules of a host do. The process managers are those the generated registry of this assembly lists.
    private HostApplicationBuilder Builder(bool withStore)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Logging.AddFakeLogging();
        builder.Services.AddMetrics().AddSingleton(_clock.TimeProvider)
            .AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddSingleton<IJobStore>(new InMemoryJobStore(_clock.TimeProvider))
            .AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(_clock.TimeProvider))
            .AddYafApplication(application => application.AddHandlersFrom<ProcessRouterTests>())
            .AddScoped<IExecutionContextAccessor>(_ => FakeExecutionContext.ForSystem("consumer:tests", _tenant));
        if (withStore)
        {
            builder.Services.AddScoped<IProcessStateStore>(scope => new InMemoryProcessStateStore(_rows, scope.GetRequiredService<IExecutionContextAccessor>()));
        }

        builder.AddYafJobs(_ => { }).AddYafJobs(_ => { });
        return builder;
    }

    // Members the serializer does not write: a private field, an internal property and one below them. Kept and Count are written; _count is
    // stored through Count, which [JsonIgnore] says.
    internal sealed class HiddenState : ProcessState
    {
        [JsonIgnore]
        private int _count;

        private int _opened = 1;

        public List<Room> Rooms { get; set; } = [new()];

        [JsonInclude]
        internal int Kept { get; set; }

        internal string Note { get; set; } = "";

        public int Count { get => _count + _opened; set => _count = value; }

        internal sealed record Room
        {
            public int Number { get; set; }

            internal string Door { get; set; } = "";
        }
    }

    internal sealed class BookingState<TBooking> : ProcessState
        where TBooking : new()
    {
        public TBooking Booking { get; set; } = new();
    }

    internal sealed class PairState : ProcessState
    {
        public KeyValuePair<string, int> Last { get; set; } = new("a", 1);
    }

    // Abstract, so that the generated registry of this assembly does not list it, nor the messages it takes.
    internal abstract class CommandStartedProcess : ProcessManager<OrderProcess.State>, IStartedBy<StartOrder>, IHandles<TicketIssuedV1>
    {
        public abstract ValueTask<Result> HandleAsync(StartOrder message, IProcessContext context, CancellationToken ct);

        public abstract ValueTask<Result> HandleAsync(TicketIssuedV1 message, IProcessContext context, CancellationToken ct);
    }

    internal abstract class TimeoutStartedProcess : ProcessManager<OrderProcess.State>, IStartedBy<OrderTimedOut>, IHandlesTimeout<OrderTimedOut>
    {
        public abstract ValueTask<Result> HandleAsync(OrderTimedOut message, IProcessContext context, CancellationToken ct);
    }

    internal abstract record StartOrder;

    internal abstract record OrderTimedOut;
}
