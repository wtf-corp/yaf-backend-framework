using YAF.Application.UnitOfWork;
using YAF.Core.Results;

namespace YAF.Application.Errors;

/// <summary>The errors that <c>YAF.Application</c> itself reports.</summary>
public sealed class ApplicationErrors : IErrorCatalog
{
    /// <summary>
    /// The error of a request whose aggregate was changed by someone else since it was read (<see cref="ConcurrencyConflictException"/>):
    /// code <c>core.concurrency.conflict</c>, kind <see cref="ErrorKind.Conflict"/>.
    /// </summary>
    [ErrorCode("core.concurrency.conflict")]
    public static readonly ErrorDescriptor ConcurrencyConflict = Error.Conflict("The resource was changed by someone else. Reload it and try again.");

    /// <summary>
    /// The error of a request that needs a service that cannot be reached (<see cref="DependencyUnavailableException"/>): code
    /// <c>core.dependency.unavailable</c>, kind <see cref="ErrorKind.Unavailable"/>.
    /// </summary>
    [ErrorCode("core.dependency.unavailable")]
    public static readonly ErrorDescriptor DependencyUnavailable = Error.Unavailable("A service this request needs is not available. Try again later.");

    /// <summary>
    /// The error of a unit of work whose domain events kept raising further events beyond its depth limit (<see cref="IUnitOfWork"/>):
    /// code <c>core.unit_of_work.event_depth_exceeded</c>, kind <see cref="ErrorKind.Failure"/>, placeholder <c>{Limit}</c> for the number
    /// of rounds.
    /// </summary>
    [ErrorCode("core.unit_of_work.event_depth_exceeded")]
    public static readonly ErrorDescriptor DomainEventDepthExceeded = Error.Failure("Domain events kept raising further events beyond the limit of {Limit} rounds.");

    /// <summary>
    /// The error of a request that ran past its limit (<see cref="Pipeline.TimeoutAttribute"/> or
    /// <see cref="Pipeline.PipelineOptions.DefaultTimeout"/>) and was cancelled by it, not by the caller: code <c>core.request.timeout</c>,
    /// kind <see cref="ErrorKind.Unavailable"/>.
    /// </summary>
    [ErrorCode("core.request.timeout")]
    public static readonly ErrorDescriptor RequestTimeout = Error.Unavailable("The request took too long and was stopped. Try again later.");

    /// <summary>
    /// The error of a request whose expected version, for example from <c>If-Match</c>, is not the aggregate's current one: the handler
    /// returns it when <see cref="Domain.AggregateVersion.Matches"/> is <see langword="false"/>. Code
    /// <c>core.concurrency.version_mismatch</c>, kind <see cref="ErrorKind.PreconditionFailed"/>.
    /// </summary>
    [ErrorCode("core.concurrency.version_mismatch")]
    public static readonly ErrorDescriptor VersionMismatch = Error.PreconditionFailed("The resource has changed since you read it. Reload it and try again.");

    /// <summary>
    /// The error of a list request whose cursor is forged or belongs to another list, for example one with another sort
    /// (<see cref="InvalidCursorException"/>): code <c>core.paging.invalid_cursor</c>, kind <see cref="ErrorKind.Validation"/>.
    /// </summary>
    [ErrorCode("core.paging.invalid_cursor")]
    public static readonly ErrorDescriptor InvalidCursor = Error.Validation("The cursor does not belong to this list. Start again from the first page.");

    private ApplicationErrors()
    {
    }
}
