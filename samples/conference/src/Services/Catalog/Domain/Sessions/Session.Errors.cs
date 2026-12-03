using YAF.Core.Results;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

public sealed partial class Session
{
    /// <summary>The errors of a session. Codes are <c>catalog.session.&lt;field&gt;</c>.</summary>
    public sealed class Errors : IErrorCatalog
    {
        /// <summary>No session with the id is visible to the caller: code <c>catalog.session.not_found</c>.</summary>
        public static readonly ErrorDescriptor NotFound = Error.NotFound("The session was not found.");

        /// <summary>The title is empty or blank: code <c>catalog.session.title_required</c>.</summary>
        public static readonly ErrorDescriptor TitleRequired = Error.Validation("A session needs a title.");

        /// <summary>The capacity is below one: code <c>catalog.session.capacity_out_of_range</c>.</summary>
        public static readonly ErrorDescriptor CapacityOutOfRange = Error.Validation("A session needs room for at least one attendee.");

        /// <summary>The session is not a draft, so it cannot be published: code <c>catalog.session.already_published</c>.</summary>
        public static readonly ErrorDescriptor AlreadyPublished = Error.Conflict("The session is already published.");

        private Errors()
        {
        }
    }
}
