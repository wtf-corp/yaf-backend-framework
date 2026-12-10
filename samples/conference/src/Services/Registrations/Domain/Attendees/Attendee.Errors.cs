using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Domain.Attendees;

public sealed partial class Attendee
{
    /// <summary>The errors of an attendee. Codes are <c>registrations.attendee.&lt;field&gt;</c>.</summary>
    public sealed class Errors : IErrorCatalog
    {
        /// <summary>No attendee with the id is visible to the caller: code <c>registrations.attendee.not_found</c>.</summary>
        public static readonly ErrorDescriptor NotFound = Error.NotFound("The attendee was not found.");

        /// <summary>The given name is empty or blank: code <c>registrations.attendee.given_name_required</c>.</summary>
        public static readonly ErrorDescriptor GivenNameRequired = Error.Validation("An attendee needs a given name.");

        /// <summary>The family name is empty or blank: code <c>registrations.attendee.family_name_required</c>.</summary>
        public static readonly ErrorDescriptor FamilyNameRequired = Error.Validation("An attendee needs a family name.");

        private Errors()
        {
        }
    }
}
