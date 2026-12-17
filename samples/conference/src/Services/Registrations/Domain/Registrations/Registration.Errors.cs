using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Domain.Registrations;

public sealed partial class Registration
{
    /// <summary>The errors of a registration. Codes are <c>registrations.registration.&lt;field&gt;</c>.</summary>
    public sealed class Errors : IErrorCatalog
    {
        /// <summary>No registration with the id is visible to the caller: code <c>registrations.registration.not_found</c>.</summary>
        public static readonly ErrorDescriptor NotFound = Error.NotFound("The registration was not found.");

        /// <summary>
        /// <see cref="Lifecycle"/> has no transition for the trigger from the current status: code
        /// <c>registrations.registration.transition_not_allowed</c>. The arguments are <c>From</c>, the status, and <c>Trigger</c>.
        /// </summary>
        public static readonly ErrorDescriptor TransitionNotAllowed =
            Error.Conflict("A registration in status {From} cannot take the trigger {Trigger}.");

        private Errors()
        {
        }
    }
}
