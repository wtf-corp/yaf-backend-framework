namespace YAF.Application.Jobs;

/// <summary>
/// Gives an <see cref="IJob"/> its stable name, which is stored on the job's row and finds its handler when the row is run (<c>07</c> §1).
/// Rows already stored keep the name, so the type can be renamed or moved safely and the name cannot.
/// </summary>
/// <remarks>The marker is not inherited: a derived job declares its own.</remarks>
/// <example>
/// <code language="csharp">
/// [Job("catalog.send-session-reminder")]
/// public sealed record SendSessionReminder(SessionId SessionId) : IJob;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class JobAttribute : Attribute
{
    /// <summary>Initializes a new instance.</summary>
    /// <param name="name">The job's name, for example <c>catalog.send-session-reminder</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public JobAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets the job's name.</summary>
    public string Name { get; }
}
