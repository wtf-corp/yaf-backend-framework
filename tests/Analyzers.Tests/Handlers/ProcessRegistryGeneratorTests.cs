using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using YAF.Analyzers.Handlers;
using YAF.Application;
using YAF.Application.Messaging;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Core.Results;
using YAF.Domain.Events;

namespace Analyzers.Tests.Handlers;

// 04 §9; plan 0032, T12, and the owner's decision of 2026-12-15 on the consumer name of a process manager.
public sealed class ProcessRegistryGeneratorTests
{
    private const string Usings = """
        using System.Threading;
        using System.Threading.Tasks;
        using YAF.Application;
        using YAF.Application.Messaging;
        using YAF.Application.Processes;
        using YAF.Core.Messaging;
        using YAF.Core.Results;

        """;

    // A process started by a domain event, continued by an integration event and woken by a timeout.
    private const string Messages = """
        public sealed record OrderPlaced(string OrderId) : YAF.Domain.Events.DomainEvent;
        [IntegrationEvent("billing.payment-received", 1)]
        public sealed record PaymentReceived(string OrderId) : IIntegrationEvent;
        [IntegrationEvent("billing.payment-refused", 1)]
        public sealed record PaymentRefused(string OrderId) : IIntegrationEvent;
        public sealed record PaymentTimedOut(string OrderId);

        """;

    private const string OrderProcess = """
        public sealed class OrderProcess : ProcessManager<OrderProcess.State>,
            IStartedBy<OrderPlaced>, IHandles<PaymentReceived>, IHandlesTimeout<PaymentTimedOut>
        {
            protected override void Correlate(ICorrelationBuilder c) => c.On<OrderPlaced>(e => e.OrderId).On<PaymentReceived>(e => e.OrderId);
            public ValueTask<Result> HandleAsync(OrderPlaced message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            public ValueTask<Result> HandleAsync(PaymentReceived message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            public ValueTask<Result> HandleAsync(PaymentTimedOut timeout, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            public sealed class State : ProcessState;
        }

        """;

    [Fact]
    public async Task ProcessManager_IsListedWithItsMessagesAndTimeouts()
    {
        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + OrderProcess);

        result.Diagnostics.Should().BeEmpty();
        var registration = Registry(result).ProcessManagers.Should().ContainSingle().Subject;
        registration.ProcessType.Should().Be(Type(result, "Probe.OrderProcess"));
        registration.StateType.Should().Be(Type(result, "Probe.OrderProcess+State"));
        registration.Name.Should().Be("process:Probe.OrderProcess");
        registration.StartMessageTypes.Should().Equal(Type(result, "Probe.OrderPlaced"));
        registration.MessageTypes.Should().BeEquivalentTo([Type(result, "Probe.OrderPlaced"), Type(result, "Probe.PaymentReceived")]);
        registration.TimeoutTypes.Should().Equal(Type(result, "Probe.PaymentTimedOut"));
    }

    [Fact]
    public async Task DomainEventMessage_GetsADomainEventHandlerAdapter()
    {
        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + OrderProcess);
        var registry = Registry(result);
        var (provider, router) = Provider(registry);
        var placed = (IDomainEvent)Activator.CreateInstance(Type(result, "Probe.OrderPlaced"), "o-1")!;

        registry.TryPublish(placed, new ProviderRunner(provider), TestContext.Current.CancellationToken, out var running).Should().BeTrue();
        (await running.ConfigureAwait(true)).IsSuccess.Should().BeTrue();

        router.Routed.Should().Equal((Type(result, "Probe.OrderProcess"), (object)placed));
        await provider.DisposeAsync().ConfigureAwait(true);
    }

    [Fact]
    public async Task IntegrationEventMessage_GetsAConsumerNamedAfterTheProcess()
    {
        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + OrderProcess);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        var registration = registry.IntegrationEventHandlers.Should().ContainSingle().Subject;
        registration.EventType.Should().Be(Type(result, "Probe.PaymentReceived"));
        registration.Consumer.Should().Be("process:Probe.OrderProcess");
        var services = new ServiceCollection();
        registry.Register(services);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == registration.HandlerType
            && descriptor.ImplementationType == registration.HandlerType && descriptor.Lifetime == ServiceLifetime.Scoped);
    }

    [Fact]
    public async Task ProcessManagerWithTwoIntegrationEvents_IsListedOncePerEventWithOneHandlerTypeAndOneConsumerName()
    {
        const string process = """
            public sealed class PaymentProcess : ProcessManager<PaymentProcess.State>, IStartedBy<PaymentReceived>, IHandles<PaymentRefused>
            {
                protected override void Correlate(ICorrelationBuilder c) => c.On<PaymentReceived>(e => e.OrderId).On<PaymentRefused>(e => e.OrderId);
                public ValueTask<Result> HandleAsync(PaymentReceived message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                public ValueTask<Result> HandleAsync(PaymentRefused message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                public sealed class State : ProcessState;
            }
            """;

        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + process);

        result.Diagnostics.Should().BeEmpty();
        var handlers = Registry(result).IntegrationEventHandlers;
        handlers.Select(registration => registration.EventType).Should().BeEquivalentTo(
            [Type(result, "Probe.PaymentReceived"), Type(result, "Probe.PaymentRefused")]);
        handlers.Select(registration => registration.HandlerType).Distinct().Should().ContainSingle();
        handlers.Select(registration => registration.Consumer).Distinct().Should().Equal("process:Probe.PaymentProcess");
    }

    [Fact]
    public async Task Adapter_CallsTheRouter()
    {
        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + OrderProcess);
        var registry = Registry(result);
        var (provider, router) = Provider(registry);
        var registration = registry.IntegrationEventHandlers.Single();
        var received = Activator.CreateInstance(Type(result, "Probe.PaymentReceived"), "o-1")!;
        var context = new MessageContext(MessageId.New(), "billing.payment-received", registration.Consumer, 1, DateTimeOffset.UnixEpoch, null);

        await using (var scope = provider.CreateAsyncScope())
        {
            (await registration.InvokeAsync(scope.ServiceProvider, received, context, TestContext.Current.CancellationToken).ConfigureAwait(true))
                .IsSuccess.Should().BeTrue();
        }

        router.Routed.Should().Equal((Type(result, "Probe.OrderProcess"), received));
        registration.HandlerType.IsNotPublic.Should().BeTrue();
        registration.HandlerType.IsSealed.Should().BeTrue();
        registration.HandlerType.GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Select(parameter => parameter.ParameterType).Should().Equal(typeof(IProcessRouter));
        await provider.DisposeAsync().ConfigureAwait(true);
    }

    [Fact]
    public async Task HandWrittenHandlerOfTheSameEvent_StaysListed()
    {
        const string handlers = """
            internal sealed class NotifyWarehouse : IDomainEventHandler<OrderPlaced>
            {
                public ValueTask<Result> HandleAsync(OrderPlaced domainEvent, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            [Consumer("orders.record-payment")]
            internal sealed class RecordPayment : IIntegrationEventHandler<PaymentReceived>
            {
                public ValueTask<Result> HandleAsync(PaymentReceived e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + OrderProcess + handlers);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.IntegrationEventHandlers.Select(registration => registration.Consumer).Should().BeEquivalentTo(
            ["orders.record-payment", "process:Probe.OrderProcess"]);
        var services = new ServiceCollection();
        registry.Register(services);
        var domainHandlers = services.Where(descriptor => descriptor.ServiceType == typeof(IDomainEventHandler<>).MakeGenericType(Type(result, "Probe.OrderPlaced")))
            .Select(descriptor => descriptor.ImplementationType).ToList();
        domainHandlers.Should().HaveCount(2).And.Contain(Type(result, "Probe.NotifyWarehouse"));
    }

    [Fact]
    public async Task ConsumerName_IsTheNamespaceQualifiedTypeName()
    {
        using var result = await RunAsync(Usings + "namespace Shop.Orders.Processes;\n" + Messages + OrderProcess);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.ProcessManagers.Should().ContainSingle().Which.Name.Should().Be("process:Shop.Orders.Processes.OrderProcess");
        registry.IntegrationEventHandlers.Should().ContainSingle().Which.Consumer.Should().Be("process:Shop.Orders.Processes.OrderProcess");
    }

    [Fact]
    public async Task ProcessManagerWithConsumerAttribute_GetsThatNameInstead()
    {
        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + "[Consumer(\"orders.order-process\")]\n" + OrderProcess);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.ProcessManagers.Should().ContainSingle().Which.Name.Should().Be("orders.order-process");
        registry.IntegrationEventHandlers.Should().ContainSingle().Which.Consumer.Should().Be("orders.order-process");
    }

    [Fact]
    public async Task TwoProcessManagersWithOneSimpleName_GetTwoConsumerNames()
    {
        using var result = await RunAsync(Usings + "namespace Probe\n{\n" + Messages + "}\nnamespace Probe.Retail\n{\n" + OrderProcess
            + "}\nnamespace Probe.Wholesale\n{\n" + OrderProcess + "}\n");

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.ProcessManagers.Select(registration => registration.Name).Should().BeEquivalentTo(
            ["process:Probe.Retail.OrderProcess", "process:Probe.Wholesale.OrderProcess"]);
        registry.IntegrationEventHandlers.Select(registration => (registration.Consumer, registration.HandlerType)).Distinct().Should().HaveCount(2);
        registry.IntegrationEventHandlers.Select(registration => registration.HandlerType).Distinct().Should().HaveCount(2);
    }

    [Fact]
    public async Task ProcessManagerTheRegistryCannotName_FailsTheRegistrationNamingIt()
    {
        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + "public static class Hidden\n{\n"
            + OrderProcess.Replace("public sealed class OrderProcess", "private sealed class OrderProcess", StringComparison.Ordinal) + "}\n");

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.ProcessManagers.Should().BeEmpty();
        registry.Invoking(r => r.Register(new ServiceCollection())).Should().Throw<InvalidOperationException>().WithMessage("*Probe.Hidden.OrderProcess*");
    }

    // #1782 F2: a message the registry cannot name, and one both started on and handled, fail Register naming the process manager and the
    // message instead of failing the build inside the generated code.
    [Fact]
    public async Task MessageTypeTheRegistryCannotName_IsRefusedNamingTheProcessManager()
    {
        const string process = """
            internal sealed class TickProcess : ProcessManager<TickProcess.State>, IStartedBy<OrderPlaced>, IHandles<TickProcess.Tick>
            {
                protected override void Correlate(ICorrelationBuilder c) => c.On<OrderPlaced>(e => e.OrderId).On<Tick>(e => e.OrderId);
                public ValueTask<Result> HandleAsync(OrderPlaced message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                ValueTask<Result> IHandles<Tick>.HandleAsync(Tick message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                private sealed record Tick(string OrderId) : YAF.Domain.Events.DomainEvent;
                public sealed class State : ProcessState;
            }
            """;

        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + process);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.ProcessManagers.Should().BeEmpty();
        registry.Invoking(r => r.Register(new ServiceCollection())).Should().Throw<InvalidOperationException>()
            .WithMessage("*Probe.TickProcess.Tick of Probe.TickProcess*");
    }

    [Fact]
    public async Task MessageBothStartedAndHandled_IsRefusedNamingTheProcessManager()
    {
        const string process = """
            public sealed class TwiceProcess : ProcessManager<TwiceProcess.State>, IStartedBy<OrderPlaced>, IHandles<OrderPlaced>
            {
                protected override void Correlate(ICorrelationBuilder c) => c.On<OrderPlaced>(e => e.OrderId);
                public ValueTask<Result> HandleAsync(OrderPlaced message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                public sealed class State : ProcessState;
            }
            """;

        using var result = await RunAsync(Usings + "namespace Probe;\n" + Messages + process);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.ProcessManagers.Should().BeEmpty();
        registry.Invoking(r => r.Register(new ServiceCollection())).Should().Throw<InvalidOperationException>()
            .WithMessage("*Probe.OrderPlaced of Probe.TwiceProcess*");
    }

    private static Task<HarnessResult> RunAsync(string source) => GeneratorHarness.RunAsync(source, [new HandlerRegistryGenerator()]);

    private static Type Type(HarnessResult result, string name) => result.Assembly!.GetType(name, throwOnError: true)!;

    private static IHandlerRegistry Registry(HarnessResult result)
    {
        var attribute = result.Assembly!.GetCustomAttribute<YafHandlersAttribute>();
        attribute.Should().NotBeNull("the generator emits [assembly: YafHandlers(...)]");
        return (IHandlerRegistry)Activator.CreateInstance(attribute!.Registry)!;
    }

    private static (ServiceProvider Provider, RecordingRouter Router) Provider(IHandlerRegistry registry)
    {
        var router = new RecordingRouter();
        var services = new ServiceCollection().AddSingleton<IProcessRouter>(router);
        registry.Register(services);
        return (services.BuildServiceProvider(), router);
    }

    // Records what the generated adapters hand to the router.
    private sealed class RecordingRouter : IProcessRouter
    {
        public List<(Type Process, object Message)> Routed { get; } = [];

        public ValueTask<Result> RouteAsync<TProcess, TMessage>(TMessage message, CancellationToken ct)
            where TProcess : class
            where TMessage : notnull
        {
            Routed.Add((typeof(TProcess), message));
            return ValueTask.FromResult(Result.Success());
        }
    }

    // Publishes a domain event to the handlers the registry registered, resolved from the provider.
    private sealed class ProviderRunner(IServiceProvider provider) : IRequestRunner
    {
        public ValueTask<TResult> SendAsync<TRequest, TResult>(TRequest request, CancellationToken ct)
            where TRequest : IRequest<TResult> => throw new NotSupportedException();

        public IAsyncEnumerable<TItem> StreamAsync<TQuery, TItem>(TQuery query, CancellationToken ct)
            where TQuery : IStreamQuery<TItem> => throw new NotSupportedException();

        public async ValueTask<Result> PublishAsync<TEvent>(TEvent domainEvent, CancellationToken ct)
            where TEvent : IDomainEvent
        {
            var scope = provider.CreateAsyncScope();
            await using var disposal = scope.ConfigureAwait(false);
            foreach (var handler in scope.ServiceProvider.GetServices<IDomainEventHandler<TEvent>>())
            {
                var result = await handler.HandleAsync(domainEvent, ct).ConfigureAwait(false);
                if (result.IsFailure)
                {
                    return result;
                }
            }

            return Result.Success();
        }
    }
}
