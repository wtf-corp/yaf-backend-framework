using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Configuration;

/// <summary>
/// Maps sessions to the table <c>sessions</c>. YAF's conventions map the typed members (05 §1) and name the columns; this sets only what
/// they cannot know.
/// </summary>
#region entity-configuration
internal sealed class SessionDataConfiguration : IEntityTypeConfiguration<SessionData>
{
    /// <summary>The longest title; the create-session validator allows no longer one.</summary>
    internal const int TitleMaxLength = 200;

    public void Configure(EntityTypeBuilder<SessionData> builder)
    {
        builder.ToTable("sessions");
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.Title).HasMaxLength(TitleMaxLength);
    }
}
#endregion
