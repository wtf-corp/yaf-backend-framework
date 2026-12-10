using Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging;

// The inbox and the identity on consume on PostgreSQL (06 §8 inbox 1-3, identity 1-3; 04 §11; 09 §12 item 2; plan 0027, T36): messages
// handed to a running host with MessagingOperations, as from another service, and delivered again with their id, as a broker's duplicate.
// The host has two consumers of CourseRequestedV1: tests.inbox.store-course stores a course through the request the event names, and
// tests.inbox.announce-course publishes CourseOpenedV1 through the outbox. Each test starts a host on a database of its own.
[Collection(YafCollections.Global)]
[Control("C-RS-1")]
[Trait("Category", "Docker")]
public sealed class InboxAcceptanceTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>, IAsyncLifetime
{
    private const string Store = StoreCourseOnCourseRequested.Name;
    private const string Announce = AnnounceCourseOnCourseRequested.Name;

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly Guid _course = Guid.CreateVersion7();
    private InboxHost? _host;

    private InboxHost Host => _host!;

    public async ValueTask InitializeAsync() => _host = await InboxHost.StartAsync(postgres, _ct).ConfigureAwait(true);

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync().ConfigureAwait(true);
        }
    }

    [Fact]
    public async Task SameMessageTwice_ChangesStateOnce()
    {
        await DeliverAsync(CourseRequest.SystemOnly);
        var messageId = (await Host.ReadAsync(_tenant, _ct)).Inbox[0].MessageId;

        await Host.RedeliverAsync(messageId, _ct);

        var rows = await Host.ReadAsync(_tenant, _ct);
        (rows.Courses.Count, rows.Outbox.Count, rows.Inbox.Count).Should().Be((1, 1, 2));
        (Host.Recorder.Of(_course, Store).Count, Host.Recorder.Of(_course, Announce).Count).Should().Be((1, 1));
        DeadLetters().Should().BeEmpty();
    }

    [Fact]
    public async Task HandlerFailure_LeavesNoInboxRowAndNoChange()
    {
        await DeliverAsync(CourseRequest.SystemOnly, failIn: Store);

        var rows = await Host.ReadAsync(_tenant, _ct);
        rows.Courses.Should().BeEmpty();
        rows.Inbox.Select(row => row.Consumer).Should().Equal(Announce);
        Host.Recorder.SentFor(_course).Should().NotBeEmpty().And.OnlyContain(sent => sent.IsSuccess);
        DeadLetters().Should().ContainSingle();
    }

    [Fact]
    public async Task TwoHandlers_AreIndependent()
    {
        await DeliverAsync(CourseRequest.SystemOnly, failIn: Announce);

        // The announcing consumer fails on every delivery and rolls back its outbox row; the storing one committed on the first and was
        // skipped by the inbox on the others.
        var rows = await Host.ReadAsync(_tenant, _ct);
        (rows.Courses.Count, rows.Outbox.Count).Should().Be((1, 0));
        rows.Inbox.Select(row => row.Consumer).Should().Equal(Store);
        Host.Recorder.Of(_course, Store).Should().ContainSingle();
        Host.Recorder.Of(_course, Announce).Should().HaveCountGreaterThan(1);
    }

    [Fact]
    [Control("S7")]
    public async Task Stamps_RecordTheInitiator()
    {
        var initiator = UserId.New();

        await DeliverAsync(CourseRequest.SystemOnly, initiator);

        var run = Host.Recorder.Of(_course, Store).Should().ContainSingle().Subject;
        (run.Actor.Kind, run.Actor.UserId, run.Tenant).Should().Be((PrincipalKind.System, (UserId?)null, (TenantId?)_tenant));
        run.Initiator.Should().Be(new PrincipalRef(PrincipalKind.User, initiator));
        var course = (await Host.ReadAsync(_tenant, _ct)).Courses.Should().ContainSingle().Subject;
        (course.CreatedBy, course.ModifiedBy).Should().Be((initiator.Value, initiator.Value));
    }

    [Fact]
    [Control("S7")]
    public async Task ForgedInitiator_GainsNoPermission()
    {
        var holds = await Host.HoldsAsync(Host.Holder, _tenant, _ct);

        await DeliverAsync(CourseRequest.RequiresPermission, Host.Holder);

        holds.Should().BeTrue();
        Host.Recorder.SentFor(_course)[0].ShouldFailWith(AuthorizationErrors.SystemActor);
        (await Host.ReadAsync(_tenant, _ct)).Courses.Should().BeEmpty();
    }

    [Fact]
    [Control("S7")]
    public async Task UserScopedRequestFromAHandler_IsRefused()
    {
        await DeliverAsync(CourseRequest.UserScoped, UserId.New());

        Host.Recorder.SentFor(_course)[0].ShouldFailWith(AuthorizationErrors.SystemActor);
        (await Host.ReadAsync(_tenant, _ct)).Courses.Should().BeEmpty();
    }

    [Fact]
    [Control("S7")]
    public async Task SystemOnlyRequestFromAHandler_CommitsWithTheInboxRow()
    {
        await DeliverAsync(CourseRequest.SystemOnly);

        var rows = await Host.ReadAsync(_tenant, _ct);
        rows.Courses.Should().ContainSingle().Which.Id.Should().Be(_course);
        rows.Inbox.Should().ContainSingle(row => row.Consumer == Store);
    }

    [Fact]
    public async Task OutboxRowsOfAHandler_CommitWithTheInboxRow()
    {
        await DeliverAsync(CourseRequest.SystemOnly);

        var rows = await Host.ReadAsync(_tenant, _ct);
        rows.Outbox.Should().ContainSingle().Which.Type.Should().Be("tests.course-opened.v1");
        rows.Inbox.Should().ContainSingle(row => row.Consumer == Announce);
        Host.Messaging.Published<CourseOpenedV1>().Should().ContainSingle(e => e.Title == Title);
    }

    private string Title => $"Course {_course}";

    private Task DeliverAsync(CourseRequest request, UserId? initiator = null, string? failIn = null) =>
        Host.DeliverAsync(new CourseRequestedV1(_course, Title, request) { FailIn = failIn }, _tenant, initiator, _ct);

    private IEnumerable<DeadLetteredMessage> DeadLetters() =>
        Host.Messaging.DeadLetters.Where(letter => letter.TenantId == _tenant);
}
