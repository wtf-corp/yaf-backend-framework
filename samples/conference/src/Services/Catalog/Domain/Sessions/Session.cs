using YAF.Core;
using YAF.Core.Results;
using YAF.Domain;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions.Events;
using YAF.Samples.Conference.Catalog.Domain.Sessions.Rules;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>A session of a conference that people register for. It starts as a <see cref="SessionStatus.Draft"/>.</summary>
public sealed partial class Session : AggregateRoot<SessionId, Session, Session.IMemento>, IOriginator<Session, Session.IMemento>
{
    private Session(SessionId id)
        : base(id)
    {
    }

    /// <summary>Creates a draft session and raises <see cref="SessionCreated"/>.</summary>
    /// <param name="id">The new session's id, from <see cref="SessionId.New"/>.</param>
    /// <param name="title">The title; it must not be blank.</param>
    /// <param name="capacity">How many attendees fit; at least one.</param>
    /// <param name="format">The format.</param>
    /// <param name="price">The ticket price.</param>
    /// <param name="schedule">When the session takes place, or <see langword="null"/> while it is not scheduled.</param>
    /// <returns>The session, or the errors <see cref="Errors.TitleRequired"/> and <see cref="Errors.CapacityOutOfRange"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="format"/> or <paramref name="price"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="id"/> is the default of its type.</exception>
    public static Result<Session> Create(SessionId id, string title, int capacity, SessionFormat format, Money price, Period? schedule = null)
    {
        Guard.NotNull(format);
        Guard.NotNull(price);

        var session = new Session(id)
        {
            Title = title,
            Capacity = capacity,
            Format = format,
            Price = price,
            Schedule = schedule,
        };
        return session.CheckInvariants().Then(() =>
        {
            session.Raise(new SessionCreated(id));
            return Result.Success(session);
        });
    }

    /// <summary>Restores a session from its stored state, without checking it.</summary>
    /// <param name="memento">The stored state.</param>
    /// <returns>The session.</returns>
    public static Session Restore(IMemento memento)
    {
        Guard.NotNull(memento);
        var session = new Session(SessionId.From(memento.Id));
        session.RestoreFrom(memento);
        return session;
    }

    /// <summary>Publishes a draft session and raises <see cref="SessionPublished"/>.</summary>
    /// <returns>Success, or the error <see cref="Errors.AlreadyPublished"/> when the session is not a draft.</returns>
    public Result Publish()
    {
        if (Status != SessionStatus.Draft)
        {
            return Errors.AlreadyPublished;
        }

        Status = SessionStatus.Published;
        Raise(new SessionPublished(Id));
        return Result.Success();
    }

    /// <inheritdoc />
    protected override Result CheckInvariants() => CheckAll(new TitleRequired(Title), new CapacityPositive(Capacity));
}
