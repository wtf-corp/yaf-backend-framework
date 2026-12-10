using YAF.Core;
using YAF.Core.Results;
using YAF.Domain;
using YAF.Domain.ValueObjects;

namespace YAF.Samples.Conference.Registrations.Domain.Attendees;

/// <summary>A person who comes to the organiser's conferences: the data subject of its own personal data.</summary>
public sealed partial class Attendee : AggregateRoot<AttendeeId, Attendee, Attendee.IMemento>, IOriginator<Attendee, Attendee.IMemento>
{
    private Attendee(AttendeeId id)
        : base(id)
    {
    }

    /// <summary>Gets the email address the organiser reaches the attendee at.</summary>
    public EmailAddress Email { get; private set; } = null!;

    /// <summary>Gets the given name.</summary>
    public string GivenName { get; private set; } = string.Empty;

    /// <summary>Gets the family name, by which the list of attendees is sorted.</summary>
    public string FamilyName { get; private set; } = string.Empty;

    /// <summary>Gets what the attendee says about their diet, or <see langword="null"/> when they said nothing.</summary>
    public string? DietaryNote { get; private set; }

    /// <summary>Registers an attendee.</summary>
    /// <param name="id">The new attendee's id, from <see cref="AttendeeId.New"/>.</param>
    /// <param name="email">The email address.</param>
    /// <param name="givenName">The given name; it must not be blank.</param>
    /// <param name="familyName">The family name; it must not be blank.</param>
    /// <param name="dietaryNote">What the attendee says about their diet, or <see langword="null"/>.</param>
    /// <returns>The attendee, or the error <see cref="Errors.GivenNameRequired"/> or <see cref="Errors.FamilyNameRequired"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="email"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="id"/> is the default of its type.</exception>
    public static Result<Attendee> Register(AttendeeId id, EmailAddress email, string givenName, string familyName, string? dietaryNote = null)
    {
        Guard.NotNull(email);

        var attendee = new Attendee(id)
        {
            Email = email,
            GivenName = givenName,
            FamilyName = familyName,
            DietaryNote = dietaryNote,
        };
        return attendee.CheckInvariants().Then(() => Result.Success(attendee));
    }

    /// <summary>Restores an attendee from its stored state, without checking it.</summary>
    /// <param name="memento">The stored state.</param>
    /// <returns>The attendee.</returns>
    public static Attendee Restore(IMemento memento)
    {
        Guard.NotNull(memento);
        var attendee = new Attendee(AttendeeId.From(memento.Id));
        attendee.RestoreFrom(memento);
        return attendee;
    }

    /// <inheritdoc />
    protected override Result CheckInvariants()
    {
        if (string.IsNullOrWhiteSpace(GivenName))
        {
            return Errors.GivenNameRequired;
        }

        return string.IsNullOrWhiteSpace(FamilyName) ? Errors.FamilyNameRequired : Result.Success();
    }
}
