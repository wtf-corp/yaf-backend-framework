using YAF.Core.Results;

namespace YAF.Application.Processes;

/// <summary>
/// Marks <typeparamref name="TTimeout"/> as a timeout of the <see cref="ProcessManager{TState}"/> that implements this interface
/// (<c>04</c> §9). The handler requests it with <see cref="IProcessContext.RequestTimeout{TTimeout}"/>; the framework delivers it as a job
/// after the delay, to the process that requested it. A timeout of a completed process is not handled.
/// </summary>
/// <typeparam name="TTimeout">The timeout message type. It needs no correlation: the job carries the key of its process.</typeparam>
/// <remarks>
/// Every waiting step has a timeout, and its handler compensates explicitly: the framework rolls nothing back. Until the classification
/// analyzer and retention cover it (M10, M12), a timeout type with a classified or secret member fails the start.
/// </remarks>
public interface IHandlesTimeout<in TTimeout>
    where TTimeout : notnull
{
    /// <summary>Handles <paramref name="timeout"/> with the state of its process in <c>Data</c>.</summary>
    /// <param name="timeout">The timeout message, as the handler requested it.</param>
    /// <param name="context">Where the handler's outputs go: integration events, commands, timeouts and the end of the process.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>Success, which saves the state with the outputs; or the errors that roll the work back, after which the job is tried again.</returns>
    ValueTask<Result> HandleAsync(TTimeout timeout, IProcessContext context, CancellationToken ct);
}
