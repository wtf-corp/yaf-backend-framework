using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using IntegrationTestApp.Jobs;
using IntegrationTestApp.Notes;
using Xunit.v3;
using YAF.Application.Authorization;
using YAF.Application.Jobs;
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
// [UserScoped] one AddNoteCommand, so all four cases run. The job is ReadContextLater, which dispatches StoreNoteCommand too, so the six cases
// of jobs run (plan 0032, T60).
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

    [Fact]
    [Control("S7")]
    public Task Job_RunsAsTheSystemPrincipalWithTheSchedulerAsInitiator() =>
        RunAsync(suite => suite.JobRunsAsTheSystemPrincipalWithTheSchedulerAsInitiatorAsync());

    [Fact]
    public Task Job_OfAUserWhoLostThePermission_StillRuns() => RunAsync(suite => suite.JobOfAUserWhoLostThePermissionStillRunsAsync());

    [Fact]
    public Task UserScopedRequestFromAJob_IsRefused() => RunAsync(suite => suite.UserScopedRequestFromAJobIsRefusedAsync());

    [Fact]
    public Task PermissionRequestFromAJob_IsRefused() => RunAsync(suite => suite.PermissionRequestFromAJobIsRefusedAsync());

    [Fact]
    public Task SystemOnlyRequestFromAJob_Runs() => RunAsync(suite => suite.SystemOnlyRequestFromAJobRunsAsync());

    [Fact]
    [Control("S7")]
    public Task JobRow_NamingAnotherUser_GainsNoneOfTheirRights() =>
        RunAsync(suite => suite.JobRowNamingAnotherUserGainsNoneOfTheirRightsAsync());

    // Each case skips before it uses the app, so the factory is not started. xUnit reports a test as skipped when the message it throws begins
    // with the token.
    [Fact]
    public async Task SuiteWithoutAJob_ReportsItsJobCasesSkipped()
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        var suite = new Suite(factory, job: null);
        Func<Task>[] cases =
        [
            suite.JobRunsAsTheSystemPrincipalWithTheSchedulerAsInitiatorAsync, suite.JobOfAUserWhoLostThePermissionStillRunsAsync,
            suite.UserScopedRequestFromAJobIsRefusedAsync, suite.PermissionRequestFromAJobIsRefusedAsync,
            suite.SystemOnlyRequestFromAJobRunsAsync, suite.JobRowNamingAnotherUserGainsNoneOfTheirRightsAsync,
        ];

        var messages = await Task.WhenAll(cases.Select(FailureAsync)).ConfigureAwait(true);

        messages.Should().HaveCount(6).And.OnlyContain(message => message.StartsWith(DynamicSkipToken.Value) && message.Contains("CreateJob"));
    }

    // Not Record.ExceptionAsync, which passes a skip on, so that this test itself would be skipped.
    private static async Task<string> FailureAsync(Func<Task> check) =>
        (await check.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true)).Which.Message;

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory, new ReadContextLater())).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory, IJob? job) : AsyncIdentity<Program, TestAppContext>(factory)
    {
        protected override object PermissionRequest => new GetNoteQuery(Guid.CreateVersion7());

        protected override Permission PermissionRequestPermission => TestAppCapabilities.Notes["view"];

        protected override object? UserScopedRequest => new AddNoteCommand(Guid.CreateVersion7());

        protected override IJob? CreateJob() => job;

        protected override IIntegrationEvent CreateEvent() => new NoteAdded(Guid.CreateVersion7());

        protected override IQueryable<AggregateData> EffectOf(TestAppContext db, IIntegrationEvent integrationEvent) =>
            db.Set<NoteData>().Where(note => note.Id == ((NoteAdded)integrationEvent).NoteId);
    }
}
