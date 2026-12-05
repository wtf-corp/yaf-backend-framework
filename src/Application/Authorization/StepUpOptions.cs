using System.ComponentModel.DataAnnotations;

namespace YAF.Application.Authorization;

/// <summary>
/// The authentication strength that a privileged permission requires, read from the keys under <c>Auth:StepUp</c> (<c>09</c> §3). While
/// both lists are empty, which is the default, no step-up is required. An ordinary permission is never affected.
/// </summary>
public sealed class StepUpOptions
{
    /// <summary>
    /// Gets the authentication methods (the token's <c>amr</c>, such as <c>mfa</c>) of which the actor's
    /// <see cref="Context.Principal.AuthenticationMethods"/> must contain at least one, read from the children of key
    /// <c>Auth:StepUp:RequiredAmr</c>. When empty, the methods are not checked.
    /// </summary>
    [Required]
    public IList<string> RequiredAmr { get; } = [];

    /// <summary>
    /// Gets the authentication context classes (the token's <c>acr</c>) of which the actor's <see cref="Context.Principal.AuthenticationContext"/>
    /// must be one, read from the children of key <c>Auth:StepUp:RequiredAcr</c>. When empty, the class is not checked.
    /// </summary>
    [Required]
    public IList<string> RequiredAcr { get; } = [];
}
