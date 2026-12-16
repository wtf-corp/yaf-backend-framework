using Infrastructure.Tests.Jobs.Fixtures;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Jobs;
using YAF.Application.Messaging;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Core.Messaging;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 06 §4, 07 §1 and §3; plan 0032, T69: the name of a consumer, job or cron job and the prefix of its system actor fit the actor columns.
public sealed class NameBoundTests : IDisposable
{
    private const int ActorColumnLength = 200;
    private const string Name63 = "tests.name-at-the-bound-of-the-actor-columns-of-audit-and-event";
    private const string Name189 = Name63 + Name63 + Name63;

    private readonly TestClock _clock = new();
    private IHost? _host;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task JobNameOf189Characters_Starts()
    {
        var start = () => StartAsync(services => services.AddSingleton(SampleJobs.Listed(new JobAtTheBound())));

        await start.Should().NotThrowAsync();
    }

    [Fact]
    public async Task JobNameOf190Characters_FailsTheStartNamingTheType()
    {
        var start = () => StartAsync(services => services.AddSingleton(SampleJobs.Listed(new JobOverTheBound())));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain(nameof(JobOverTheBound)).And.Contain("190").And.Contain("189").And.Contain("[Job(name)]");
    }

    [Fact]
    public async Task CronJobNameOf188Characters_Starts()
    {
        var start = () => StartAsync(services => services.AddSingleton(CronJob(188)));

        await start.Should().NotThrowAsync();
    }

    [Fact]
    public async Task CronJobNameOf189Characters_FailsTheStart()
    {
        var start = () => StartAsync(services => services.AddSingleton(CronJob(189)));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain(nameof(ListedCronJob)).And.Contain("189").And.Contain("188").And.Contain("[CronJob(name)]");
    }

    [Fact]
    public async Task ConsumerNameOf184Characters_Starts()
    {
        var start = () => StartAsync(services => MessagingRegistration.Add(services).AddHandler(Handler(184)));

        await start.Should().NotThrowAsync();
    }

    // AddHandlersFrom fills the registry while the host is built, so this failure stops the start.
    [Fact]
    public async Task ConsumerNameOf185Characters_FailsTheStartNamingTheHandler()
    {
        var start = () => StartAsync(services => MessagingRegistration.Add(services).AddHandler(Handler(185)));

        (await start.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should()
            .Contain(nameof(ListedEventHandler)).And.Contain("185").And.Contain("184").And.Contain("[Consumer(name)]");
    }

    [Fact]
    public void EachBound_IsTheActorColumnLessItsPrefix()
    {
        var bounds = (JobRegistry.MaxNameLength, CronRegistry.MaxNameLength, IntegrationEventRegistry.MaxConsumerNameLength);

        bounds.Should().Be((
            ActorColumnLength - "system:job:".Length,
            ActorColumnLength - "system:cron:".Length,
            ActorColumnLength - "system:consumer:".Length));
    }

    private static CronJobRegistration CronJob(int length) => CronJobRegistration.Create<ListedCronJob>(new string('a', length), "0 * * * *");

    private static IntegrationEventHandlerRegistration Handler(int length) =>
        IntegrationEventHandlerRegistration.Create<NameChecked, ListedEventHandler>(new string('a', length));

    // A host with AddYafMessaging and AddYafJobs, whose own cron job yaf.jobs.purge passes the same check.
    private async Task StartAsync(Action<IServiceCollection> register)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"registrations"),
            KeyValuePair.Create("Messaging:Transport", (string?)CapturingTransport.Key),
        ]);
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider)
            .AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddSingleton<IJobStore>(new InMemoryJobStore(_clock.TimeProvider))
            .AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(_clock.TimeProvider))
            .AddSingleton<FakeUnitOfWork>().AddSingleton(provider => new InMemoryInboxStore(provider.GetRequiredService<FakeUnitOfWork>()))
            .AddSingleton<IInboxStore>(provider => provider.GetRequiredService<InMemoryInboxStore>())
            .AddScoped(provider => provider.GetRequiredService<InMemoryInboxStore>().DeadLettersOf(provider))
            .AddYafApplication(_ => { });
        builder.Services.AddKeyedSingleton<IMessageTransport>(CapturingTransport.Key, new CapturingTransport());
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration()).AddYafJobs(_ => { });
        register(builder.Services);
        _host = builder.Build();
        await _host.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        await _host.StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    [Job(Name189)]
    private sealed record JobAtTheBound : IJob;

    [Job(Name189 + "x")]
    private sealed record JobOverTheBound : IJob;

    [IntegrationEvent("conference.catalog.name-bound", 1)]
    private abstract record NameChecked : IIntegrationEvent;

    // Abstract, so that the generated registry of this assembly does not list them, and the analyzers do not ask for an instance; no test here runs one.
    private abstract class ListedCronJob : ICronJob
    {
        public abstract ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct);
    }

    private abstract class ListedEventHandler : IIntegrationEventHandler<NameChecked>
    {
        public abstract ValueTask<Result> HandleAsync(NameChecked e, MessageContext context, CancellationToken ct);
    }
}
