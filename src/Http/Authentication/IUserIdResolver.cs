using YAF.Core.Ids;

namespace YAF.Http.Authentication;

/// <summary>
/// Maps the external identity of a validated token to the app's own user id: the extension point for account linking and for moving users
/// to another identity provider (<c>09</c> §3). Optional: without one the user id is derived from the issuer and the subject.
/// </summary>
/// <remarks>
/// An app registers at most one, as a singleton. Its answer for an issuer and subject is kept for
/// <see cref="YAF.Application.Authorization.PrivilegeCacheOptions.Lifetime"/>, so a changed link takes effect within that time. An
/// exception it throws fails the request; it is not taken for a missing link.
/// </remarks>
public interface IUserIdResolver
{
    /// <summary>Gets the app's user id of <paramref name="identity"/>.</summary>
    /// <param name="identity">The issuer, subject and claims of the validated token.</param>
    /// <param name="ct">Cancels the lookup.</param>
    /// <returns>The app's user id, or <see langword="null"/> to use the id derived from the issuer and the subject.</returns>
    ValueTask<UserId?> ResolveAsync(ExternalIdentity identity, CancellationToken ct);
}
