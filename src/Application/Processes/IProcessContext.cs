using YAF.Core.Messaging;

namespace YAF.Application.Processes;

/// <summary>
/// The outputs of a process manager's handler (<c>04</c> §9). Nothing is written when the call is made: every output is written in the
/// transaction that saves the process's state, so a failed handler leaves none. The framework provides the implementation.
/// </summary>
public interface IProcessContext
{
    /// <summary>Publishes <paramref name="integrationEvent"/> through the outbox.</summary>
    /// <typeparam name="TEvent">The integration event type; it carries <c>[IntegrationEvent]</c>.</typeparam>
    /// <param name="integrationEvent">The event to publish.</param>
    void Publish<TEvent>(TEvent integrationEvent)
        where TEvent : IIntegrationEvent;

    /// <summary>Queues <paramref name="command"/> as a job that dispatches it as the service's system principal.</summary>
    /// <typeparam name="TResult">The command's result, which the job discards apart from its success.</typeparam>
    /// <param name="command">The command; its type is a registered <see cref="Authorization.SystemOnlyAttribute">[SystemOnly]</see> request.</param>
    /// <exception cref="InvalidOperationException">
    /// The command's type is not a registered <c>[SystemOnly]</c> request, or until M10 has a classified or secret member. Nothing is written.
    /// </exception>
    void Send<TResult>(ICommand<TResult> command);

    /// <summary>Requests <paramref name="timeout"/> for this process after <paramref name="delay"/>, as a job due then.</summary>
    /// <typeparam name="TTimeout">The timeout type; the process manager implements <see cref="IHandlesTimeout{TTimeout}"/> for it.</typeparam>
    /// <param name="timeout">The timeout message, handed back to the process when it is due.</param>
    /// <param name="delay">How long to wait; not negative.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="delay"/> is negative. Nothing is written.</exception>
    /// <exception cref="InvalidOperationException">
    /// The process manager does not implement <see cref="IHandlesTimeout{TTimeout}"/> for the timeout's runtime type. Nothing is written.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A string of <paramref name="timeout"/> holds a control character or invalid Unicode. Nothing is written.
    /// </exception>
    void RequestTimeout<TTimeout>(TTimeout timeout, TimeSpan delay)
        where TTimeout : notnull;

    /// <summary>Ends the process. Its later messages and timeouts are acknowledged and not handled.</summary>
    void Complete();
}
