using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.Configuration;

/// <summary>
/// Maps session summaries to the table <c>session_summaries</c>, keyed by the session's id. YAF's conventions name the columns and map the
/// tenant and the stamps (05 §2); this sets only what they cannot know.
/// </summary>
internal sealed class SessionSummaryConfiguration : IEntityTypeConfiguration<SessionSummaryData>
{
    /// <summary>The longest title: Catalog's own limit for a session's title.</summary>
    internal const int TitleMaxLength = 200;

    public void Configure(EntityTypeBuilder<SessionSummaryData> builder)
    {
        builder.ToTable("session_summaries");
        builder.HasKey(summary => summary.SessionId);
        builder.Property(summary => summary.SessionId).ValueGeneratedNever();
        builder.Property(summary => summary.Title).HasMaxLength(TitleMaxLength);
    }
}
