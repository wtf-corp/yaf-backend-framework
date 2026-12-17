using Infrastructure.Tests.Jobs.Fixtures;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.Security;
using YAF.Application.UnitOfWork;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §3 (startup validation), §5 item 3; 10 §1 (fail at startup; rule 6, reload); ADR-0017 decision 6; plan 0032, T30. Every configured name
// has a cron job, every cron job has a schedule or is disabled, every expression parses; a reload that breaks the first or the last is
// rejected and the previous schedule stays.
public sealed class CronStartupCheckTests : IDisposable
{
    private const string EveryMinute = "tests.every-minute";
    private const string Unscheduled = "tests.unscheduled";
    private const string Unknown = "tests.unknown";
    private const string Hourly = "0 0 * * * *";

    private static readonly DateTimeOffset s_nine = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private readonly TestClock _clock = new(s_nine.AddSeconds(70));
    private readonly InMemoryCronOccurrenceStore _store;
    private IHost? _host;

    public CronStartupCheckTests() => _store = new InMemoryCronOccurrenceStore(_clock.TimeProvider);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task ConfiguredNameWithoutAJob_FailsTheStart()
    {
        var start = () => StartAsync([new($"Cron:Jobs:{Unknown}", Hourly)], Job(EveryMinute, "* * * * *"));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain($"Cron:Jobs:{Unknown}");
    }

    [Fact]
    public async Task JobWithoutConfigurationOrDefault_Fails()
    {
        var start = () => StartAsync([], Job(Unscheduled, null));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().Contain($"Cron:Jobs:{Unscheduled}");
    }

    [Fact]
    public async Task ExpressionThatDoesNotParse_FailsNamingItsKey()
    {
        var start = () => StartAsync([new($"Cron:Jobs:{EveryMinute}:Schedule", "every minute")], Job(EveryMinute, "* * * * *"));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain($"Cron:Jobs:{EveryMinute}").And.NotContain("every minute");
    }

    [Fact]
    public async Task DefaultScheduleThatDoesNotParse_FailsNamingTheJob()
    {
        var start = () => StartAsync([], Job(EveryMinute, "every minute"));

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain(EveryMinute).And.NotContain("every minute");
    }

    // The binder's message quotes the value; the section's validation names the key once, and the cron check adds nothing (review of #1802).
    [Fact]
    public async Task ValueThatDoesNotConvert_FailsOnceWithoutTheValue()
    {
        var start = () => StartAsync([new("Cron:TickInterval", "soonish")], Job(EveryMinute, "* * * * *"));

        var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Failures.Should().ContainSingle().Which.Should().Contain("Cron:TickInterval");
        failure.Message.Should().NotContain("soonish");
    }

    [Fact]
    public async Task DisabledJobWithoutASchedule_Passes()
    {
        await StartAsync([new($"Cron:Jobs:{Unscheduled}:Enabled", "false")], Job(Unscheduled, null));

        Monitor().CurrentValue.Jobs[Unscheduled].Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task ValidConfiguration_Passes()
    {
        await StartAsync([new($"Cron:Jobs:{Unscheduled}", Hourly)], Job(Unscheduled, null), Job(EveryMinute, "* * * * *"));

        Monitor().CurrentValue.Jobs[Unscheduled].Schedule.Should().Be(Hourly);
    }

    [Fact]
    public async Task MigratorHost_IsNotChecked()
    {
        await StartAsync(
            [new($"Cron:Jobs:{Unknown}", Hourly), new($"Cron:Jobs:{EveryMinute}", "every minute")],
            jobs => Array.ForEach([Job(EveryMinute, "* * * * *"), Job(Unscheduled, null)], JobsRegistration.Cron(jobs.Services).Add),
            migrator: true);
    }

    [Fact]
    public async Task ReloadWithAnUnknownNameOrAnExpressionThatDoesNotParse_IsRejectedAndThePreviousScheduleStays()
    {
        await StartAsync([new($"Cron:Jobs:{EveryMinute}", Hourly)], Job(EveryMinute, "* * * * *"));
        var configuration = (IConfigurationRoot)_host!.Services.GetRequiredService<IConfiguration>();

        configuration[$"Cron:Jobs:{EveryMinute}"] = "30 0 * * * *";
        configuration[$"Cron:Jobs:{Unknown}"] = Hourly;
        configuration.Reload();
        var afterUnknownName = Monitor().CurrentValue;
        configuration[$"Cron:Jobs:{Unknown}"] = null;
        configuration[$"Cron:Jobs:{EveryMinute}"] = "every minute";
        configuration.Reload();
        var afterBadExpression = Monitor().CurrentValue;

        afterUnknownName.Jobs.Keys.Should().Equal(EveryMinute);
        afterUnknownName.Jobs[EveryMinute].Schedule.Should().Be(Hourly);
        afterBadExpression.Jobs[EveryMinute].Schedule.Should().Be(Hourly);
    }

    // A reload that leaves a cron job with neither a schedule nor Enabled: false is refused, as the start refuses it (owner's decision of
    // 2026-12-16 on #1721; plan 0034, T22).
    [Fact]
    public async Task ReloadThatRemovesTheOnlySchedule_IsRejectedAndThePreviousScheduleStays()
    {
        await StartAsync([new($"Cron:Jobs:{Unscheduled}", Hourly)], Job(Unscheduled, null));
        var configuration = (IConfigurationRoot)_host!.Services.GetRequiredService<IConfiguration>();

        configuration[$"Cron:Jobs:{Unscheduled}"] = null;
        configuration.Reload();
        var afterReload = Monitor().CurrentValue;
        var reloaded = () => _host.Services.GetRequiredService<IOptionsFactory<CronOptions>>().Create(Options.DefaultName);

        afterReload.Jobs[Unscheduled].Schedule.Should().Be(Hourly);
        reloaded.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain($"Cron:Jobs:{Unscheduled}");
    }

    // The seam of a package's own cron job (T55, T56): a CronJobRegistration service, triggered beside the cron job the builder's registry
    // lists, which AddHandlersFrom fills from the assemblies.
    [Fact]
    public async Task CronJobRegistrationInTheContainer_IsTriggeredBesideTheAssemblys()
    {
        const string FromContainer = "tests.from-container";
        _store.Record(EveryMinute, s_nine, "triggered", s_nine);
        _store.Record(FromContainer, s_nine, "triggered", s_nine);

        await StartAsync(
            [],
            jobs =>
            {
                jobs.Services.AddSingleton(Job(FromContainer, "* * * * *"));
                JobsRegistration.Cron(jobs.Services).Add(Job(EveryMinute, "* * * * *"));
            });
        await _store.UntilAsync(store => store.Jobs.Count == 2, Ct);

        _store.Jobs.Select(job => job.Name).Should().BeEquivalentTo(EveryMinute, FromContainer);
    }

    [Fact]
    public async Task CronJobRegistrationInTheContainerWithTheNameOfAnother_FailsTheStart()
    {
        var start = () => StartAsync(
            [],
            jobs =>
            {
                jobs.Services.AddSingleton(CronJobRegistration.Create<OtherCronJob>(EveryMinute, "* * * * *"));
                JobsRegistration.Cron(jobs.Services).Add(Job(EveryMinute, "* * * * *"));
            });

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain(EveryMinute).And.Contain(nameof(OtherCronJob));
    }

    // A host whose only cron job is a CronJobRegistration service still needs the occurrence store (review of #1802).
    [Fact]
    public async Task OnlyCronJobRegistrationInTheContainerAndNoOccurrenceStore_FailsTheStartNamingUseJobs()
    {
        var start = () => StartAsync([], jobs => jobs.Services.AddSingleton(Job(EveryMinute, "* * * * *")), withOccurrenceStore: false);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain(nameof(ICronOccurrenceStore)).And.Contain("UseJobs");
    }

    private static CronJobRegistration Job(string name, string? defaultSchedule) => CronJobRegistration.Create<ListedCronJob>(name, defaultSchedule);

    private IOptionsMonitor<CronOptions> Monitor() => _host!.Services.GetRequiredService<IOptionsMonitor<CronOptions>>();

    private Task StartAsync(KeyValuePair<string, string?>[] settings, params CronJobRegistration[] cronJobs) =>
        StartAsync(settings, jobs => Array.ForEach(cronJobs, JobsRegistration.Cron(jobs.Services).Add));

    // A host with AddYafApplication and AddYafJobs, the test's clock, a job store and, unless told otherwise, the occurrence store; a
    // migrator when asked.
    private async Task StartAsync(
        KeyValuePair<string, string?>[] settings, Action<YafJobsBuilder> configure, bool migrator = false, bool withOccurrenceStore = true)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(new NoEvents())
            .AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton<IJobStore>(new InMemoryJobStore(_clock.TimeProvider))
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        if (withOccurrenceStore)
        {
            builder.Services.AddSingleton<ICronOccurrenceStore>(_store);
        }

        builder.AddYafJobs(configure);
        if (migrator)
        {
            builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));
        }

        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    private sealed class NoEvents : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent)
        {
        }
    }

    // Abstract, so that the generated registry of this assembly does not list it; no test here runs a cron job.
    private abstract class ListedCronJob : ICronJob
    {
        public abstract ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct);
    }

    private abstract class OtherCronJob : ListedCronJob;
}
