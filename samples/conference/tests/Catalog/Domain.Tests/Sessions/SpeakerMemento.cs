using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

// Stands in for the data class that the service's infrastructure declares for the memento; the domain tests reference no EF Core.
internal sealed class SpeakerMemento : Speaker.IMemento
{
    public Guid Id { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid CreatedBy { get; set; }

    public DateTimeOffset ModifiedAt { get; set; }

    public Guid ModifiedBy { get; set; }

    public Guid DataSubjectId { get; set; }

    public bool IsErased { get; set; }

    // Filled by Snapshot, or by the store before Restore reads it.
    public EmailAddress Email { get; set; } = null!;

    public string GivenName { get; set; } = string.Empty;

    public string FamilyName { get; set; } = string.Empty;
}
