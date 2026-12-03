using System.Security.Claims;
using YAF.Core.Ids;
using YAF.Http.Authentication;
using YAF.Testing.Integration.Auth;

namespace Testing.Integration.Tests.Auth;

// The factory's IUserIdResolver on its own (plan 0018, T90): a test token's subject is the user id a test grants to; any other issuer's
// tokens are the app's resolver's to map.
public sealed class TestUserIdResolverTests
{
    private readonly TestAuth _auth = new();

    [Fact]
    public async Task TestIssuerSubject_IsItsUserId()
    {
        var user = UserId.New();
        var resolver = _auth.UserIdResolver(appResolver: new FixedResolver(UserId.New()));

        var resolved = await resolver.ResolveAsync(Identity(_auth.Issuer, user.Value.ToString()), CancellationToken.None).ConfigureAwait(true);

        resolved.Should().Be(user);
    }

    [Fact]
    public async Task OtherIssuer_GoesToTheAppsResolver()
    {
        var linked = UserId.New();
        var resolver = _auth.UserIdResolver(appResolver: new FixedResolver(linked));

        var resolved = await resolver.ResolveAsync(Identity("https://other.example.test/", UserId.New().Value.ToString()), CancellationToken.None)
            .ConfigureAwait(true);

        resolved.Should().Be(linked);
    }

    private static ExternalIdentity Identity(string issuer, string subject) => new(issuer, subject, new ClaimsPrincipal());

    private sealed class FixedResolver(UserId user) : IUserIdResolver
    {
        public ValueTask<UserId?> ResolveAsync(ExternalIdentity identity, CancellationToken ct) => ValueTask.FromResult<UserId?>(user);
    }
}
