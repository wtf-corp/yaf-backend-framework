using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Messaging;
using YAF.Core.Messaging;
using YAF.Core.Results;

namespace YAF.Application.Registration;

/// <summary>
/// One handler of one integration event type, as an assembly's <see cref="IHandlerRegistry"/> lists it: the event type, the handler type,
/// its consumer name (<c>06</c> §4), and a typed call of the handler, so that the consumer runtime runs it without reflection.
/// </summary>
/// <remarks>
/// Created by the generated registry through <see cref="Create{TEvent, THandler}"/>. A handler of two event types is listed once per
/// event type, under one consumer name.
/// </remarks>
public sealed class IntegrationEventHandlerRegistration
{
    private readonly Func<IServiceProvider, object, MessageContext, CancellationToken, ValueTask<Result>> _invoke;

    private IntegrationEventHandlerRegistration(
        Type eventType,
        Type handlerType,
        string consumer,
        Func<IServiceProvider, object, MessageContext, CancellationToken, ValueTask<Result>> invoke)
    {
        EventType = eventType;
        HandlerType = handlerType;
        Consumer = consumer;
        _invoke = invoke;
    }

    /// <summary>Gets the integration event type the handler handles.</summary>
    public Type EventType { get; }

    /// <summary>Gets the handler type, registered as a scoped service of its own type.</summary>
    public Type HandlerType { get; }

    /// <summary>
    /// Gets the consumer name, the key of the handler's rows in <c>yaf_inbox</c>: the name in <see cref="ConsumerAttribute"/>, or the
    /// handler's type name without it.
    /// </summary>
    public string Consumer { get; }

    /// <summary>Lists <typeparamref name="THandler"/> as a handler of <typeparamref name="TEvent"/>.</summary>
    /// <typeparam name="TEvent">The integration event type.</typeparam>
    /// <typeparam name="THandler">The handler type, resolved from the scope by its own type.</typeparam>
    /// <param name="consumer">The consumer name.</param>
    /// <returns>The registration.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="consumer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="consumer"/> is empty or white space.</exception>
    public static IntegrationEventHandlerRegistration Create<TEvent, THandler>(string consumer)
        where TEvent : IIntegrationEvent
        where THandler : class, IIntegrationEventHandler<TEvent>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        return new IntegrationEventHandlerRegistration(typeof(TEvent), typeof(THandler), consumer, static (scope, integrationEvent, context, ct) =>
            integrationEvent is TEvent e
                ? scope.GetRequiredService<THandler>().HandleAsync(e, context, ct)
                : throw new ArgumentException(
                    $"The handler {typeof(THandler)} handles {typeof(TEvent)}, not {integrationEvent.GetType()}.", nameof(integrationEvent)));
    }

    /// <summary>Resolves the handler from <paramref name="scope"/> and runs it on <paramref name="integrationEvent"/>.</summary>
    /// <param name="scope">The services of the handler's own scope.</param>
    /// <param name="integrationEvent">The event, of type <see cref="EventType"/>.</param>
    /// <param name="context">The message's id, type, consumer name, delivery count, time and partition key.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>The handler's result.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="integrationEvent"/> is not of type <see cref="EventType"/>.</exception>
    public ValueTask<Result> InvokeAsync(IServiceProvider scope, object integrationEvent, MessageContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(integrationEvent);
        ArgumentNullException.ThrowIfNull(context);
        return _invoke(scope, integrationEvent, context, ct);
    }
}
