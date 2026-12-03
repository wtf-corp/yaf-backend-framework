namespace YAF.Application.Input;

/// <summary>
/// Declares that a member of a request holds HTML, which the input guard is to pass through a markup sanitizer instead of only checking it
/// (<c>04</c> §3).
/// </summary>
/// <remarks>
/// The sanitizer comes with the adapter package <c>YAF.Markup.HtmlSanitizer</c>. Until it exists, a service that declares a request with a
/// <c>[Markup]</c> member, on the request or on a type the request holds, does not start. On a positional record the attribute may be put
/// on the parameter.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = true)]
public sealed class MarkupAttribute : Attribute;
