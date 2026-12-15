using YAF.Core.Results;

namespace YAF.Application.Processes;

/// <summary>
/// Marks <typeparamref name="TMessage"/> as a message that starts a process of the <see cref="ProcessManager{TState}"/> that implements
/// this interface (<c>04</c> §9): a domain event of the same context or an integration event of another. It creates the process when none
/// has the message's correlation key, and is handled as any other message of the process when one has.
/// </summary>
/// <typeparam name="TMessage">The message type, correlated in <see cref="ProcessManager{TState}.Correlate"/>.</typeparam>
public interface IStartedBy<in TMessage>
    where TMessage : notnull
{
    /// <summary>Handles <paramref name="message"/> with the state of its process in <c>Data</c>.</summary>
    /// <param name="message">The message that starts the process.</param>
    /// <param name="context">Where the handler's outputs go: integration events, commands, timeouts and the end of the process.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>Success, which saves the state with the outputs; or the errors that roll the message's work back and save nothing.</returns>
    ValueTask<Result> HandleAsync(TMessage message, IProcessContext context, CancellationToken ct);
}
