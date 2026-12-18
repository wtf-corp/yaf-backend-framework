using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Configuration;

/// <summary>
/// Maps sessions to the table <c>sessions</c>, their speakers to the table <c>speakers</c> and their seats to the table <c>seats</c>. YAF's
/// conventions map the typed members (05 §1), name the columns and give each encrypted column its length (05 §6); this sets only what they
/// cannot know.
/// </summary>
#region entity-configuration
internal sealed class SessionDataConfiguration
    : IEntityTypeConfiguration<SessionData>, IEntityTypeConfiguration<SpeakerData>, IEntityTypeConfiguration<SeatData>
{
    /// <summary>The longest title; the create-session validator allows no longer one.</summary>
    internal const int TitleMaxLength = 200;

    /// <summary>The longest given name of a speaker, in clear; the encrypted column is longer.</summary>
    internal const int GivenNameMaxLength = 100;

    /// <summary>The longest family name of a speaker.</summary>
    internal const int FamilyNameMaxLength = 100;

    public void Configure(EntityTypeBuilder<SessionData> builder)
    {
        builder.ToTable("sessions");
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.Title).HasMaxLength(TitleMaxLength);
        builder.HasMany(session => session.SpeakerRows).WithOne().HasForeignKey("SessionId").IsRequired();
        builder.HasMany(session => session.SeatRows).WithOne().HasForeignKey("SessionId").IsRequired();
    }

    public void Configure(EntityTypeBuilder<SpeakerData> builder)
    {
        builder.ToTable("speakers");
        builder.Property(speaker => speaker.Id).ValueGeneratedNever();
        builder.Property(speaker => speaker.GivenNameProtected).HasMaxLength(GivenNameMaxLength);
        builder.Property(speaker => speaker.FamilyName).HasMaxLength(FamilyNameMaxLength);
    }

    // A registration holds at most one seat of a session, also when its request is delivered twice.
    public void Configure(EntityTypeBuilder<SeatData> builder)
    {
        builder.ToTable("seats");
        builder.Property(seat => seat.Id).ValueGeneratedNever();
        builder.HasIndex("SessionId", nameof(SeatData.RegistrationId)).IsUnique();
    }
}
#endregion
