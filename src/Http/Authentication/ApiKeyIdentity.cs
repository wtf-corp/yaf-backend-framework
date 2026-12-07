using System.Security.Claims;
using YAF.Application.Context;

namespace YAF.Http.Authentication;

/// <summary>
/// The identity of a request that the API key scheme authenticated (<c>09</c> §3): it carries the stored key's owner, which
/// <see cref="PrincipalFactory"/> makes the request's actor with <c>amr = api-key</c>. It holds no claim and nothing of the key.
/// </summary>
internal sealed class ApiKeyIdentity(Principal owner) : ClaimsIdentity(authenticationType: ApiKeyDefaults.Scheme)
{
    /// <summary>The authentication method of a caller that sent an API key.</summary>
    public const string Method = "api-key";

    /// <summary>The principal the key authenticates as: a user or a service.</summary>
    public Principal Owner { get; } = owner;

    /// <inheritdoc/>
    public override ClaimsIdentity Clone() => new ApiKeyIdentity(Owner);
}
