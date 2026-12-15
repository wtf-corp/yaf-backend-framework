using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;

namespace Infrastructure.Tests.Jobs;

// 10 §1 rule 6, §2 (rows Jobs, Cron); 07 §1.1, §3; plan 0032, T13 and Q4.
public sealed class JobsOptionsTests
{
    private const string Zone = "Europe/Berlin";
    private const string UnknownZone = "Mars/Olympus_Mons";

    [Fact]
    public void Defaults_AreThoseOfTheSpecification()
    {
        var jobs = new JobsOptions();
        var cron = new CronOptions();

        (jobs.PollInterval, jobs.BatchSize, jobs.ClaimDuration).Should().Be((TimeSpan.FromSeconds(2), 20, TimeSpan.FromMinutes(1)));
        (jobs.MaxAttempts, jobs.Retention, jobs.LagThreshold).Should().Be((10, TimeSpan.FromDays(3), TimeSpan.FromMinutes(1)));
        new JobQueueOptions().MaxConcurrency.Should().Be(4);
        (cron.TimeZone, cron.TickInterval, cron.CatchUpWindow).Should().Be(("UTC", TimeSpan.FromSeconds(30), TimeSpan.FromHours(1)));
        cron.Jobs.Should().BeEmpty();
        (new CronJobOptions().Schedule, new CronJobOptions().Enabled).Should().Be((null, true));
        new JobsOptionsValidator().Validate(Options.DefaultName, jobs).Succeeded.Should().BeTrue();
        new CronOptionsValidator().Validate(Options.DefaultName, cron).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Queues_AlwaysHoldDefaultCronAndMaintenance()
    {
        using var provider = Provider(("Jobs:Queues:reports:MaxConcurrency", "2"), ("Jobs:Queues:cron:MaxConcurrency", "1"));

        var queues = provider.GetRequiredService<IOptions<JobsOptions>>().Value.Queues;

        queues.Keys.Should().BeEquivalentTo("default", "cron", "maintenance", "reports");
        queues.ToDictionary(queue => queue.Key, queue => queue.Value.MaxConcurrency).Should().Equal(
            new Dictionary<string, int> { ["default"] = 4, ["cron"] = 1, ["maintenance"] = 4, ["reports"] = 2 });
    }

    [Fact]
    public void MaxConcurrency_BelowOne_FailsValidation()
    {
        var options = new JobsOptions();
        options.Queues["maintenance"].MaxConcurrency = 0;

        var result = new JobsOptionsValidator().Validate(Options.DefaultName, options);

        result.Failures.Should().ContainSingle().Which.Should().Contain("Jobs:Queues:maintenance:MaxConcurrency");
    }

    [Fact]
    public void Cron_BindsAJobGivenAsAStringOrAsASection()
    {
        using var provider = Provider(
            ("Cron:Jobs:yaf.jobs.purge", "0 0 3 * * *"),
            ("Cron:Jobs:catalog.close-finished-sessions:Schedule", "0 */15 * * * *"),
            ("Cron:Jobs:catalog.close-finished-sessions:Enabled", "false"),
            ("Cron:Jobs:yaf.audit.verify:Enabled", "false"));

        var jobs = provider.GetRequiredService<IOptions<CronOptions>>().Value.Jobs;

        jobs.ToDictionary(job => job.Key, job => (job.Value.Schedule, job.Value.Enabled)).Should().Equal(
            new Dictionary<string, (string?, bool)>
            {
                ["yaf.jobs.purge"] = ("0 0 3 * * *", true),
                ["catalog.close-finished-sessions"] = ("0 */15 * * * *", false),
                ["yaf.audit.verify"] = (null, false),
            });
    }

    // A string committed in appsettings.json and keys of a later provider merge into one section; the keys apply over the string (review of
    // #1765, F1).
    [Fact]
    public void Cron_AJobGivenAsAStringAndAsASection_TakesTheSectionsKeys()
    {
        using var provider = Provider(
            ("Cron:Jobs:yaf.retention.purge", "0 0 3 * * *"),
            ("Cron:Jobs:yaf.retention.purge:Enabled", "false"),
            ("Cron:Jobs:yaf.jobs.purge", "0 0 3 * * *"),
            ("Cron:Jobs:yaf.jobs.purge:Schedule", "0 15 3 * * *"));

        var jobs = provider.GetRequiredService<IOptions<CronOptions>>().Value.Jobs;

        jobs.ToDictionary(job => job.Key, job => (job.Value.Schedule, job.Value.Enabled)).Should().Equal(
            new Dictionary<string, (string?, bool)>
            {
                ["yaf.retention.purge"] = ("0 0 3 * * *", false),
                ["yaf.jobs.purge"] = ("0 15 3 * * *", true),
            });
    }

    [Fact]
    public void Cron_UnknownTimeZone_FailsValidation()
    {
        var result = new CronOptionsValidator().Validate(Options.DefaultName, new CronOptions { TimeZone = UnknownZone });

        result.Failures.Should().ContainSingle().Which.Should().Contain("Cron:TimeZone").And.NotContain(UnknownZone);
        new CronOptionsValidator().Validate(Options.DefaultName, new CronOptions { TimeZone = Zone }).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void CatchUpWindow_BelowTheTick_FailsValidation()
    {
        using var provider = Provider(("Cron:TickInterval", "00:01:00"), ("Cron:CatchUpWindow", "00:00:30"));

        var read = () => provider.GetRequiredService<IOptions<CronOptions>>().Value;

        read.Should().ThrowExactly<OptionsValidationException>().Which.Failures.Should().ContainSingle().Which.Should().StartWith("Cron:CatchUpWindow");
    }

    [Fact]
    public void Cron_IsRegisteredReloadableAndJobsIsNot()
    {
        var services = new ServiceCollection();

        JobsOptionsRegistration.Add(services);
        JobsOptionsRegistration.Add(services);

        services.Select(descriptor => descriptor.ImplementationInstance).OfType<YafOptionsSection>()
            .Select(section => (section.OptionsType, section.Section, section.Reloadable))
            .Should().Equal((typeof(JobsOptions), "Jobs", false), (typeof(CronOptions), "Cron", true));
        services.Count(descriptor => descriptor.ServiceType == typeof(IValidateOptions<CronOptions>)).Should().Be(2, "the generated validator and the cross-field check, once each");
    }

    [Fact]
    public async Task InvalidReloadOfCron_KeepsTheLastValidValue()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection([new KeyValuePair<string, string?>("Cron:TimeZone", Zone)]);
        JobsOptionsRegistration.Add(builder.Services);
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        var monitor = host.Services.GetRequiredService<IOptionsMonitor<CronOptions>>();
        var configuration = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();

        configuration["Cron:TimeZone"] = UnknownZone;
        configuration.Reload();
        var afterInvalid = monitor.CurrentValue.TimeZone;
        configuration["Cron:TimeZone"] = "UTC";
        configuration.Reload();

        afterInvalid.Should().Be(Zone);
        monitor.CurrentValue.TimeZone.Should().Be("UTC");
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static ServiceProvider Provider(params (string Key, string Value)[] settings)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value))).Build());
        JobsOptionsRegistration.Add(services);
        return services.BuildServiceProvider();
    }
}
