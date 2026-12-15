using YAF.Core.Results;

namespace YAF.Application.Processes;

/// <summary>
/// Hands a message to its process (<c>04</c> §9). Called by the adapters the handler registry's generator emits for each process manager;
/// application code does not call it. <c>AddYafJobs</c> registers it, and a host with a process manager and no router fails the start.
/// </summary>
public interface IProcessRouter
{
    /// <summary>
    /// Loads the process of <paramref name="message"/>'s correlation key under a row lock, creating it for a start message, runs the
    /// handler and saves the state, inside the caller's unit of work.
    /// </summary>
    /// <typeparam name="TProcess">The process manager, a <see cref="ProcessManager{TState}"/>.</typeparam>
    /// <typeparam name="TMessage">The message type, handled by <typeparamref name="TProcess"/>.</typeparam>
    /// <param name="message">The domain event or integration event.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>The handler's result; success for a message of an unknown or completed process, which is not handled.</returns>
    ValueTask<Result> RouteAsync<TProcess, TMessage>(TMessage message, CancellationToken ct)
        where TProcess : class
        where TMessage : notnull;
}
