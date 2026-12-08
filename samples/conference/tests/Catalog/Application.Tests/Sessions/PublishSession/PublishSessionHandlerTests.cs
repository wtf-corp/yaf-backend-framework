using System.Reflection;
using YAF.Application.Authorization;
using YAF.Application.BusinessEvents;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.PublishSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.PublishSession;

public sealed class PublishSessionHandlerTests
{
    private readonly ListTracker _tracker = new();
    private readonly InMemorySessionRepository _sessions;
    private readonly RecordingRecorder _events = new();

    public PublishSessionHandlerTests() => _sessions = new InMemorySessionRepository(_tracker);

    [Fact]
    public async Task Publish_KnownSession_SucceedsAsync()
    {
        var session = await StoreDraftAsync();
        var handler = new PublishSessionHandler(_sessions, _events);

        var result = await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        result.ShouldSucceed();
        var stored = await _sessions.FindAsync(session.Id, TestContext.Current.CancellationToken);
        stored!.Status.Should().Be(SessionStatus.Published);
    }

    [Fact]
    public async Task Publish_KnownSession_RecordsSessionPublishedAsync()
    {
        var session = await StoreDraftAsync();
        var handler = new PublishSessionHandler(_sessions, _events);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        _events.Recorded.Should().Equal(new BusinessEvent("session.published", session.Id));
    }

    [Fact]
    public async Task Publish_UnknownSession_IsNotFoundAsync()
    {
        var handler = new PublishSessionHandler(_sessions, _events);

        var result = await handler.HandleAsync(new PublishSessionCommand(SessionId.New()), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.NotFound);
    }

    [Fact]
    public async Task Publish_PublishedSession_IsAlreadyPublishedAsync()
    {
        var session = await StoreDraftAsync();
        session.Publish().ShouldSucceed();
        var handler = new PublishSessionHandler(_sessions, _events);

        var result = await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.AlreadyPublished);
    }

    [Fact]
    public async Task Publish_PublishedSession_RecordsNothingAsync()
    {
        var session = await StoreDraftAsync();
        session.Publish().ShouldSucceed();
        var handler = new PublishSessionHandler(_sessions, _events);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        _events.Recorded.Should().BeEmpty();
    }

    [Fact]
    public void Command_RequiresThePrivilegedPermission()
    {
        var markers = typeof(PublishSessionCommand).GetCustomAttributes(inherit: false)
            .Where(attribute => attribute is RequiresPermissionAttribute or AllowAnonymousRequestAttribute or SystemOnlyAttribute)
            .ToArray();

        var marker = markers.Should().ContainSingle().Which.Should().BeOfType<RequiresPermissionAttribute>().Subject;
        (marker.Feature, marker.Permission).Should().Be(("sessions", "publish"));
        Capabilities.Sessions[marker.Permission].Privileged.Should().BeTrue();
    }

    private async Task<Session> StoreDraftAsync()
    {
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, new Money(49.00m, Currency.FromCode("EUR").Value))
            .ShouldSucceed();
        await _sessions.AddAsync(session, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return session;
    }

    private sealed class RecordingRecorder : IBusinessEventRecorder
    {
        public List<BusinessEvent> Recorded { get; } = [];

        public void Record(BusinessEvent businessEvent) => Recorded.Add(businessEvent);
    }
}
