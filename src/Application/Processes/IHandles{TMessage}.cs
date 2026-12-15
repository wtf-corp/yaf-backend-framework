using YAF.Core.Results;

namespace YAF.Application.Processes;

/// <summary>
/// Marks <typeparamref name="TMessage"/> as a message that continues a running process of the <see cref="ProcessManager{TState}"/> that
/// implements this interface (<c>04</c> §9): a domain event of the same context or an integration event of another. A message for an
/// unknown or completed process is acknowledged, logged at Information and not handled.
/// </summary>
/// <typeparam name="TMessage">The message type, correlated in <see cref="ProcessManager{TState}.Correlate"/>.</typeparam>
/// <remarks>Delivery is at least once and messages may arrive late: a handler tolerates a duplicate and a message out of order.</remarks>
public interface IHandles<in TMessage>
    where TMessage : notnull
{
    /// <summary>Handles <paramref name="message"/> with the state of its process in <c>Data</c>.</summary>
    /// <param name="message">The message of the running process.</param>
    /// <param name="context">Where the handler's outputs go: integration events, commands, timeouts and the end of the process.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>Success, which saves the state with the outputs; or the errors that roll the message's work back and save nothing.</returns>
    ValueTask<Result> HandleAsync(TMessage message, IProcessContext context, CancellationToken ct);
}
