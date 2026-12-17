using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Domain.Tests.Registrations;

// Stands in for the data class that the service's infrastructure declares for the memento; the domain tests reference no EF Core.
internal sealed class RegistrationMemento : Registration.IMemento
{
    public Guid Id { get; set; }

    public Guid Version { get; set; }

    public Guid TenantId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid CreatedBy { get; set; }

    public DateTimeOffset ModifiedAt { get; set; }

    public Guid ModifiedBy { get; set; }

    public bool IsErased { get; set; }

    public AttendeeId AttendeeId { get; set; }

    public SessionId SessionId { get; set; }

    public RegistrationStatus Status { get; set; }

    public string? Reason { get; set; }
}
