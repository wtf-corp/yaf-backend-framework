using YAF.Core.Results;

namespace YAF.Application.UnitOfWork;

/// <summary>
/// Runs the work of an entry point that is not a request (a consumed message, a job) in the scope's <see cref="IUnitOfWork"/>, so that it
/// behaves like a command: its changes and what its domain events' handlers write commit together or not at all (<c>04</c> §6).
/// </summary>
/// <remarks>Internal: YAF's entry-point runtimes use it through <see cref="Pipeline.EntryPointPipeline"/>; application code does not.</remarks>
internal sealed class UnitOfWorkScope
{
    private readonly IUnitOfWork _unitOfWork;

    public UnitOfWorkScope(IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _unitOfWork = unitOfWork;
    }

    /// <summary>Runs <paramref name="work"/> in a transaction and commits it when the work and its domain events succeed.</summary>
    /// <param name="work">The work; the unit of work may run it again after a transient store failure.</param>
    /// <param name="ct">Cancels the work and the transaction.</param>
    /// <returns>The result of the work, or the failure that rolled the transaction back.</returns>
    public ValueTask<Result> RunAsync(Func<CancellationToken, ValueTask<Result>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        return _unitOfWork.ExecuteAsync(work, ct);
    }
}
