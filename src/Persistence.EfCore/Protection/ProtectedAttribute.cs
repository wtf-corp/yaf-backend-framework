namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Marks a member of a read-model row type that a query fills from the stored text of a protected member (<c>05</c> §6, Read models). The
/// query helpers <c>ToUnprotectedListAsync</c> and <c>FirstOrDefaultUnprotectedAsync</c> replace that text with the clear value.
/// </summary>
/// <remarks>
/// Materialise a row type with a marked member only through those helpers: any other way returns ciphertext, which analyzer <c>YAF5001</c>
/// refuses.
/// </remarks>
/// <example>
/// <code language="csharp">
/// internal sealed record SpeakerRow(SpeakerId Id, [property: Protected] string Email);
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ProtectedAttribute : Attribute;
