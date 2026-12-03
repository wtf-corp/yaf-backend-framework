using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Http.Authentication;

namespace Http.Tests.Authentication;

// 09 §3 and Q7 of plan 0018: the user id is a UUID version 8 over SHA-256 of a fixed namespace, the issuer's length, the issuer and the
// subject; a registered IUserIdResolver is asked first and cached; a token without a subject is refused; the service claim gives a service.
public sealed class UserIdTests
{
    private const string Issuer = "https://id.example.test/";
    private const string Subject = "user-0001";

    private readonly FakeTimeProvider _time = new();

    [Fact]
    public void SameSubject_TwoIssuers_GiveTwoIds()
    {
        var first = UserIdDerivation.Derive(Issuer, Subject);
        var second = UserIdDerivation.Derive("https://other.example.test/", Subject);

        first.Should().NotBe(second);
    }

    // Computed outside .NET from the namespace in UserIdDerivation. Apps store these ids: a change of this value is a breaking change.
    [Fact]
    public void Derivation_MatchesTheFixedVector()
    {
        var id = UserIdDerivation.Derive(Issuer, Subject);

        id.Should().Be(UserId.From(Guid.Parse("d0699ed9-7c2e-8a9a-b625-4c6c80dffcbf")));
    }

    [Fact]
    public void Derivation_IsAVersion8Uuid()
    {
        var id = UserIdDerivation.Derive(Issuer, "user-0002").Value;

        id.Version.Should().Be(8);
        id.Variant.Should().BeInRange(8, 11);
    }

    [Fact]
    public void IssuerAndSubject_CannotBeShiftedIntoEachOther()
    {
        var first = UserIdDerivation.Derive("https://id.example.test/a", "b");
        var second = UserIdDerivation.Derive("https://id.example.test/", "ab");

        first.Should().NotBe(second);
    }

    [Fact]
    public async Task Resolver_Wins()
    {
        var own = UserId.From(Guid.Parse("4b1f0c2e-6a3d-4e5f-8a7b-9c0d1e2f3a01"));
        var factory = Factory(new CountingResolver(own));

        var principal = await factory.CreateAsync(Token(), CancellationToken.None);

        principal!.UserId.Should().Be(own);
    }

    [Fact]
    public async Task Resolver_Null_FallsBack()
    {
        var factory = Factory(new CountingResolver(null));

        var principal = await factory.CreateAsync(Token(), CancellationToken.None);

        principal!.UserId.Should().Be(UserIdDerivation.Derive(Issuer, Subject));
    }

    [Fact]
    public async Task Resolver_IsCached()
    {
        var resolver = new CountingResolver(null);
        var factory = Factory(resolver);

        await factory.CreateAsync(Token(), CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(59));
        await factory.CreateAsync(Token(), CancellationToken.None);
        var cachedCalls = resolver.Calls;
        _time.Advance(TimeSpan.FromSeconds(2));
        await factory.CreateAsync(Token(), CancellationToken.None);

        cachedCalls.Should().Be(1);
        resolver.Calls.Should().Be(2);
    }

    [Fact]
    public async Task MissingSubject_IsRefused()
    {
        var factory = Factory(resolver: null);

        var principal = await factory.CreateAsync(Token(new Claim("name", "Attendee")), CancellationToken.None);

        principal.Should().BeNull();
    }

    [Fact]
    public async Task ServiceClaim_GivesAServicePrincipal()
    {
        var factory = Factory(resolver: null, service: "client_id");

        var principal = await factory.CreateAsync(Token(new Claim("sub", "svc-1", ClaimValueTypes.String, Issuer), new Claim("client_id", "billing", ClaimValueTypes.String, Issuer)), CancellationToken.None);

        principal!.Kind.Should().Be(PrincipalKind.Service);
        principal.Name.Should().Be("billing");
    }

    [Fact]
    public async Task UserToken_CarriesItsAuthenticationMethodsAndContext()
    {
        var factory = Factory(resolver: null);

        var principal = await factory.CreateAsync(
            Token(Sub(), new Claim("amr", "pwd", ClaimValueTypes.String, Issuer), new Claim("amr", "otp", ClaimValueTypes.String, Issuer), new Claim("acr", "urn:example:mfa", ClaimValueTypes.String, Issuer)),
            CancellationToken.None);

        principal!.Kind.Should().Be(PrincipalKind.User);
        principal.AuthenticationMethods.Should().Equal("pwd", "otp");
        principal.AuthenticationContext.Should().Be("urn:example:mfa");
    }

    [Fact]
    public async Task UnauthenticatedCaller_IsAnonymous()
    {
        var factory = Factory(resolver: null);

        var principal = await factory.CreateAsync(new ClaimsPrincipal(new ClaimsIdentity()), CancellationToken.None);

        principal.Should().BeSameAs(Principal.Anonymous);
    }

    private static Claim Sub() => new("sub", Subject, ClaimValueTypes.String, Issuer);

    private static ClaimsPrincipal Token(params Claim[] claims) =>
        new(new ClaimsIdentity(claims.Length == 0 ? [Sub()] : claims, authenticationType: "Bearer"));

    private PrincipalFactory Factory(IUserIdResolver? resolver, string? service = null)
    {
        var auth = new JwtAuthOptions();
        auth.Claims.Service = service;
        return new PrincipalFactory(Options.Create(auth), Options.Create(new PrivilegeCacheOptions()), _time, resolver);
    }

    private sealed class CountingResolver(UserId? result) : IUserIdResolver
    {
        public int Calls { get; private set; }

        public ValueTask<UserId?> ResolveAsync(ExternalIdentity identity, CancellationToken ct)
        {
            Calls++;
            return ValueTask.FromResult(result);
        }
    }
}
