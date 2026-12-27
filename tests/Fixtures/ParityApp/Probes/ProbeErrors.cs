using YAF.Core.Results;

namespace ParityApp.Probes;

// One error per kind for the probes, and the two errors of ValidationProbe.
internal abstract class ProbeErrors : IErrorCatalog
{
    public static readonly ErrorDescriptor Unauthenticated = Error.Unauthenticated("The probe is unauthenticated.");
    public static readonly ErrorDescriptor Forbidden = Error.Forbidden("The probe is forbidden.");
    public static readonly ErrorDescriptor NothingFound = Error.NotFound("The probe found nothing.");
    public static readonly ErrorDescriptor Conflict = Error.Conflict("The probe conflicts.");
    public static readonly ErrorDescriptor PreconditionFailed = Error.PreconditionFailed("The probe's precondition failed.");
    public static readonly ErrorDescriptor RateLimited = Error.RateLimited("The probe is rate limited.");
    public static readonly ErrorDescriptor Unavailable = Error.Unavailable("The probe is unavailable.");
    public static readonly ErrorDescriptor Failure = Error.Failure("The probe failed.");
    public static readonly ErrorDescriptor NameRequired = Error.Validation("A name is required.");
    public static readonly ErrorDescriptor CountNotPositive = Error.Validation("The count must be above zero.");
}
