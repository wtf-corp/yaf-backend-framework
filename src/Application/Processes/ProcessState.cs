namespace YAF.Application.Processes;

/// <summary>
/// The base of a process manager's state (<c>04</c> §9): the data a <see cref="ProcessManager{TState}"/> keeps between the messages of one
/// process. The framework stores it as JSON in <c>yaf_process_state</c>, with the process type, the correlation key, the status and a
/// version, and saves it in the transaction of the message that changed it.
/// </summary>
/// <remarks>
/// Keep ids and small values, which the handlers read back with every message. Until the classification analyzer and retention cover process
/// state (M10, M12), a state with a classified or secret member fails the start.
/// </remarks>
public abstract class ProcessState;
