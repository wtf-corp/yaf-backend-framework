using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.Configuration;

/// <summary>
/// Maps registrations to the table <c>registrations</c>. YAF's conventions map the typed ids and the status, name the columns and map the
/// tenant, the version and the stamps (05 §1–2); this sets only what they cannot know: the reason's length and the index over
/// <c>(tenant_id, session_id, status)</c> through which the fan-out after a cancelled session lists the open registrations of that session.
/// </summary>
internal sealed class RegistrationConfiguration : IEntityTypeConfiguration<RegistrationData>
{
    /// <summary>The longest reason: an error code, as long as a business event's code may be.</summary>
    internal const int ReasonMaxLength = 100;

    public void Configure(EntityTypeBuilder<RegistrationData> builder)
    {
        builder.ToTable("registrations");
        builder.Property(registration => registration.Id).ValueGeneratedNever();
        builder.Property(registration => registration.Reason).HasMaxLength(ReasonMaxLength);
        builder.HasIndex(registration => new { registration.TenantId, registration.SessionId, registration.Status });
    }
}
