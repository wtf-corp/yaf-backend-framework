namespace YAF.Application.Processes;

/// <summary>
/// A process that spans several messages and takes time (<c>04</c> §9). It routes: it reacts to the messages it implements
/// <see cref="IStartedBy{TMessage}"/>, <see cref="IHandles{TMessage}"/> and <see cref="IHandlesTimeout{TTimeout}"/> for, keeps its
/// <see cref="Data"/> between them, and answers through <see cref="IProcessContext"/>. Decisions stay in aggregates.
/// </summary>
/// <typeparam name="TState">The state kept between the messages of one process.</typeparam>
/// <remarks>
/// The handler registry's generator finds the process manager; the framework loads its state by the correlation key under a row lock, and
/// saves it in the transaction of the domain event's command or with the inbox record of the integration event. Compensation is explicit code
/// in the handler of the failure or the timeout.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class RegistrationProcess : ProcessManager&lt;RegistrationProcess.State&gt;,
///     IStartedBy&lt;RegistrationSubmitted&gt;, IHandles&lt;SeatReservedV1&gt;, IHandlesTimeout&lt;ReservationTimedOut&gt;
/// {
///     public sealed class State : ProcessState { public Guid RegistrationId { get; set; } }
///
///     protected override void Correlate(ICorrelationBuilder c) => c
///         .On&lt;RegistrationSubmitted&gt;(e =&gt; e.RegistrationId)
///         .On&lt;SeatReservedV1&gt;(e =&gt; e.RegistrationId);
///
///     public ValueTask&lt;Result&gt; HandleAsync(RegistrationSubmitted e, IProcessContext ctx, CancellationToken ct)
///     {
///         Data.RegistrationId = e.RegistrationId.Value;
///         ctx.Publish(new ReserveSeatRequestedV1(e.SessionId.Value, e.RegistrationId.Value));
///         ctx.RequestTimeout(new ReservationTimedOut(e.RegistrationId.Value), TimeSpan.FromMinutes(10));
///         return ValueTask.FromResult(Result.Success());
///     }
///     // other handlers…
/// }
/// </code>
/// </example>
public abstract class ProcessManager<TState>
    where TState : ProcessState, new()
{
    private CorrelationMap? _correlation;

    /// <summary>Gets the state of the process being handled: new for a start message, else as the last message saved it.</summary>
    protected TState Data { get; private set; } = new();

    /// <summary>Gets the correlation keys declared in <see cref="Correlate"/>, built on first use.</summary>
    internal CorrelationMap Correlation => _correlation ??= CorrelationMap.Build(Correlate);

    /// <summary>Gets or sets <see cref="Data"/>; the router restores and saves the state through it.</summary>
    internal TState CurrentState
    {
        get => Data;
        set => Data = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Declares the correlation key of every message type the process manager starts with or handles.</summary>
    /// <param name="c">The builder; call <see cref="ICorrelationBuilder.On{TMessage}"/> once per message type.</param>
    protected abstract void Correlate(ICorrelationBuilder c);
}
