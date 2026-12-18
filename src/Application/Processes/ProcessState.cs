namespace YAF.Application.Processes;

/// <summary>
/// The base of a process manager's state (<c>04</c> §9): the data a <see cref="ProcessManager{TState}"/> keeps between the messages of one
/// process. The framework stores it as JSON in <c>yaf_process_state</c>, with the process type, the correlation key, the status and a
/// version, and saves it in the transaction of the message that changed it.
/// </summary>
/// <remarks>
/// <para>
/// Keep ids and small values, which the handlers read back with every message. The state is stored with its public properties and public
/// fields, and with the members that carry <c>[JsonInclude]</c>.
/// </para>
/// <para>
/// The start fails, naming the process manager and the member, for a state that has one of these members, at any depth:
/// </para>
/// <list type="bullet">
/// <item><description>
/// a member that is not public and carries neither <c>[JsonInclude]</c> nor <c>[JsonIgnore]</c>: it is never written, so it would be empty
/// with each message. Make it public or give it <c>[JsonInclude]</c>, or <c>[JsonIgnore]</c> when a public member stores it;
/// </description></item>
/// <item><description>a classified or secret member, until the classification analyzer and retention cover process state (M10, M12);</description></item>
/// <item><description>
/// a member whose stored content its declaration does not show: <see cref="object"/>, an interface or abstract type, a type that declares
/// derived types for JSON, extension data or JSON content, or a <c>[JsonConverter]</c> of its own;
/// </description></item>
/// <item><description>
/// a member that is stored and cannot be read back, through neither a setter nor a constructor. Give it a public setter, or
/// <c>[JsonIgnore]</c> when it is computed.
/// </description></item>
/// </list>
/// <para>
/// The start also fails for a process manager whose consumer name another process manager has, as the two would read and overwrite each
/// other's state, and when the handlers are registered for one whose consumer name an integration event handler has, as the two would share
/// the inbox key. Give each its own <c>[Consumer(name)]</c>. It fails, too, for a consumer name over 184 characters, for a message that is
/// neither a domain event nor an integration event, and for a host with a process manager and no state store (<c>UseProcessState</c>).
/// </para>
/// <para>
/// A known limit: the check reads the declared types. It cannot see a classification that only an override in a subclass declares, when a
/// member of the base type holds that subclass at run time. Classify a member where it is declared.
/// </para>
/// </remarks>
public abstract class ProcessState;
