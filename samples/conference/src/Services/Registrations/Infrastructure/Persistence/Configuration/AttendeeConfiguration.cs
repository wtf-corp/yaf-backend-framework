using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.Configuration;

/// <summary>
/// Maps attendees to the table <c>attendees</c>. YAF's conventions map the typed members (05 §1), name the columns and give each encrypted
/// column, the email's among them, its length (05 §6); this sets only what they cannot know. The lengths are those the register-attendee
/// validator allows.
/// </summary>
internal sealed class AttendeeConfiguration : IEntityTypeConfiguration<AttendeeData>
{
    /// <summary>The longest given name, in clear; the encrypted column is longer.</summary>
    internal const int GivenNameMaxLength = 100;

    /// <summary>The longest family name.</summary>
    internal const int FamilyNameMaxLength = 100;

    /// <summary>The longest dietary note, in clear; the encrypted column is longer.</summary>
    internal const int DietaryNoteMaxLength = 500;

    public void Configure(EntityTypeBuilder<AttendeeData> builder)
    {
        builder.ToTable("attendees");
        builder.Property(attendee => attendee.Id).ValueGeneratedNever();
        builder.Property(attendee => attendee.GivenNameProtected).HasMaxLength(GivenNameMaxLength);
        builder.Property(attendee => attendee.FamilyName).HasMaxLength(FamilyNameMaxLength);
        builder.Property(attendee => attendee.DietaryNoteProtected).HasMaxLength(DietaryNoteMaxLength);
    }
}
