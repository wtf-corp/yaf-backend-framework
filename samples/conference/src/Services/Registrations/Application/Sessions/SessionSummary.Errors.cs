using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Application.Sessions;

public sealed partial record SessionSummary
{
    /// <summary>The errors of a session summary. Codes are <c>registrations.session_summary.&lt;field&gt;</c>.</summary>
    internal sealed class Errors : IErrorCatalog
    {
        /// <summary>No summary of the session is visible to the caller: code <c>registrations.session_summary.not_found</c>.</summary>
        public static readonly ErrorDescriptor NotFound = Error.NotFound("The session was not found.");

        private Errors()
        {
        }
    }
}
