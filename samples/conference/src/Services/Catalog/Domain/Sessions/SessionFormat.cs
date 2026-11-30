using YAF.Domain;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>The format of a <see cref="Session"/>, with how many speakers it takes. Stored and serialized by its code.</summary>
public sealed record SessionFormat : Enumeration<SessionFormat>
{
    /// <summary>A talk: code <c>talk</c>, at most two speakers.</summary>
    public static readonly SessionFormat Talk = new("talk", "Talk", maxSpeakers: 2);

    /// <summary>A hands-on workshop: code <c>workshop</c>, at most four speakers.</summary>
    public static readonly SessionFormat Workshop = new("workshop", "Workshop", maxSpeakers: 4);

    private SessionFormat(string code, string name, int maxSpeakers)
        : base(code, name) => MaxSpeakers = maxSpeakers;

    /// <summary>Gets the largest number of speakers a session of this format takes.</summary>
    public int MaxSpeakers { get; }
}
