using YAF.Core.Messaging;
using YAF.Core.Results;

namespace YAF.Application.Messaging;

/// <summary>
/// Handles an integration event received from another service (<c>06</c> §4). The consumer runtime runs each handler of a message in its
/// own scope and unit of work, together with the inbox row that removes duplicates of the same message.
/// </summary>
/// <typeparam name="TEvent">The integration event type handled.</typeparam>
/// <remarks>
/// <para>
/// <b>Who a handler runs as.</b> A handler never runs as the user named in the message. Authorization is decided on the actor, which is the
/// consuming service's own system principal. The initiator (<see cref="Context.IExecutionContext.Initiator"/>) names the user who started
/// the operation, by kind and id, for audit rows, stamps and correlation; it grants nothing, so a forged message cannot gain a user's
/// permissions. A handler is an entry point: it may work on repositories directly, or dispatch a request through <see cref="IDispatcher"/>,
/// and then only a <see cref="Authorization.SystemOnlyAttribute">[SystemOnly]</see> one; a
/// <see cref="Authorization.UserScopedAttribute">[UserScoped]</see> request is refused. A handler that needs the initiating user's present
/// rights asks <see cref="Authorization.IPrivilegeSource"/> for that user explicitly.
/// </para>
/// <para>
/// Delivery is at least once. The inbox removes duplicates of the same message only; a handler stays safe when different messages describe
/// the same fact. A failed result or an exception rolls the handler's work back and the message is delivered again; a result carrying
/// <see cref="MessagingErrors.Poison"/> dead-letters it at once. <see cref="ConsumerAttribute"/> gives the handler a stable consumer name.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// [Consumer("catalog.reserve-seat")]
/// internal sealed class ReserveSeatOnRegistration(ISessionRepository sessions) : IIntegrationEventHandler&lt;RegistrationSubmittedV1&gt;
/// {
///     public async ValueTask&lt;Result&gt; HandleAsync(RegistrationSubmittedV1 e, MessageContext context, CancellationToken ct) { … }
/// }
/// </code>
/// </example>
public interface IIntegrationEventHandler<in TEvent>
    where TEvent : IIntegrationEvent
{
    /// <summary>Handles <paramref name="e"/>.</summary>
    /// <param name="e">The event, read from the message's payload.</param>
    /// <param name="context">The message's id, type, consumer name, delivery count, time and partition key.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>Success, which acknowledges the message once every handler of it succeeded; or the errors that roll the work back.</returns>
    ValueTask<Result> HandleAsync(TEvent e, MessageContext context, CancellationToken ct);
}
