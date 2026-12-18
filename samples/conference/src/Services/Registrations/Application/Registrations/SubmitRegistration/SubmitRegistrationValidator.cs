using YAF.Application.Validation;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.SubmitRegistration;

/// <summary>Checks the shape of <see cref="SubmitRegistrationCommand"/>: both ids are given. The handler checks that they are known.</summary>
internal sealed class SubmitRegistrationValidator : Validator<SubmitRegistrationCommand>
{
    public SubmitRegistrationValidator()
    {
        Rule(x => x.AttendeeId).NotEmpty(Errors.AttendeeRequired);
        Rule(x => x.SessionId).NotEmpty(Errors.SessionRequired);
    }

    /// <summary>The errors of the input of <see cref="SubmitRegistrationCommand"/>.</summary>
    internal sealed class Errors : IErrorCatalog
    {
        /// <summary>The attendee's id is missing or empty.</summary>
        public static readonly ErrorDescriptor AttendeeRequired = Error.Validation("A registration needs the id of its attendee.");

        /// <summary>The session's id is missing or empty.</summary>
        public static readonly ErrorDescriptor SessionRequired = Error.Validation("A registration needs the id of its session.");

        private Errors()
        {
        }
    }
}
