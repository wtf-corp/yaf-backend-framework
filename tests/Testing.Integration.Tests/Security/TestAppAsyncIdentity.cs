using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using IntegrationTestApp.Notes;
using YAF.Application.Authorization;
using YAF.Core.Messaging;
using YAF.Persistence.EfCore;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The async identity suite on the test app (15 §5; 09 §12 item 2; 06 §8 identity; plan 0027, T43). xUnit runs public classes only, and a
// public class cannot derive from the suite over the app's internal context (CA1515), so each test runs one of the suite's tests on a suite
// of its own, as TestAppPrivilegeRevocation does. The event is NoteAdded, whose consumer testapp.store-note dispatches the [SystemOnly]
// StoreNoteCommand, and the effect is the note it stores; the [RequiresPermission] request is GetNoteQuery (notes.view) and the
// [UserScoped] one AddNoteCommand, so all four cases run.
[Trait("Category", "Docker")]
public sealed class TestAppAsyncIdentity
{
    [Fact]
    [Control("S7")]
    public Task Event_WithAUserAsInitiator_IsHandledAsTheSystemPrincipal_AndStampedWithTheInitiator() =>
        RunAsync(suite => suite.EventIsHandledAsTheSystemPrincipalAndStampedWithTheInitiatorAsync());

    [Fact]
    public Task SystemOnlyRequest_OfTheConsumer_Runs() => RunAsync(suite => suite.SystemOnlyRequestOfTheConsumerRunsAsync());

    [Fact]
    public Task PermissionRequest_AsAConsumer_IsRefusedWhateverTheInitiatorHolds() =>
        RunAsync(suite => suite.PermissionRequestAsAConsumerIsRefusedAsync());

    [Fact]
    public Task UserScopedRequest_AsAConsumer_IsRefused() => RunAsync(suite => suite.UserScopedRequestAsAConsumerIsRefusedAsync());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory)).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : AsyncIdentity<Program, TestAppContext>(factory)
    {
        protected override object PermissionRequest => new GetNoteQuery(Guid.CreateVersion7());

        protected override Permission PermissionRequestPermission => TestAppCapabilities.Notes["view"];

        protected override object? UserScopedRequest => new AddNoteCommand(Guid.CreateVersion7());

        protected override IIntegrationEvent CreateEvent() => new NoteAdded(Guid.CreateVersion7());

        protected override IQueryable<AggregateData> EffectOf(TestAppContext db, IIntegrationEvent integrationEvent) =>
            db.Set<NoteData>().Where(note => note.Id == ((NoteAdded)integrationEvent).NoteId);
    }
}
