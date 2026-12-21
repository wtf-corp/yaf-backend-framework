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
    private readonly List<Speaker> _speakers = [];
    private readonly List<Seat> _seats = [];

    private Session(SessionId id)
        : base(id)
    {
    }

    /// <summary>Gets the speakers, in the order they were added.</summary>
    public IReadOnlyList<Speaker> Speakers => _speakers;

    /// <summary>Gets the reserved seats, in the order they were reserved.</summary>
    public IReadOnlyList<Seat> Seats => _seats;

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
    /// <returns>
    /// Success, or the error <see cref="Errors.AlreadyPublished"/> when the session is published, or <see cref="Errors.NotPublishable"/>
    /// when it is cancelled or closed.
    /// </returns>
    public Result Publish()
    {
        if (Status == SessionStatus.Published)
        {
            return Errors.AlreadyPublished;
        }

        if (Status != SessionStatus.Draft)
        {
            return Errors.NotPublishable;
        }

        Status = SessionStatus.Published;
        Raise(new SessionPublished(Id));
        return Result.Success();
    }

    /// <summary>
    /// Cancels a published session and raises <see cref="SessionCancelled"/>. The session keeps the seats it holds: they stay reserved, and
    /// since a cancelled session takes no registrations, they have no effect.
    /// </summary>
    /// <returns>
    /// Success, or the error <see cref="Errors.NotCancellable"/> when the session is a draft, is already cancelled or is closed.
    /// </returns>
    public Result Cancel()
    {
        if (Status != SessionStatus.Published)
        {
            return Errors.NotCancellable;
        }

        Status = SessionStatus.Cancelled;
        Raise(new SessionCancelled(Id));
        return Result.Success();
    }

    /// <summary>Closes a published session whose schedule has ended. It raises no event.</summary>
    /// <param name="now">The current time.</param>
    /// <returns>
    /// Success, or the error <see cref="Errors.NotFinished"/> when the session is not published, has no schedule or ends after
    /// <paramref name="now"/>.
    /// </returns>
    public Result Close(DateTimeOffset now)
    {
        if (Status != SessionStatus.Published || Schedule is null || Schedule.End > now)
        {
            return Errors.NotFinished;
        }

        Status = SessionStatus.Closed;
        return Result.Success();
    }

    /// <summary>Adds a speaker after the ones the session has. It raises no event.</summary>
    /// <param name="id">The new speaker's id, from <see cref="SpeakerId.New"/>.</param>
    /// <param name="email">The speaker's email address; no other speaker of the session may have it.</param>
    /// <param name="givenName">The given name.</param>
    /// <param name="familyName">The family name.</param>
    /// <returns>
    /// Success, or the error <see cref="Errors.SpeakerDuplicate"/> when a speaker has <paramref name="email"/>, or
    /// <see cref="Errors.SpeakerLimitExceeded"/> when the session has as many speakers as its format takes.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="email"/>, <paramref name="givenName"/> or <paramref name="familyName"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="id"/> is the default of its type.</exception>
    public Result AddSpeaker(SpeakerId id, EmailAddress email, string givenName, string familyName)
    {
        var speaker = Speaker.Create(id, email, givenName, familyName);
        if (_speakers.Exists(other => other.Email == email))
        {
            return Errors.SpeakerDuplicate;
        }

        if (_speakers.Count >= Format.MaxSpeakers)
        {
            return Errors.SpeakerLimitExceeded;
        }

        _speakers.Add(speaker);
        return Result.Success();
    }

    /// <summary>
    /// Reserves a seat for a registration. A registration that has a seat keeps it, and the call succeeds, so that a request delivered twice
    /// reserves once. It raises no event.
    /// </summary>
    /// <param name="registrationId">The id of the registration the seat is for.</param>
    /// <returns>
    /// Success, or the error <see cref="Errors.NotOpen"/> when the session is not published, or <see cref="Errors.SeatLimitExceeded"/> when
    /// every seat is taken.
    /// </returns>
    public Result ReserveSeat(RegistrationId registrationId)
    {
        if (_seats.Exists(seat => seat.RegistrationId == registrationId))
        {
            return Result.Success();
        }

        if (Status != SessionStatus.Published)
        {
            return Errors.NotOpen;
        }

        return Check(new SeatLimitNotExceeded(_seats.Count, Capacity)).Then(() => _seats.Add(Seat.Create(SeatId.New(), registrationId)));
    }

    /// <summary>
    /// Releases the seat of a registration, so that another registration can take it. A registration without a seat has nothing to release,
    /// and the call changes nothing, so that a request delivered twice releases once. It raises no event.
    /// </summary>
    /// <param name="registrationId">The id of the registration whose seat is released.</param>
    /// <returns><see langword="true"/> when the registration had a seat; otherwise <see langword="false"/>.</returns>
    public bool ReleaseSeat(RegistrationId registrationId) => _seats.RemoveAll(seat => seat.RegistrationId == registrationId) > 0;

    /// <inheritdoc />
    protected override Result CheckInvariants() => CheckAll(new TitleRequired(Title), new CapacityPositive(Capacity));
}
