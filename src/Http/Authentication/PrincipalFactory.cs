using System.Security.Claims;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Http.Authentication;

/// <summary>
/// Turns the claims of a validated bearer token into the <see cref="Principal"/> of the request (<c>09</c> §3). A token without a subject
/// is refused. A token with the claim that <see cref="JwtClaimOptions.Service"/> names is a service's. Any other is a user's, whose id the
/// registered <see cref="IUserIdResolver"/> gives, or else <see cref="UserIdDerivation"/>. A request the API key scheme authenticated is its
/// <see cref="ApiKeyIdentity.Owner"/>, a user or a service, with <c>amr = api-key</c>.
/// </summary>
/// <remarks>
/// The resolver's answers are kept per issuer and subject for <see cref="PrivilegeCacheOptions.Lifetime"/>, at most
/// <see cref="PrivilegeCacheOptions.MaxEntries"/> of them; when it is full, the one stored first goes. One instance per service provider.
/// </remarks>
internal sealed class PrincipalFactory(
    IOptions<JwtAuthOptions> authOptions,
    IOptions<PrivilegeCacheOptions> cacheOptions,
    TimeProvider timeProvider,
    IUserIdResolver? resolver = null)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Issuer, string Subject), (UserId Id, DateTimeOffset Stored)> _resolved = [];

    /// <summary>
    /// Gets the principal of <paramref name="user"/>: <see cref="Principal.Anonymous"/> when it is not authenticated, otherwise a service
    /// or a user; <see langword="null"/> when its token has no subject, or its API key's owner is neither a user nor a service, and is refused.
    /// </summary>
    public async ValueTask<Principal?> CreateAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.Identity?.IsAuthenticated != true)
        {
            return Principal.Anonymous;
        }

        if (user.Identity is ApiKeyIdentity { Owner: var owner })
        {
            return owner switch
            {
                { Kind: PrincipalKind.User, UserId: { } ownerId } => Principal.User(ownerId, [ApiKeyIdentity.Method], authenticationContext: null),
                { Kind: PrincipalKind.Service, Name: { } name } => Principal.Service(name, [ApiKeyIdentity.Method]),
                _ => null,
            };
        }

        var claims = authOptions.Value.Claims;
        var subject = user.FindFirst(claims.Subject);
        if (string.IsNullOrEmpty(subject?.Value))
        {
            return null;
        }

        if (claims.Service is { } serviceClaim && user.FindFirst(serviceClaim)?.Value is { Length: > 0 } service)
        {
            return Principal.Service(service);
        }

        var id = await UserIdOfAsync(new ExternalIdentity(subject.Issuer, subject.Value, user), ct).ConfigureAwait(false);
        var methods = user.FindAll(claims.AuthenticationMethods).Select(claim => claim.Value).ToList();
        return Principal.User(id, methods, user.FindFirst(claims.AuthenticationContext)?.Value);
    }

    private async ValueTask<UserId> UserIdOfAsync(ExternalIdentity identity, CancellationToken ct)
    {
        if (resolver is null)
        {
            return UserIdDerivation.Derive(identity.Issuer, identity.Subject);
        }

        var key = (identity.Issuer, identity.Subject);
        var cache = cacheOptions.Value;
        lock (_lock)
        {
            if (_resolved.TryGetValue(key, out var entry) && timeProvider.GetUtcNow() - entry.Stored < cache.Lifetime)
            {
                return entry.Id;
            }
        }

        var id = await resolver.ResolveAsync(identity, ct).ConfigureAwait(false) ?? UserIdDerivation.Derive(identity.Issuer, identity.Subject);
        lock (_lock)
        {
            _resolved.Remove(key);
            if (_resolved.Count >= cache.MaxEntries)
            {
                _resolved.Remove(_resolved.MinBy(pair => pair.Value.Stored).Key);
            }

            _resolved[key] = (id, timeProvider.GetUtcNow());
        }

        return id;
    }
}
