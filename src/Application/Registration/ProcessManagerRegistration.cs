using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Processes;
using YAF.Core.Results;

namespace YAF.Application.Registration;

/// <summary>
/// One process manager (<c>04</c> §9), as an assembly's <see cref="IHandlerRegistry"/> lists it: its type, its state type, its name, the
/// messages it starts with and handles, its timeouts, and a typed call of <see cref="IProcessRouter"/> per message type, so that the
/// framework hands a message to its process without reflection.
/// </summary>
/// <remarks>
/// Created by the generated registry through <see cref="Create{TProcess, TState}"/>, then one <see cref="StartedBy{TMessage}"/>,
/// <see cref="Handles{TMessage}"/> or <see cref="HandlesTimeout{TTimeout}"/> per interface the process manager implements. Each of them
/// returns a new registration; a registration does not change once created.
/// </remarks>
public sealed class ProcessManagerRegistration
{
    private readonly Binder _binder;
    private readonly Dictionary<Type, Func<IServiceProvider, object, CancellationToken, ValueTask<Result>>> _invokers;

    private ProcessManagerRegistration(
        Binder binder,
        Type processType,
        Type stateType,
        string name,
        IReadOnlyList<Type> startMessageTypes,
        IReadOnlyList<Type> messageTypes,
        IReadOnlyList<Type> timeoutTypes,
        Dictionary<Type, Func<IServiceProvider, object, CancellationToken, ValueTask<Result>>> invokers)
    {
        _binder = binder;
        ProcessType = processType;
        StateType = stateType;
        Name = name;
        StartMessageTypes = startMessageTypes;
        MessageTypes = messageTypes;
        TimeoutTypes = timeoutTypes;
        _invokers = invokers;
    }

    /// <summary>Gets the process manager type.</summary>
    public Type ProcessType { get; }

    /// <summary>Gets the type of the state the process manager keeps between messages.</summary>
    public Type StateType { get; }

    /// <summary>
    /// Gets the process's name: the consumer name of the integration events it handles and the process type its state is stored under,
    /// <c>process:</c> and the type's namespace-qualified name unless the class carries a consumer name of its own.
    /// </summary>
    public string Name { get; }

    /// <summary>Gets the message types that start a process, in the order listed; each is also in <see cref="MessageTypes"/>.</summary>
    public IReadOnlyList<Type> StartMessageTypes { get; }

    /// <summary>Gets every message type the process manager starts with or handles, in the order listed; timeouts are not among them.</summary>
    public IReadOnlyList<Type> MessageTypes { get; }

    /// <summary>Gets the timeout types the process manager handles, in the order listed.</summary>
    public IReadOnlyList<Type> TimeoutTypes { get; }

    /// <summary>Lists <typeparamref name="TProcess"/> as a process manager named <paramref name="name"/>, with no messages yet.</summary>
    /// <typeparam name="TProcess">The process manager type.</typeparam>
    /// <typeparam name="TState">The state type of <typeparamref name="TProcess"/>.</typeparam>
    /// <param name="name">The process's name, such as <c>process:Registrations.Application.RegistrationProcess</c>.</param>
    /// <returns>The registration.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <example>
    /// <code language="csharp">
    /// ProcessManagerRegistration.Create&lt;RegistrationProcess, RegistrationProcess.State&gt;("process:Registrations.Application.RegistrationProcess")
    ///     .StartedBy&lt;RegistrationSubmitted&gt;()
    ///     .Handles&lt;SeatReservedV1&gt;()
    ///     .HandlesTimeout&lt;ReservationTimedOut&gt;();
    /// </code>
    /// </example>
    public static ProcessManagerRegistration Create<TProcess, TState>(string name)
        where TProcess : ProcessManager<TState>
        where TState : ProcessState, new()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new ProcessManagerRegistration(new Binder<TProcess>(), typeof(TProcess), typeof(TState), name, [], [], [], []);
    }

    /// <summary>Adds <typeparamref name="TMessage"/> as a message that starts a process.</summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <returns>A new registration with the message added.</returns>
    /// <exception cref="InvalidOperationException">The process manager does not implement <see cref="IStartedBy{TMessage}"/>, or the type is listed already.</exception>
    public ProcessManagerRegistration StartedBy<TMessage>()
        where TMessage : notnull =>
        With<TMessage>(typeof(IStartedBy<TMessage>), [.. StartMessageTypes, typeof(TMessage)], [.. MessageTypes, typeof(TMessage)], TimeoutTypes);

    /// <summary>Adds <typeparamref name="TMessage"/> as a message that continues a running process.</summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <returns>A new registration with the message added.</returns>
    /// <exception cref="InvalidOperationException">The process manager does not implement <see cref="IHandles{TMessage}"/>, or the type is listed already.</exception>
    public ProcessManagerRegistration Handles<TMessage>()
        where TMessage : notnull =>
        With<TMessage>(typeof(IHandles<TMessage>), StartMessageTypes, [.. MessageTypes, typeof(TMessage)], TimeoutTypes);

    /// <summary>Adds <typeparamref name="TTimeout"/> as a timeout of the process.</summary>
    /// <typeparam name="TTimeout">The timeout type.</typeparam>
    /// <returns>A new registration with the timeout added.</returns>
    /// <exception cref="InvalidOperationException">The process manager does not implement <see cref="IHandlesTimeout{TTimeout}"/>, or the type is listed already.</exception>
    public ProcessManagerRegistration HandlesTimeout<TTimeout>()
        where TTimeout : notnull =>
        With<TTimeout>(typeof(IHandlesTimeout<TTimeout>), StartMessageTypes, MessageTypes, [.. TimeoutTypes, typeof(TTimeout)]);

    /// <summary>Hands <paramref name="message"/> to its process through the <see cref="IProcessRouter"/> of <paramref name="scope"/>.</summary>
    /// <param name="scope">The services of the caller's scope, inside its unit of work.</param>
    /// <param name="message">A message or timeout of a type the registration lists.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>The router's result.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The registration does not list the type of <paramref name="message"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="scope"/> has no <see cref="IProcessRouter"/>.</exception>
    public ValueTask<Result> InvokeAsync(IServiceProvider scope, object message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(message);
        return _invokers.TryGetValue(message.GetType(), out var invoke)
            ? invoke(scope, message, ct)
            : throw new ArgumentException($"The process manager {ProcessType} does not handle {message.GetType()}.", nameof(message));
    }

    private ProcessManagerRegistration With<TMessage>(
        Type handlerInterface,
        IReadOnlyList<Type> startMessageTypes,
        IReadOnlyList<Type> messageTypes,
        IReadOnlyList<Type> timeoutTypes)
        where TMessage : notnull
    {
        if (!handlerInterface.IsAssignableFrom(ProcessType))
        {
            throw new InvalidOperationException($"The process manager {ProcessType} does not implement {handlerInterface}.");
        }

        var invokers = new Dictionary<Type, Func<IServiceProvider, object, CancellationToken, ValueTask<Result>>>(_invokers);
        if (!invokers.TryAdd(typeof(TMessage), _binder.Bind<TMessage>()))
        {
            throw new InvalidOperationException($"The process manager {ProcessType} lists {typeof(TMessage)} twice.");
        }

        return new ProcessManagerRegistration(_binder, ProcessType, StateType, Name, startMessageTypes, messageTypes, timeoutTypes, invokers);
    }

    /// <summary>Binds a message type to the router call of the process manager type, which only <see cref="Create{TProcess, TState}"/> knows.</summary>
    private abstract class Binder
    {
        public abstract Func<IServiceProvider, object, CancellationToken, ValueTask<Result>> Bind<TMessage>()
            where TMessage : notnull;
    }

    private sealed class Binder<TProcess> : Binder
        where TProcess : class
    {
        public override Func<IServiceProvider, object, CancellationToken, ValueTask<Result>> Bind<TMessage>() =>
            static (scope, message, ct) => scope.GetRequiredService<IProcessRouter>().RouteAsync<TProcess, TMessage>((TMessage)message, ct);
    }
}
