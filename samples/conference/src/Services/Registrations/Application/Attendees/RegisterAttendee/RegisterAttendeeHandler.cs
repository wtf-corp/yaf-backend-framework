using YAF.Application;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;

/// <summary>Registers the attendee and adds it to the repository; the unit of work stores it.</summary>
internal sealed class RegisterAttendeeHandler(IAttendeeRepository attendees)
    : IRequestHandler<RegisterAttendeeCommand, Result<RegisterAttendeeResponse>>
{
    public async ValueTask<Result<RegisterAttendeeResponse>> HandleAsync(RegisterAttendeeCommand request, CancellationToken ct)
    {
        var email = EmailAddress.Create(request.Email);
        if (email.IsFailure)
        {
            return email.Errors.ToArray();
        }

        var attendee = Attendee.Register(AttendeeId.New(), email.Value, request.GivenName, request.FamilyName, request.DietaryNote);
        if (attendee.IsFailure)
        {
            return attendee.Errors.ToArray();
        }

        await attendees.AddAsync(attendee.Value, ct).ConfigureAwait(false);
        return new RegisterAttendeeResponse(attendee.Value.Id);
    }
}
