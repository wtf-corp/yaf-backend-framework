using System.Text.Json;
using IntegrationTestApp;
using IntegrationTestApp.Notes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testing.Integration.Tests.Security;
using YAF.Application;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests.Notes;

// The aggregate Note of the test app, its domain event and the event of a review, which the process acceptance drives (15 §3.2; 04 §9; plan
// 0032, T68). Each Docker test starts a factory of its own.
public sealed class NoteArchiveTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // While the event is handled, the command's own transaction reads the note as archived and another one does not yet.
    [Fact]
    [Trait("Category", "Docker")]
    public async Task ArchiveNote_RaisesItsDomainEventInTheCommandsTransaction()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var note = await StoreNoteAsync(app, tenant).ConfigureAwait(true);

        var result = await ArchiveAsync(app, tenant, note).ConfigureAwait(true);

        result.IsSuccess.Should().BeTrue();
        app.Handled.Should().Equal(new ReadNoteOnNoteArchived.Seen(note, InTransaction: true, Committed: false));
        (await IsArchivedAsync(app, tenant, note).ConfigureAwait(true)).Should().BeTrue();
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task ArchiveNote_OfAnotherTenantsNote_IsNotFound()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var owner = app.NewTenant();
        var note = await StoreNoteAsync(app, owner).ConfigureAwait(true);

        var result = await ArchiveAsync(app, app.NewTenant(), note).ConfigureAwait(true);

        result.ShouldFailWith(NoteErrors.NotFound);
        app.Handled.Should().BeEmpty();
        (await IsArchivedAsync(app, owner, note).ConfigureAwait(true)).Should().BeFalse();
    }

    // Restored, not archived twice, so the only event could be one of the second call.
    [Fact]
    public void Archive_OfAnArchivedNote_RaisesNothing()
    {
        var note = Note.Restore(new NoteData { Id = Guid.CreateVersion7(), Version = Guid.CreateVersion7(), IsArchived = true });

        note.Archive();

        note.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void NoteReviewed_IsSerializedByTheAppsContext()
    {
        var reviewed = new NoteReviewed(Guid.CreateVersion7());

        var json = JsonSerializer.Serialize(reviewed, typeof(NoteReviewed), NoteEventsContext.Default);

        JsonSerializer.Deserialize(json, typeof(NoteReviewed), NoteEventsContext.Default).Should().Be(reviewed);
    }

    [Fact]
    public void NoPendingModelChanges()
    {
        using var factory = new TestAppContextFactory();
        using var context = factory.CreateDbContext([]);

        context.Database.HasPendingModelChanges().Should().BeFalse();
    }

    private static async Task<App> StartAsync()
    {
        var app = new App();
        await app.InitializeAsync().ConfigureAwait(true);
        return app;
    }

    // Stores the row directly, as the app's StoreNoteHandler does.
    private static async Task<NoteId> StoreNoteAsync(App app, TenantId tenant)
    {
        var note = NoteId.New();
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            var db = services.GetRequiredService<TestAppContext>();
            db.Add(new NoteData { Id = note.Value });
            await db.SaveChangesAsync(Ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return note;
    }

    private static async Task<Result> ArchiveAsync(App app, TenantId tenant, NoteId note)
    {
        Result result = default;
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            result = await services.GetRequiredService<IDispatcher>().SendAsync(new ArchiveNoteCommand(note), Ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return result;
    }

    // Reads the note in a scope, and so a transaction, of its own.
    private static async Task<bool> IsArchivedAsync(App app, TenantId tenant, NoteId note)
    {
        var archived = false;
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            archived = await IsArchivedAsync(services.GetRequiredService<TestAppContext>(), note).ConfigureAwait(true)).ConfigureAwait(true);
        return archived;
    }

    private static Task<bool> IsArchivedAsync(TestAppContext db, NoteId note) =>
        db.Set<NoteData>().Where(data => data.Id == note.Value).Select(data => data.IsArchived).SingleAsync(Ct);

    // The test app with the domain event handler of this file, which comes with the other handlers of this assembly, as in FactoryJobsTests.
    internal sealed class App() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        public List<ReadNoteOnNoteArchived.Seen> Handled { get; } = [];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services
                .AddSingleton(new TestAppInputGuard.TextStore())
                .AddSingleton(this)
                .AddYafApplication(app => app.AddHandlersFrom<NoteArchiveTests>()));
        }
    }

    // Every factory that adds the handlers of this assembly registers this one and validates its constructor, and only the one above has App, so
    // the call asks for it. Only the generated handler registry creates it, which CA1812 does not see; creating its nested record shows the
    // analyzer that it is used.
    internal sealed class ReadNoteOnNoteArchived(IServiceProvider services) : IDomainEventHandler<NoteArchived>
    {
        public async ValueTask<Result> HandleAsync(NoteArchived domainEvent, CancellationToken ct)
        {
            var app = services.GetRequiredService<App>();
            var db = services.GetRequiredService<TestAppContext>();
            var tenant = services.GetRequiredService<IExecutionContextAccessor>().Current.TenantId!.Value;
            app.Handled.Add(new Seen(
                domainEvent.NoteId,
                await IsArchivedAsync(db, domainEvent.NoteId).ConfigureAwait(true),
                await IsArchivedAsync(app, tenant, domainEvent.NoteId).ConfigureAwait(true)));
            return Result.Success();
        }

        // Whether the note of an event was archived as the command's transaction reads it, and as another one does.
        internal sealed record Seen(NoteId Note, bool InTransaction, bool Committed);
    }
}
