using YAF.Application;
using YAF.Core.Results;

namespace ParityApp.Probes;

// Each error probe fails with its kind's error; the others succeed, so the hosts answer 204.
internal sealed class ProbeHandler
    : IRequestHandler<UnauthenticatedProbe, Result>, IRequestHandler<ForbiddenProbe, Result>, IRequestHandler<NotFoundProbe, Result>,
        IRequestHandler<ConflictProbe, Result>, IRequestHandler<PreconditionFailedProbe, Result>, IRequestHandler<RateLimitedProbe, Result>,
        IRequestHandler<UnavailableProbe, Result>, IRequestHandler<FailureProbe, Result>, IRequestHandler<ValidationProbe, Result>,
        IRequestHandler<PermissionProbe, Result>, IRequestHandler<AnonymousProbe, Result>
{
    public ValueTask<Result> HandleAsync(UnauthenticatedProbe request, CancellationToken ct) => Fail(ProbeErrors.Unauthenticated);

    public ValueTask<Result> HandleAsync(ForbiddenProbe request, CancellationToken ct) => Fail(ProbeErrors.Forbidden);

    public ValueTask<Result> HandleAsync(NotFoundProbe request, CancellationToken ct) => Fail(ProbeErrors.NothingFound);

    public ValueTask<Result> HandleAsync(ConflictProbe request, CancellationToken ct) => Fail(ProbeErrors.Conflict);

    public ValueTask<Result> HandleAsync(PreconditionFailedProbe request, CancellationToken ct) => Fail(ProbeErrors.PreconditionFailed);

    public ValueTask<Result> HandleAsync(RateLimitedProbe request, CancellationToken ct) => Fail(ProbeErrors.RateLimited);

    public ValueTask<Result> HandleAsync(UnavailableProbe request, CancellationToken ct) => Fail(ProbeErrors.Unavailable);

    public ValueTask<Result> HandleAsync(FailureProbe request, CancellationToken ct) => Fail(ProbeErrors.Failure);

    public ValueTask<Result> HandleAsync(ValidationProbe request, CancellationToken ct) => ValueTask.FromResult(Result.Success());

    public ValueTask<Result> HandleAsync(PermissionProbe request, CancellationToken ct) => ValueTask.FromResult(Result.Success());

    public ValueTask<Result> HandleAsync(AnonymousProbe request, CancellationToken ct) => ValueTask.FromResult(Result.Success());

    private static ValueTask<Result> Fail(ErrorDescriptor error) => ValueTask.FromResult<Result>(error.ToError());
}
