namespace YAF.Application.Processes;

/// <summary>
/// Declares, in <see cref="ProcessManager{TState}.Correlate"/>, how each message a process manager handles names its process (<c>04</c> §9).
/// </summary>
public interface ICorrelationBuilder
{
    /// <summary>Declares the correlation key of <typeparamref name="TMessage"/>.</summary>
    /// <typeparam name="TMessage">A message type the process manager starts with or handles. Each type is declared once.</typeparam>
    /// <param name="key">
    /// Reads the key from the message, usually an id. It is stored as invariant text: a typed id and the <see cref="Guid"/> it wraps give the
    /// same key, in any culture.
    /// </param>
    /// <returns>The builder, to declare the next message type.</returns>
    /// <exception cref="InvalidOperationException">When the process manager is first used, if a type is declared twice.</exception>
    ICorrelationBuilder On<TMessage>(Func<TMessage, object> key)
        where TMessage : notnull;
}
