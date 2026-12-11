using YAF.Core.Classification;
using YAF.Domain.Mementos;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

/// <summary>
/// The stored summary of a session Catalog published, one row per session. It is a projection, not an aggregate: it has no version and no
/// audit trail, since Catalog keeps both for the session. Persistence fills the tenant and the stamps (05 §2).
/// </summary>
internal sealed class SessionSummaryData : ITenantOwnedMemento, IStampedMemento
{
    /// <summary>Gets or sets the value of the session's id (column <c>session_id</c>), the key.</summary>
    public Guid SessionId { get; set; }

    /// <summary>Gets or sets the title, as the published programme shows it.</summary>
    [PublicData]
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets when the session starts; <see langword="null"/> while it has no schedule.</summary>
    public DateTimeOffset? StartsAt { get; set; }

    /// <summary>Gets or sets how many attendees fit.</summary>
    public int Capacity { get; set; }

    /// <inheritdoc />
    public Guid TenantId { get; set; }

    /// <inheritdoc />
    public DateTimeOffset CreatedAt { get; set; }

    /// <inheritdoc />
    public Guid CreatedBy { get; set; }

    /// <inheritdoc />
    public DateTimeOffset ModifiedAt { get; set; }

    /// <inheritdoc />
    public Guid ModifiedBy { get; set; }
}
