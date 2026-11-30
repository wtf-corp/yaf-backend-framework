using YAF.Domain.ValueObjects;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

public sealed partial class Session
{
    /// <summary>Gets the title.</summary>
    public string Title { get; private set; } = string.Empty;

    /// <summary>Gets how many attendees fit.</summary>
    public int Capacity { get; private set; }

    /// <summary>Gets where the session is in its lifecycle.</summary>
    public SessionStatus Status { get; private set; } = SessionStatus.Draft;

    /// <summary>Gets the format.</summary>
    public SessionFormat Format { get; private set; } = SessionFormat.Talk;

    /// <summary>Gets the ticket price.</summary>
    public Money Price { get; private set; } = null!;

    /// <summary>Gets when the session takes place, or <see langword="null"/> while it is not scheduled.</summary>
    public Period? Schedule { get; private set; }
}
