using System.Collections.Concurrent;
using System.Globalization;
using IntegrationTestApp;
using IntegrationTestApp.Jobs;
using IntegrationTestApp.Notes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Persistence.EfCore.Jobs;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests.Jobs;

// The acceptance of cron on running hosts (07 §3, §5 item 3; plan 0032, T62). SweepNotes occurs every 15 minutes here. The clock stands still
// unless a test moves it, so a trigger ticks once at its start and once for each move of at least Cron:TickInterval. The tests wait for what
// the triggers ask of their store before they move the clock or assert that nothing more ran. Each test starts a factory of its own.
[Trait("Category", "Docker")]
public sealed class CronAcceptanceTests
{
    private const string EveryQuarter = "*/15 * * * *";

    // A limit for waits that end at a signal; reached only when a test fails.
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // No trigger records the occurrence before all three have found it due, so the hosts compete for it in every run.
    [Fact]
    public async Task ThreeHosts_OneOccurrence_OneJob()
    {
        using var app = await StartAsync(competing: 3).ConfigureAwait(true);
        using var second = OtherHostOf(app);
        using var third = OtherHostOf(app);
        WebApplicationFactory<Program>[] hosts = [app, second, third];
        var runners = hosts.Select(host => JobsOperations.For(host.Services)).ToList();
        await app.Triggers.LookedAsync(times: 3).ConfigureAwait(true);

        var occurrence = app.Clock.Now.AddMinutes(15);
        app.Clock.SetNow(occurrence);
        await app.Triggers.TriedAsync(times: 3).ConfigureAwait(true);
        await Task.WhenAll(runners.Select(jobs => jobs.RunDueAsync(Ct))).WaitAsync(s_limit, Ct).ConfigureAwait(true);

        hosts.SelectMany(Sweeps).Select(sweep => sweep.ScheduledFor).Should().Equal(occurrence);
        app.Triggers.Won.Should().BeEquivalentTo([true, false, false]);
    }

    // The app runs the occurrence of 00:15 and stops, which disposes its services; another host starts at 02:20. That host's second look shows
    // that its first tick has ended.
    [Fact]
    public async Task MissedOccurrences_CollapseToTheLatest()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var midnight = app.Clock.Now;
        await app.Triggers.LookedAsync(times: 1).ConfigureAwait(true);
        app.Clock.SetNow(midnight.AddMinutes(15));
        await app.Triggers.TriedAsync(times: 1).ConfigureAwait(true);
        await app.Jobs.RunDueAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);
        var beforeTheStop = Sweeps(app).ToList();
        await app.Services.GetRequiredService<IHost>().StopAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);

        app.Clock.SetNow(midnight.AddMinutes(140));
        using var other = OtherHostOf(app);
        var jobs = JobsOperations.For(other.Services);
        await app.Triggers.LookedAsync(times: 3).ConfigureAwait(true);
        app.Clock.Advance(other.Services.GetRequiredService<IOptions<CronOptions>>().Value.TickInterval);
        await app.Triggers.LookedAsync(times: 4).ConfigureAwait(true);
        await jobs.RunDueAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);

        beforeTheStop.Select(sweep => sweep.ScheduledFor).Should().Equal(midnight.AddMinutes(15));
        Sweeps(other).Select(sweep => sweep.ScheduledFor).Should().Equal(midnight.AddMinutes(135));
        app.Triggers.Skipped.Select(skipped => (skipped - midnight).TotalMinutes).Should().Equal(30, 45, 60, 75, 90, 105, 120);
    }

    // The app itself has started with a valid configuration; the other host differs from it in one entry.
    [Theory]
    [InlineData("testapp.unknown", EveryQuarter, "no cron job has this name")]
    [InlineData(SweepNotes.Name, "every quarter", "the schedule does not parse")]
    public async Task InvalidConfiguration_FailsTheStart(string job, string schedule, string reason)
    {
        using var app = await StartAsync().ConfigureAwait(true);
        using var other = app.WithWebHostBuilder(builder => Schedule(builder, job, schedule));

        var start = () => other.Services;

        start.Should().Throw<OptionsValidationException>().WithMessage($"*Cron:Jobs:{job}: {reason}*");
    }

    [Fact]
    public async Task CronJobWithoutElevation_ReadsNoTenantRows()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var (first, second) = (app.NewTenant(), app.NewTenant());
        await StoreNoteAsync(app, first).ConfigureAwait(true);
        await StoreNoteAsync(app, second).ConfigureAwait(true);

        await app.Cron.TriggerAsync(SweepNotes.Name, Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);

        Sweeps(app).Select(sweep => sweep.Notes).Should().Equal(0);
        (await NotesAsync(app, first).ConfigureAwait(true)).Should().Be(1);
        (await NotesAsync(app, second).ConfigureAwait(true)).Should().Be(1);
    }

    // CountNotes fans out one StoreNoteLater to each tenant with notes. Each tenant reads its own rows only, so a job scheduled under another
    // tenant, or under none, is missing here; the notes show the tenant each job ran in.
    [Fact]
    public async Task FanOut_SchedulesOneJobPerTenantUnderThatTenant()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var (two, one, none) = (app.NewTenant(), app.NewTenant(), app.NewTenant());
        await StoreNoteAsync(app, two).ConfigureAwait(true);
        await StoreNoteAsync(app, two).ConfigureAwait(true);
        await StoreNoteAsync(app, one).ConfigureAwait(true);

        await app.Cron.TriggerAsync(CountNotes.Name, Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);

        (await JobsAsync(app, two).ConfigureAwait(true)).Should().Equal(("testapp.store-note-later", two.Value, "succeeded"));
        (await JobsAsync(app, one).ConfigureAwait(true)).Should().Equal(("testapp.store-note-later", one.Value, "succeeded"));
        (await JobsAsync(app, none).ConfigureAwait(true)).Should().BeEmpty();
        (await NotesAsync(app, two).ConfigureAwait(true)).Should().Be(3);
        (await NotesAsync(app, one).ConfigureAwait(true)).Should().Be(2);
        (await NotesAsync(app, none).ConfigureAwait(true)).Should().Be(0);
    }

    private static async Task<App> StartAsync(int competing = 1)
    {
        var app = new App(competing);
        await app.InitializeAsync().ConfigureAwait(true);
        return app;
    }

    // A second host of the app on the same database, with the same clock, schedule and Triggers, and a trigger and runners of its own.
    private static WebApplicationFactory<Program> OtherHostOf(App app) => app.WithWebHostBuilder(_ => { });

    private static void Schedule(IWebHostBuilder builder, string job, string schedule) =>
        builder.ConfigureAppConfiguration(configuration =>
            configuration.AddInMemoryCollection([KeyValuePair.Create($"Cron:Jobs:{job}", (string?)schedule)]));

    // The runs of SweepNotes on this host, from its log.
    private static IEnumerable<(DateTimeOffset ScheduledFor, int Notes)> Sweeps(WebApplicationFactory<Program> host) =>
        host.Services.GetFakeLogCollector().GetSnapshot().Where(record => record.Id.Name == "NotesSwept").Select(record => (
            DateTimeOffset.Parse(record.GetStructuredStateValue("ScheduledFor")!, CultureInfo.InvariantCulture),
            int.Parse(record.GetStructuredStateValue("Notes")!, CultureInfo.InvariantCulture)));

    private static Task StoreNoteAsync(App app, TenantId tenant) =>
        app.SeedAsync(tenant, Principal.System("test"), async services =>
            (await services.GetRequiredService<IDispatcher>().SendAsync(new StoreNoteCommand(Guid.CreateVersion7()), Ct).ConfigureAwait(true))
                .IsSuccess.Should().BeTrue());

    private static Task<int> NotesAsync(App app, TenantId tenant) => ReadAsync(app, tenant, db => db.Set<NoteData>().CountAsync(Ct));

    // The rows of yaf_jobs the tenant can read.
    private static async Task<IEnumerable<(string Name, Guid? Tenant, string Status)>> JobsAsync(App app, TenantId tenant) =>
        (await ReadAsync(app, tenant, db => db.Set<JobRow>().ToListAsync(Ct)).ConfigureAwait(true)).Select(row => (row.Name, row.Tenant, row.Status));

    private static async Task<T> ReadAsync<T>(App app, TenantId tenant, Func<TestAppContext, Task<T>> read)
    {
        T value = default!;
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            value = await read(services.GetRequiredService<TestAppContext>()).ConfigureAwait(true)).ConfigureAwait(true);
        return value;
    }

    // The test app with a schedule for SweepNotes and a watched occurrence store. OtherHostOf applies the same, so the hosts share Triggers.
    // The app's Program starts its host on a thread of its own and disposes it when the start fails, while the factory's start reads that
    // host's services to wait for it: had the disposal come first, the factory threw ObjectDisposedException in place of the failure (#1850).
    // So each host starts only once the factory waits for it. The factory builds its hosts one at a time.
    private sealed class App(int competing) : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        private TaskCompletionSource _factoryWaits = new();

        public TriggerWatch Triggers { get; } = new(competing);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            Schedule(builder, SweepNotes.Name, EveryQuarter);
            builder.ConfigureTestServices(services =>
            {
                var store = services.Last(service => service.ServiceType == typeof(ICronOccurrenceStore)).ImplementationFactory!;
                services.AddScoped<ICronOccurrenceStore>(provider => new WatchedStore((ICronOccurrenceStore)store(provider), Triggers));
                services.Insert(0, ServiceDescriptor.Singleton<IAsyncStartupValidator>(_ => new FactoryWaits(_factoryWaits.Task)));
            });
        }

        // The factory's own CreateHost less its port for Kestrel, which these hosts do not use. StartAsync waits for the host's start
        // only after it has read the host's services.
        protected override IHost CreateHost(IHostBuilder builder)
        {
            _factoryWaits = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = builder.Build();
            var start = host.StartAsync();
            _factoryWaits.SetResult();
            start.GetAwaiter().GetResult();
            return host;
        }
    }

    // The first of the host's startup validators: the others, the check of Cron:Jobs among them, run once the factory waits for the start.
    private sealed class FactoryWaits(Task factoryWaits) : IAsyncStartupValidator
    {
        public Task ValidateAsync(CancellationToken cancellationToken = default) => factoryWaits.WaitAsync(s_limit, cancellationToken);
    }

    // What the triggers of every host of a test asked of their stores about SweepNotes.
    private sealed class TriggerWatch(int competing)
    {
        private readonly ConcurrentQueue<bool> _won = new();
        private readonly ConcurrentQueue<DateTimeOffset> _skipped = new();
        private readonly TaskCompletionSource _allCame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _looks;
        private int _came;

        // For each attempt to trigger an occurrence that has ended, whether it recorded the occurrence.
        public IReadOnlyList<bool> Won => [.. _won];

        public IReadOnlyList<DateTimeOffset> Skipped => [.. _skipped];

        // Waits until the triggers have read the last occurrence this many times, which each does once a tick.
        public Task LookedAsync(int times) => UntilAsync(() => Volatile.Read(ref _looks), times);

        // Waits until this many attempts to trigger an occurrence have ended.
        public Task TriedAsync(int times) => UntilAsync(() => _won.Count, times);

        public void Look() => Interlocked.Increment(ref _looks);

        // Completes once as many triggers as compete have come.
        public Task ComeAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref _came) >= competing)
            {
                _allCame.TrySetResult();
            }

            return _allCame.Task.WaitAsync(s_limit, ct);
        }

        public void Tried(bool won) => _won.Enqueue(won);

        public void Skip(DateTimeOffset scheduledFor) => _skipped.Enqueue(scheduledFor);

        private static Task UntilAsync(Func<int> count, int times) => Eventually.Async(
            () =>
            {
                count().Should().BeGreaterThanOrEqualTo(times);
                return Task.CompletedTask;
            },
            s_limit,
            Ct);
    }

    // The app's own store, which tells the watch what the trigger does with SweepNotes.
    private sealed class WatchedStore(ICronOccurrenceStore store, TriggerWatch watch) : ICronOccurrenceStore
    {
        public async ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct)
        {
            var last = await store.LastAsync(jobName, ct).ConfigureAwait(false);
            if (jobName == SweepNotes.Name)
            {
                watch.Look();
            }

            return last;
        }

        public async ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct)
        {
            if (jobName != SweepNotes.Name)
            {
                return await store.TryTriggerAsync(jobName, scheduledFor, job, ct).ConfigureAwait(false);
            }

            await watch.ComeAsync(ct).ConfigureAwait(false);
            var won = await store.TryTriggerAsync(jobName, scheduledFor, job, ct).ConfigureAwait(false);
            watch.Tried(won);
            return won;
        }

        public async ValueTask<int> RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct)
        {
            var recorded = await store.RecordSkippedAsync(jobName, scheduledFor, ct).ConfigureAwait(false);
            if (jobName == SweepNotes.Name)
            {
                scheduledFor.ToList().ForEach(watch.Skip);
            }

            return recorded;
        }

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => store.PurgeAsync(before, ct);
    }
}
