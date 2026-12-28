using YAF.Core.Results;

namespace YAF.Testing.Integration.Http;

/// <summary>
/// The routes of the parity application that every host of it maps alike (<c>08</c> §7 item 1; <c>15</c> §6), whatever its HTTP style,
/// and that <see cref="HttpParity{TEntryPoint, TDbContext}"/> sends its requests to.
/// </summary>
/// <remarks>
/// The items are <see cref="Items"/> (<c>POST</c> creates, <c>GET</c> lists by cursor) and <see cref="Item"/> (<c>GET</c>, <c>PUT</c> with
/// <c>If-Match</c>, <c>PATCH</c> with a merge patch, <c>DELETE</c>); <see cref="Submissions"/> creates an item under an
/// <c>Idempotency-Key</c>. Each probe is a <c>POST</c> without a body that fails with the error of its kind
/// (<see cref="ErrorProbe"/>), except <see cref="ValidationProbe"/> and <see cref="PermissionProbe"/>, which take a body, and
/// <see cref="AnonymousProbe"/>, a <c>GET</c> that needs no token. A host of a new style maps these routes over the same test application,
/// and the suite runs against it unchanged.
/// </remarks>
public static class HttpParityRoutes
{
    /// <summary>The collection of items: <c>POST</c> creates one, <c>GET</c> lists them.</summary>
    public const string Items = "/items";

    /// <summary>One item, by its id: <c>GET</c>, <c>PUT</c> with <c>If-Match</c>, <c>PATCH</c> and <c>DELETE</c>. See <see cref="ItemOf"/>.</summary>
    public const string Item = "/items/{id}";

    /// <summary>Creates an item under the caller's <c>Idempotency-Key</c>, with <c>POST</c>.</summary>
    public const string Submissions = "/submissions";

    /// <summary>Fails with an error of kind <see cref="ErrorKind.Unauthenticated"/>.</summary>
    public const string UnauthenticatedProbe = "/probes/unauthenticated";

    /// <summary>Fails with an error of kind <see cref="ErrorKind.Forbidden"/>.</summary>
    public const string ForbiddenProbe = "/probes/forbidden";

    /// <summary>Fails with an error of kind <see cref="ErrorKind.NotFound"/>.</summary>
    public const string NotFoundProbe = "/probes/not-found";

    /// <summary>Fails with an error of kind <see cref="ErrorKind.Conflict"/>.</summary>
    public const string ConflictProbe = "/probes/conflict";

    /// <summary>Fails with an error of kind <see cref="ErrorKind.PreconditionFailed"/>.</summary>
    public const string PreconditionFailedProbe = "/probes/precondition-failed";

    /// <summary>Fails with an error of kind <see cref="ErrorKind.RateLimited"/>.</summary>
    public const string RateLimitedProbe = "/probes/rate-limited";

    /// <summary>Fails with an error of kind <see cref="ErrorKind.Unavailable"/>.</summary>
    public const string UnavailableProbe = "/probes/unavailable";

    /// <summary>Fails with an error of kind <see cref="ErrorKind.Failure"/>.</summary>
    public const string FailureProbe = "/probes/failure";

    /// <summary>Takes a body with a <c>name</c> and a <c>count</c>; an empty name and a count below one are each a validation error.</summary>
    public const string ValidationProbe = "/probes/validation";

    /// <summary>Takes a body with a <c>name</c>; its request needs a permission, which the edge checks before the body is bound.</summary>
    public const string PermissionProbe = "/probes/permission";

    /// <summary>Answers <c>GET</c> without a token.</summary>
    public const string AnonymousProbe = "/probes/anonymous";

    /// <summary>Gets the path of the item with <paramref name="id"/>, the route <see cref="Item"/>.</summary>
    /// <param name="id">The item's id, as the host returned it.</param>
    /// <returns>The path, for example <c>/items/0193…</c>.</returns>
    public static string ItemOf(string id) => $"{Items}/{id}";

    /// <summary>Gets the path of the probe that fails with an error of <paramref name="kind"/>.</summary>
    /// <param name="kind">An error kind other than <see cref="ErrorKind.Validation"/>, whose probe is <see cref="ValidationProbe"/>.</param>
    /// <returns>The path of the probe.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is <see cref="ErrorKind.Validation"/> or not a kind.</exception>
    public static string ErrorProbe(ErrorKind kind) => kind switch
    {
        ErrorKind.Unauthenticated => UnauthenticatedProbe,
        ErrorKind.Forbidden => ForbiddenProbe,
        ErrorKind.NotFound => NotFoundProbe,
        ErrorKind.Conflict => ConflictProbe,
        ErrorKind.PreconditionFailed => PreconditionFailedProbe,
        ErrorKind.RateLimited => RateLimitedProbe,
        ErrorKind.Unavailable => UnavailableProbe,
        ErrorKind.Failure => FailureProbe,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only the eight kinds other than Validation have an error probe."),
    };
}
