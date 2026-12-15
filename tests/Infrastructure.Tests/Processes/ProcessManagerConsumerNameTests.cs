using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Messaging;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Processes;

// 04 §9, 06 §4; plan 0032, T12: the generated adapter of a process manager is one handler type under one consumer name, which the registry
// of the integration event handlers accepts for both of its events.
public sealed class ProcessManagerConsumerNameTests
{
    [Fact]
    public async Task HostWithAProcessManagerOfTwoIntegrationEvents_Starts()
    {
        var router = new RecordingProcessRouter();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"registrations"),
            KeyValuePair.Create("Messaging:Transport", (string?)CapturingTransport.Key),
        ]);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton<FakeUnitOfWork>().AddSingleton(provider => new InMemoryInboxStore(provider.GetRequiredService<FakeUnitOfWork>()))
            .AddSingleton<IInboxStore>(provider => provider.GetRequiredService<InMemoryInboxStore>())
            .AddScoped(provider => provider.GetRequiredService<InMemoryInboxStore>().DeadLettersOf(provider))
            .AddSingleton<IProcessRouter>(router);
        builder.Services.AddKeyedSingleton<IMessageTransport>(CapturingTransport.Key, new CapturingTransport());
        builder.AddYafMessaging(messaging => messaging.AddHandlersFrom<ProcessManagerConsumerNameTests>().UseTransportFromConfiguration());
        using var host = builder.Build();

        await host.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        var handlers = host.Services.GetRequiredService<IntegrationEventRegistry>().Handlers
            .Where(registration => registration.Consumer == "process:Infrastructure.Tests.Processes.TicketProcess").ToList();
        handlers.Select(registration => registration.EventType).Should().BeEquivalentTo([typeof(TicketIssuedV1), typeof(TicketVoidedV1)]);
        handlers.Select(registration => registration.HandlerType).Distinct().Should().ContainSingle();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await RouteAsync(scope.ServiceProvider, handlers, new TicketIssuedV1("t-1")).ConfigureAwait(true);
            await RouteAsync(scope.ServiceProvider, handlers, new TicketVoidedV1("t-1")).ConfigureAwait(true);
        }

        router.Routed.Should().Equal(typeof(TicketProcess), typeof(TicketProcess));
        await host.StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    private static async Task RouteAsync(IServiceProvider scope, List<IntegrationEventHandlerRegistration> handlers, IIntegrationEvent message)
    {
        var registration = handlers.Single(handler => handler.EventType == message.GetType());
        var context = new MessageContext(MessageId.New(), "ticket", registration.Consumer, 1, DateTimeOffset.UnixEpoch, null);
        (await registration.InvokeAsync(scope, message, context, TestContext.Current.CancellationToken).ConfigureAwait(false)).IsSuccess.Should().BeTrue();
    }

    // Records the process manager each adapter call is routed to.
    private sealed class RecordingProcessRouter : IProcessRouter
    {
        public List<Type> Routed { get; } = [];

        public ValueTask<Result> RouteAsync<TProcess, TMessage>(TMessage message, CancellationToken ct)
            where TProcess : class
            where TMessage : notnull
        {
            Routed.Add(typeof(TProcess));
            return ValueTask.FromResult(Result.Success());
        }
    }
}

[IntegrationEvent("conference.catalog.ticket-issued", 1)]
internal sealed record TicketIssuedV1(string Ticket) : IIntegrationEvent;

[IntegrationEvent("conference.catalog.ticket-voided", 1)]
internal sealed record TicketVoidedV1(string Ticket) : IIntegrationEvent;

// A process manager of two integration events, which the generator finds in this assembly.
internal sealed class TicketProcess : ProcessManager<TicketProcess.State>, IStartedBy<TicketIssuedV1>, IHandles<TicketVoidedV1>
{
    public ValueTask<Result> HandleAsync(TicketIssuedV1 message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());

    public ValueTask<Result> HandleAsync(TicketVoidedV1 message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());

    protected override void Correlate(ICorrelationBuilder c) => c.On<TicketIssuedV1>(e => e.Ticket).On<TicketVoidedV1>(e => e.Ticket);

    internal sealed class State : ProcessState;
}
