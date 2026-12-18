using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CancelSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.CancelSession;

public sealed class CancelSessionHandlerTests
{
    private readonly InMemorySessionRepository _sessions = new(new ListTracker());

    [Fact]
    public async Task Cancel_PublishedSession_StoresItCancelledAsync()
    {
        var session = await StoreAsync(publish: true);

        var result = await HandleAsync(session.Id);

        result.ShouldSucceed();
        var stored = await _sessions.FindAsync(session.Id, TestContext.Current.CancellationToken);
        stored!.Status.Should().Be(SessionStatus.Cancelled);
    }

    [Fact]
    public async Task Cancel_UnknownSession_IsNotFoundAsync()
    {
        var result = await HandleAsync(SessionId.New());

        result.ShouldFailWith(Session.Errors.NotFound);
    }

    [Fact]
    public async Task Cancel_Draft_IsNotCancellableAsync()
    {
        var session = await StoreAsync(publish: false);

        var result = await HandleAsync(session.Id);

        result.ShouldFailWith(Session.Errors.NotCancellable);
        session.Status.Should().Be(SessionStatus.Draft);
    }

    [Fact]
    public void Command_RequiresTheCancelPermission()
    {
        var markers = typeof(CancelSessionCommand).GetCustomAttributes(inherit: false)
            .Where(attribute => attribute is RequiresPermissionAttribute or AllowAnonymousRequestAttribute or SystemOnlyAttribute)
            .ToArray();

        var marker = markers.Should().ContainSingle().Which.Should().BeOfType<RequiresPermissionAttribute>().Subject;
        (marker.Feature, marker.Permission).Should().Be(("sessions", "cancel"));
        Capabilities.Sessions[marker.Permission].Privileged.Should().BeFalse();
    }

    private ValueTask<Result> HandleAsync(SessionId id) =>
        new CancelSessionHandler(_sessions).HandleAsync(new CancelSessionCommand(id), TestContext.Current.CancellationToken);

    private async Task<Session> StoreAsync(bool publish)
    {
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, new Money(49.00m, Currency.FromCode("EUR").Value))
            .ShouldSucceed();
        if (publish)
        {
            session.Publish().ShouldSucceed();
        }

        await _sessions.AddAsync(session, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return session;
    }
}
