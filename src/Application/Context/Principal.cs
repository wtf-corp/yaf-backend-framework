using YAF.Core.Ids;

namespace YAF.Application.Context;

/// <summary>Who acts in a scope: an anonymous caller, a user, another service, or the service itself for a reason.</summary>
public sealed class Principal
{
    private static readonly IReadOnlyList<string> s_noMethods = Array.Empty<string>().AsReadOnly();

    private Principal(PrincipalKind kind, UserId? userId, string? name, IReadOnlyList<string>? authenticationMethods = null, string? authenticationContext = null)
    {
        Kind = kind;
        UserId = userId;
        Name = name;
        AuthenticationMethods = authenticationMethods ?? s_noMethods;
        AuthenticationContext = authenticationContext;
    }

    /// <summary>Gets the unauthenticated caller.</summary>
    public static Principal Anonymous { get; } = new(PrincipalKind.Anonymous, null, null);

    /// <summary>Gets the kind of principal.</summary>
    public PrincipalKind Kind { get; }

    /// <summary>Gets the user's id for a <see cref="PrincipalKind.User"/>; otherwise <see langword="null"/>.</summary>
    public UserId? UserId { get; }

    /// <summary>Gets the name of a service or the reason of a system principal; otherwise <see langword="null"/>.</summary>
    public string? Name { get; }

    /// <summary>
    /// Gets the methods by which a user or a service authenticated, as the token's <c>amr</c> claim names them (such as <c>pwd</c>, <c>otp</c> or
    /// <c>api-key</c>); empty unless the entry point gave them, as it does for a user's token or a service's API key. Step-up for privileged
    /// permissions is decided on them.
    /// </summary>
    public IReadOnlyList<string> AuthenticationMethods { get; }

    /// <summary>Gets the authentication context class of a user, as the token's <c>acr</c> claim names it; otherwise <see langword="null"/>.</summary>
    public string? AuthenticationContext { get; }

    /// <summary>Creates the principal of an authenticated user.</summary>
    /// <param name="id">The user's id.</param>
    public static Principal User(UserId id) => new(PrincipalKind.User, id, null);

    /// <summary>Creates the principal of an authenticated user, with how the user authenticated, as an entry point read it from the token.</summary>
    /// <param name="id">The user's id.</param>
    /// <param name="authenticationMethods">The methods by which the user authenticated (<c>amr</c>); the principal keeps a copy.</param>
    /// <param name="authenticationContext">The authentication context class (<c>acr</c>), or <see langword="null"/> when the token has none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="authenticationMethods"/> is <see langword="null"/>.</exception>
    public static Principal User(UserId id, IReadOnlyList<string> authenticationMethods, string? authenticationContext)
    {
        ArgumentNullException.ThrowIfNull(authenticationMethods);
        return new(PrincipalKind.User, id, null, authenticationMethods.ToArray().AsReadOnly(), authenticationContext);
    }

    /// <summary>Creates the principal of another service.</summary>
    /// <param name="name">The service's name; required.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty or white space.</exception>
    public static Principal Service(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(PrincipalKind.Service, null, name);
    }

    /// <summary>Creates the principal of another service, with how the service authenticated, as an entry point established it.</summary>
    /// <param name="name">The service's name; required.</param>
    /// <param name="authenticationMethods">The methods by which the service authenticated (<c>amr</c>), such as <c>api-key</c>; the principal keeps a copy.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="authenticationMethods"/> is <see langword="null"/>.</exception>
    public static Principal Service(string name, IReadOnlyList<string> authenticationMethods)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(authenticationMethods);
        return new(PrincipalKind.Service, null, name, authenticationMethods.ToArray().AsReadOnly());
    }

    /// <summary>Creates the principal of the service itself, acting for a reason that is audited, such as <c>cron:purge-retention</c>.</summary>
    /// <param name="reason">Why the service acts; required.</param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is null, empty or white space.</exception>
    public static Principal System(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(PrincipalKind.System, null, reason);
    }
}
