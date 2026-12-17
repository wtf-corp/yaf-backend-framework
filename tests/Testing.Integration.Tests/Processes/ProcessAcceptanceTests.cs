using System.Data.Common;
using System.Text.Json;
using IntegrationTestApp;
using IntegrationTestApp.Notes;
using IntegrationTestApp.Processes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Core.Results;
using YAF.Infrastructure.Processes;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Processes;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests.Processes;

// The acceptance of process managers on a running host (04 §9; ADR-0013; plan 0032, T64): NoteReviewProcess of the test app, which starts
// when a note is archived. The clock stands still unless a test moves it. Each test starts a factory of its own.
[Trait("Category", "Docker")]
public sealed class ProcessAcceptanceTests
{
    // The consumer name of the process manager: the inbox key of both its integration events and the type of its row.
    private const string Consumer = "process:IntegrationTestApp.Processes.NoteReviewProcess";

    // A limit for waits that end at a signal; reached only when a test fails.
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Just before the command commits, its own transaction reads the process and the job of its timeout, and another one reads neither.
    [Fact]
    public async Task DomainEvent_StartsTheProcessInTheCommandsTransaction()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var note = await StoreNoteAsync(app, tenant).ConfigureAwait(true);
        (List<Process> Processes, List<string> Jobs) inTransaction = default, outside = default;
        app.Commit.Next = async db =>
        {
            inTransaction = await StoredAsync(db).ConfigureAwait(true);
            outside = await ReadAsync(app, tenant, StoredAsync).ConfigureAwait(true);
        };

        var result = await SendAsync(app, tenant, new ArchiveNoteCommand(note)).ConfigureAwait(true);

        result.IsSuccess.Should().BeTrue();
        var started = new Process(Consumer, note.ToString(), StoredProcess.Active, Version: 1, Rejections: 0);
        inTransaction.Processes.Should().Equal(started);
        inTransaction.Jobs.Should().Equal("yaf.process.timeout pending");
        outside.Processes.Should().BeEmpty();
        outside.Jobs.Should().BeEmpty();
        (await ProcessesAsync(app, tenant).ConfigureAwait(true)).Should().Equal(started);
    }

    [Fact]
    public async Task IntegrationEvent_ContinuesItWithItsInboxRecord()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var (tenant, note) = await ArchivedNoteAsync(app).ConfigureAwait(true);

        await DeliverAsync(app, tenant, new NoteReviewRejected(note.Value)).ConfigureAwait(true);

        (await ProcessesAsync(app, tenant).ConfigureAwait(true)).Should().Equal(
            new Process(Consumer, note.ToString(), StoredProcess.Active, Version: 2, Rejections: 1));
        (await HandledAsync(app, tenant).ConfigureAwait(true)).Should().ContainSingle().Which.Consumer.Should().Be(Consumer);
    }

    // The second event finds the state the first one left.
    [Fact]
    public async Task SecondIntegrationEventOfTheProcess_IsHandledUnderTheSameConsumerName()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var (tenant, note) = await ArchivedNoteAsync(app).ConfigureAwait(true);
        await DeliverAsync(app, tenant, new NoteReviewRejected(note.Value)).ConfigureAwait(true);

        await DeliverAsync(app, tenant, new NoteReviewed(note.Value)).ConfigureAwait(true);

        (await ProcessesAsync(app, tenant).ConfigureAwait(true)).Should().Equal(
            new Process(Consumer, note.ToString(), StoredProcess.Completed, Version: 3, Rejections: 1));
        (await HandledAsync(app, tenant).ConfigureAwait(true)).Select(handled => handled.Consumer).Should().Equal(Consumer, Consumer);
    }

    // Handled again, the rejection would be counted twice.
    [Fact]
    public async Task RedeliveredMessage_ChangesNothing()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var (tenant, note) = await ArchivedNoteAsync(app).ConfigureAwait(true);
        await DeliverAsync(app, tenant, new NoteReviewRejected(note.Value)).ConfigureAwait(true);
        var handled = await HandledAsync(app, tenant).ConfigureAwait(true);

        await app.Messaging.RedeliverAsync(MessageId.From(handled.Should().ContainSingle().Which.Message), Ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);

        (await ProcessesAsync(app, tenant).ConfigureAwait(true)).Should().Equal(
            new Process(Consumer, note.ToString(), StoredProcess.Active, Version: 2, Rejections: 1));
        (await HandledAsync(app, tenant).ConfigureAwait(true)).Should().Equal(handled);
        app.Metrics.GetMeasurements<long>(TelemetryCatalog.InboxDuplicatesMetric).Sum(measurement => measurement.Value).Should().Be(1);
        app.Messaging.DeadLetters.Should().BeEmpty();
    }

    // A user may not send the command, so it is the process, as the system principal, that closes the note, and not a second too early.
    [Fact]
    public async Task Timeout_AfterTheClockAdvanced_CompensatesThroughASystemOnlyCommand()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var (tenant, note) = await ArchivedNoteAsync(app).ConfigureAwait(true);
        var asUser = await SendAsync(app, tenant, new CloseNoteCommand(note.Value)).ConfigureAwait(true);

        app.Clock.Advance(NoteReviewProcess.ReviewTime - TimeSpan.FromSeconds(1));
        await app.Jobs.RunDueAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);
        var beforeTheTimeout = await NotesAsync(app, tenant).ConfigureAwait(true);
        app.Clock.Advance(TimeSpan.FromSeconds(1));
        await app.Jobs.RunDueAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);

        asUser.ShouldFailWith(AuthorizationErrors.SystemOnly);
        beforeTheTimeout.Should().Equal(note.Value);
        (await NotesAsync(app, tenant).ConfigureAwait(true)).Should().BeEmpty();
        var (processes, jobs) = await ReadAsync(app, tenant, StoredAsync).ConfigureAwait(true);
        processes.Should().Equal(new Process(Consumer, note.ToString(), StoredProcess.Completed, Version: 2, Rejections: 0));
        jobs.Should().BeEquivalentTo("yaf.process.timeout succeeded", "yaf.process.send succeeded");
    }

    [Fact]
    public async Task MessageAfterCompletion_IsAcknowledgedAndIgnored()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var (tenant, note) = await ArchivedNoteAsync(app).ConfigureAwait(true);
        await DeliverAsync(app, tenant, new NoteReviewed(note.Value)).ConfigureAwait(true);
        var completed = await ProcessesAsync(app, tenant).ConfigureAwait(true);

        await DeliverAsync(app, tenant, new NoteReviewRejected(note.Value)).ConfigureAwait(true);

        completed.Should().Equal(new Process(Consumer, note.ToString(), StoredProcess.Completed, Version: 2, Rejections: 0));
        (await ProcessesAsync(app, tenant).ConfigureAwait(true)).Should().Equal(completed);
        (await HandledAsync(app, tenant).ConfigureAwait(true)).Should().HaveCount(2);
        app.Messaging.DeadLetters.Should().BeEmpty();
        app.Logs.GetSnapshot().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.ProcessMessageIgnored);
    }

    // The command fails at its commit, after the process has started in its transaction.
    [Fact]
    public async Task FailedCommand_LeavesNoProcess()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var note = await StoreNoteAsync(app, tenant).ConfigureAwait(true);
        List<Process> started = [];
        app.Commit.Next = async db =>
        {
            started = (await StoredAsync(db).ConfigureAwait(true)).Processes;
            throw new InvalidOperationException("The commit fails.");
        };

        var archive = async () => await SendAsync(app, tenant, new ArchiveNoteCommand(note)).ConfigureAwait(true);

        await archive.Should().ThrowAsync<InvalidOperationException>().WithMessage("The commit fails.").ConfigureAwait(true);
        started.Should().ContainSingle();
        var (processes, jobs) = await ReadAsync(app, tenant, StoredAsync).ConfigureAwait(true);
        processes.Should().BeEmpty();
        jobs.Should().BeEmpty();
    }

    private static async Task<App> StartAsync()
    {
        var app = new App();
        await app.InitializeAsync().ConfigureAwait(true);
        return app;
    }

    // A new tenant with one note, archived by the command, so its process waits for a review.
    private static async Task<(TenantId Tenant, NoteId Note)> ArchivedNoteAsync(App app)
    {
        var tenant = app.NewTenant();
        var note = await StoreNoteAsync(app, tenant).ConfigureAwait(true);
        (await SendAsync(app, tenant, new ArchiveNoteCommand(note)).ConfigureAwait(true)).IsSuccess.Should().BeTrue();
        return (tenant, note);
    }

    private static async Task<NoteId> StoreNoteAsync(App app, TenantId tenant)
    {
        var note = NoteId.New();
        (await SendAsync(app, tenant, new StoreNoteCommand(note.Value), Principal.System("test")).ConfigureAwait(true)).IsSuccess.Should().BeTrue();
        return note;
    }

    // Sends the command as a user of the tenant, unless another actor is given.
    private static async Task<Result> SendAsync(App app, TenantId tenant, ICommand<Result> command, Principal? actor = null)
    {
        Result result = default;
        await app.SeedAsync(tenant, actor ?? Principal.User(UserId.New()), async services =>
            result = await services.GetRequiredService<IDispatcher>().SendAsync(command, Ct).ConfigureAwait(true)).ConfigureAwait(true);
        return result;
    }

    private static async Task DeliverAsync<T>(App app, TenantId tenant, T integrationEvent)
        where T : IIntegrationEvent
    {
        await app.Messaging.DeliverAsync(integrationEvent, tenant, ct: Ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);
    }

    private static async Task<List<Process>> ProcessesAsync(App app, TenantId tenant) =>
        (await ReadAsync(app, tenant, StoredAsync).ConfigureAwait(true)).Processes;

    private static Task<List<Guid>> NotesAsync(App app, TenantId tenant) =>
        ReadAsync(app, tenant, db => db.Set<NoteData>().Select(note => note.Id).ToListAsync(Ct));

    // The inbox records of the tenant.
    private static async Task<List<(string Consumer, Guid Message)>> HandledAsync(App app, TenantId tenant) =>
        [.. (await ReadAsync(app, tenant, db => db.Inbox.ToListAsync(Ct)).ConfigureAwait(true)).Select(row => (row.Consumer, row.MessageId))];

    // The processes of the context's tenant and its jobs with their status, from the database and not from what the context tracks.
    private static async Task<(List<Process> Processes, List<string> Jobs)> StoredAsync(TestAppContext db)
    {
        var processes = await db.Set<ProcessStateRow>().AsNoTracking().ToListAsync(Ct).ConfigureAwait(true);
        var jobs = await db.Set<JobRow>().AsNoTracking().ToListAsync(Ct).ConfigureAwait(true);
        return ([.. processes.Select(Process.Of)], [.. jobs.Select(job => $"{job.Name} {job.Status}")]);
    }

    // Reads in a scope, and so a transaction, of its own.
    private static async Task<T> ReadAsync<T>(App app, TenantId tenant, Func<TestAppContext, Task<T>> read)
    {
        T value = default!;
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            value = await read(services.GetRequiredService<TestAppContext>()).ConfigureAwait(true)).ConfigureAwait(true);
        return value;
    }

    // A row of yaf_process_state, with the one member of its state.
    private sealed record Process(string Type, string Key, string Status, int Version, int Rejections)
    {
        public static Process Of(ProcessStateRow row)
        {
            using var data = JsonDocument.Parse(row.Data);
            return new Process(row.ProcessType, row.CorrelationKey, row.Status, row.Version, data.RootElement.GetProperty("rejections").GetInt32());
        }
    }

    // The test app with a watched commit. It does not add the handlers of this assembly: one of them handles NoteArchived for NoteArchiveTests.
    private sealed class App() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        public CommitWatch Commit { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.ConfigureDbContext<TestAppContext>(options => options.AddInterceptors(Commit)));
        }
    }

    // Runs Next once, just before the next transaction that changed a note commits; an exception of it fails the commit.
    private sealed class CommitWatch : DbTransactionInterceptor
    {
        private Func<TestAppContext, Task>? _next;

        public Func<TestAppContext, Task> Next
        {
            set => _next = value;
        }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is TestAppContext db && db.ChangeTracker.Entries<NoteData>().Any() && Interlocked.Exchange(ref _next, null) is { } next)
            {
                await next(db).ConfigureAwait(false);
            }

            return result;
        }
    }
}
