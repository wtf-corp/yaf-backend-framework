using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Testing.Integration.Auth;

namespace Testing.Integration.Tests.Auth;

// No host and no container: the issuer, the grants and the client headers on their own (15 §3.2). The bearer path of a host is
// TestAuthTests'.
public sealed class TestAuthUnitTests : IDisposable
{
    private readonly TestAuth _auth = new();
    private readonly HttpClient _client = new();

    [Fact]
    public async Task Token_IsSignedWithAnAsymmetricKeyOfTheTestIssuer()
    {
        var token = Token(_client.As(UserId.New(), TenantId.New()));
        var metadata = await ReadMetadataAsync().ConfigureAwait(true);

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = _auth.Issuer,
            ValidAudience = _auth.Audience,
            IssuerSigningKeys = metadata.SigningKeys,
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
            RequireSignedTokens = true,
            RequireExpirationTime = true,
        }).ConfigureAwait(true);

        result.IsValid.Should().BeTrue(result.Exception?.Message);
        metadata.Issuer.Should().Be(_auth.Issuer);
    }

    [Fact]
    public async Task With_GrantsInTheTenantOnly()
    {
        var user = UserId.New();
        var (granted, other) = (TenantId.New(), TenantId.New());
        var view = Sessions()["view"];

        _auth.User(user).InTenant(granted).With(view);

        (await LookUpAsync(user, granted).ConfigureAwait(true)).Should().Equal(new PermissionGrant("sessions", "view"));
        (await LookUpAsync(user, other).ConfigureAwait(true)).Should().BeEmpty();
    }

    [Fact]
    public async Task Revoke_TakesThePermissionAway()
    {
        var user = UserId.New();
        var tenant = TenantId.New();
        var sessions = Sessions();
        var granted = _auth.User(user).InTenant(tenant).With(sessions.All);

        granted.Revoke(sessions["view"]);

        (await LookUpAsync(user, tenant).ConfigureAwait(true)).Should().Equal(new PermissionGrant("sessions", "manage"));
    }

    [Fact]
    public async Task Failing_MakesLookupsThrow()
    {
        _auth.Privileges.Failing = true;

        var lookup = () => LookUpAsync(UserId.New(), TenantId.New());

        await lookup.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true);
    }

    [Fact]
    public async Task Lookups_CountsTheCalls()
    {
        var user = UserId.New();
        var tenant = TenantId.New();

        await LookUpAsync(user, tenant).ConfigureAwait(true);
        await LookUpAsync(user, tenant).ConfigureAwait(true);

        _auth.Privileges.Lookups.Should().Be(2);
    }

    [Fact]
    public void As_SetsBearerAndTenantHeader()
    {
        var user = UserId.New();
        var tenant = TenantId.New();

        var client = _client.As(user, tenant);

        client.DefaultRequestHeaders.Authorization!.Scheme.Should().Be("Bearer");
        client.DefaultRequestHeaders.GetValues("X-Tenant-Id").Should().Equal(tenant.ToString());
        new JsonWebToken(Token(client)).Subject.Should().Be(user.Value.ToString());
    }

    [Fact]
    public void As_WithMethods_PutsAmrInTheToken()
    {
        var client = _client.As(UserId.New(), TenantId.New(), "pwd", "mfa");

        var methods = new JsonWebToken(Token(client)).Claims.Where(claim => claim.Type == "amr").Select(claim => claim.Value);

        methods.Should().Equal("pwd", "mfa");
    }

    public void Dispose() => _client.Dispose();

    private static Feature Sessions() => Feature.Define("sessions", Permission.Define("view"), Permission.Define("manage"));

    private static string Token(HttpClient client) => client.DefaultRequestHeaders.Authorization!.Parameter!;

    // Reads the issuer's metadata and keys as the bearer handler does, through the in-process back channel.
    private async Task<OpenIdConnectConfiguration> ReadMetadataAsync()
    {
        using var backChannel = new HttpClient(_auth.MetadataHandler, disposeHandler: false);
        return await OpenIdConnectConfigurationRetriever.GetAsync(
            $"{_auth.Issuer}.well-known/openid-configuration", new HttpDocumentRetriever(backChannel), CancellationToken.None).ConfigureAwait(true);
    }

    private async Task<IReadOnlySet<PermissionGrant>> LookUpAsync(UserId user, TenantId tenant) =>
        await _auth.Privileges.GetPermissionsAsync(Principal.User(user), tenant, CancellationToken.None).ConfigureAwait(true);
}
