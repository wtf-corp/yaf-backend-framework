namespace YAF.Infrastructure.Processes;

/// <summary>One row of <c>yaf_process_state</c> (04 §9): a process of one process manager, as <see cref="IProcessStateStore"/> returned it
/// under its row lock. The router changes <see cref="Data"/> and <see cref="Status"/> and hands it back to
/// <see cref="IProcessStateStore.Save"/>.</summary>
/// <param name="Type">The consumer name of the process manager.</param>
/// <param name="Key">The correlation key as invariant text, unique for the type within a tenant.</param>
/// <param name="Data">The process's state as JSON.</param>
/// <param name="Status"><see cref="Active"/> or <see cref="Completed"/>.</param>
/// <param name="Version">How many times the process was saved when the row was read; 0 for one just created.</param>
public sealed record StoredProcess(string Type, string Key, string Data, string Status, int Version)
{
    /// <summary>The status of a process that handles messages.</summary>
    public const string Active = "active";

    /// <summary>The status of a process that ended; its later messages and timeouts are not handled.</summary>
    public const string Completed = "completed";

    /// <summary>Gets the consumer name of the process manager.</summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/> or empty.</exception>
    public string Type { get; } = string.IsNullOrEmpty(Type) ? throw new ArgumentException("A process has a type.", nameof(Type)) : Type;

    /// <summary>Gets the correlation key.</summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/> or empty.</exception>
    public string Key { get; } = string.IsNullOrEmpty(Key) ? throw new ArgumentException("A process has a key.", nameof(Key)) : Key;

    /// <summary>Gets the process's state as JSON. It may hold classified values: it is never logged.</summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/> or empty.</exception>
    public string Data { get; init => field = RequireData(value); } = RequireData(Data);

    /// <summary>Gets <see cref="Active"/> or <see cref="Completed"/>.</summary>
    /// <exception cref="ArgumentException">The value is neither.</exception>
    public string Status { get; init => field = RequireStatus(value); } = RequireStatus(Status);

    /// <summary>Gets how many times the process was saved when the row was read. <see cref="IProcessStateStore.Save"/> stores one more.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int Version { get; } = Version >= 0 ? Version : throw new ArgumentOutOfRangeException(nameof(Version));

    /// <summary>Gives the <see cref="Type"/> only, so that neither the data nor the key reaches a log.</summary>
    /// <returns>The type.</returns>
    public override string ToString() => Type;

    private static string RequireData(string data) =>
        string.IsNullOrEmpty(data) ? throw new ArgumentException("A process has data.", nameof(data)) : data;

    private static string RequireStatus(string status) =>
        status is Active or Completed ? status : throw new ArgumentException("A process is active or completed.", nameof(status));
}
