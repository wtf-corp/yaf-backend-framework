using System.Security.Claims;

namespace YAF.Http.Authentication;

/// <summary>
/// The caller of a request as a validated bearer token names it: the token's issuer, its subject and all its claims (<c>09</c> §3). It is
/// what an <see cref="IUserIdResolver"/> maps to the app's own user id.
/// </summary>
/// <remarks>
/// The subject identifies a person at the identity provider and is personal data: an app keeps it only where it links accounts, and
/// never logs it.
/// </remarks>
/// <param name="Issuer">The issuer of the token, exactly as the token states it and as its validation accepted it.</param>
/// <param name="Subject">The subject of the token, read from the claim that <see cref="JwtClaimOptions.Subject"/> names.</param>
/// <param name="Claims">The claims of the validated token, unmapped.</param>
public sealed record ExternalIdentity(string Issuer, string Subject, ClaimsPrincipal Claims);
