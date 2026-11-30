using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// The data class is generated from Session.IMemento (05 §1); the session's Snapshot and Restore keep every member it stores. The session
// is built with a value in every member, because MementoAssert.RoundTrips<SessionData>() cannot fill SessionStatus: its one value,
// Draft, is the enum's default.
public sealed class SessionDataTests
{
    private static readonly DateTimeOffset s_start = new(2027, 3, 4, 9, 0, 0, TimeSpan.Zero);

    #region data-class-test
    [Fact]
    public void RoundTrips_ThroughTheGeneratedClass()
    {
        var price = new Money(120m, Currency.FromCode("EUR").ShouldSucceed());
        var schedule = Period.Create(s_start, s_start.AddHours(3)).ShouldSucceed();
        var session = Session.Create(SessionId.New(), "Event storming", 12, SessionFormat.Workshop, price, schedule).ShouldSucceed();

        MementoAssert.RoundTrips(session, () => new SessionData());
    }
    #endregion
}
