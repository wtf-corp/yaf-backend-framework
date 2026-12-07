using YAF.Core;
using YAF.Domain;
using YAF.Domain.ValueObjects;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>A person who presents a session: a child entity of <see cref="Session"/>, and the data subject of its own personal data.</summary>
public sealed partial class Speaker : Entity<SpeakerId, Speaker, Speaker.IMemento>, IOriginator<Speaker, Speaker.IMemento>
{
    private Speaker(SpeakerId id)
        : base(id)
    {
    }

    /// <summary>Gets the email address the organiser reaches the speaker at.</summary>
    public EmailAddress Email { get; private set; } = null!;

    /// <summary>Gets the given name.</summary>
    public string GivenName { get; private set; } = string.Empty;

    /// <summary>Gets the family name, by which the speakers of a session are sorted.</summary>
    public string FamilyName { get; private set; } = string.Empty;

    /// <summary>Creates a speaker.</summary>
    /// <param name="id">The new speaker's id, from <see cref="SpeakerId.New"/>.</param>
    /// <param name="email">The email address.</param>
    /// <param name="givenName">The given name.</param>
    /// <param name="familyName">The family name.</param>
    /// <returns>The speaker.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="email"/>, <paramref name="givenName"/> or <paramref name="familyName"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="id"/> is the default of its type.</exception>
    public static Speaker Create(SpeakerId id, EmailAddress email, string givenName, string familyName)
    {
        Guard.NotNull(email);
        Guard.NotNull(givenName);
        Guard.NotNull(familyName);

        return new Speaker(id) { Email = email, GivenName = givenName, FamilyName = familyName };
    }

    /// <summary>Restores a speaker from its stored state, without checking it.</summary>
    /// <param name="memento">The stored state.</param>
    /// <returns>The speaker.</returns>
    public static Speaker Restore(IMemento memento)
    {
        Guard.NotNull(memento);
        var speaker = new Speaker(SpeakerId.From(memento.Id));
        speaker.RestoreFrom(memento);
        return speaker;
    }
}
