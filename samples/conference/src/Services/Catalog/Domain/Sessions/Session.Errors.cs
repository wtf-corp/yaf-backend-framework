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

        /// <summary>The session is published, so it cannot be published again: code <c>catalog.session.already_published</c>.</summary>
        public static readonly ErrorDescriptor AlreadyPublished = Error.Conflict("The session is already published.");

        /// <summary>
        /// The session is cancelled or closed, so it cannot be published: code <c>catalog.session.not_publishable</c>.
        /// </summary>
        public static readonly ErrorDescriptor NotPublishable = Error.Conflict("Only a draft session can be published.");

        /// <summary>The session has a speaker with the same email address: code <c>catalog.session.speaker_duplicate</c>.</summary>
        public static readonly ErrorDescriptor SpeakerDuplicate = Error.Conflict("The session already has a speaker with this email address.");

        /// <summary>
        /// The session has as many speakers as its format takes (<see cref="SessionFormat.MaxSpeakers"/>): code
        /// <c>catalog.session.speaker_limit_exceeded</c>.
        /// </summary>
        public static readonly ErrorDescriptor SpeakerLimitExceeded = Error.Conflict("The session has as many speakers as its format takes.");

        /// <summary>The session is not published, so no seat can be reserved in it: code <c>catalog.session.not_open</c>.</summary>
        public static readonly ErrorDescriptor NotOpen = Error.Conflict("The session is not open for registration.");

        /// <summary>
        /// Every seat of the session is taken (<see cref="Session.Capacity"/>): code <c>catalog.session.seat_limit_exceeded</c>.
        /// </summary>
        public static readonly ErrorDescriptor SeatLimitExceeded = Error.Conflict("The session has no seat left.");

        /// <summary>
        /// The session is not published, so it cannot be cancelled: a draft, or a session already cancelled or closed. Code
        /// <c>catalog.session.not_cancellable</c>.
        /// </summary>
        public static readonly ErrorDescriptor NotCancellable = Error.Conflict("Only a published session can be cancelled.");

        /// <summary>
        /// The session is not a published session whose schedule has ended, so it cannot be closed: a draft, a session without a schedule
        /// or still running, or one already cancelled or closed. Code <c>catalog.session.not_finished</c>.
        /// </summary>
        public static readonly ErrorDescriptor NotFinished = Error.Conflict("Only a published session that has ended can be closed.");

        private Errors()
        {
        }
    }
}
