namespace YAF.Testing;

/// <summary>
/// Tags a test, or a class of tests, with the id of the control or security tenet it proves. The compliance tool reads these tags to
/// build the control matrix: control id, mechanism, test names, last result.
/// </summary>
/// <remarks>
/// A test that proves several controls carries the attribute once per control. It is a plain attribute, not a trait of a test
/// framework, so it works with any of them.
/// </remarks>
/// <example>
/// <code>
/// [Fact]
/// [Control("S1")]
/// [Control("C-AC-1")]
/// public void Request_WithoutAToken_IsRefused() { … }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ControlAttribute : Attribute
{
    /// <summary>Initializes a new instance for the control <paramref name="id"/>.</summary>
    /// <param name="id">The id of the control or tenet, for example <c>S1</c> or <c>C-AC-1</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="id"/> is empty or white space.</exception>
    public ControlAttribute(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
    }

    /// <summary>Gets the id of the control or tenet the test proves.</summary>
    public string Id { get; }
}
