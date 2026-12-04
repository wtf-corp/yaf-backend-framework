using IntegrationTestApp;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The token attack suite on the test app's permission-checked endpoint (15 §5; plan 0018, T50). xUnit runs public classes only, and a public
// class cannot derive from the suite over the app's internal context (CA1515), so each test runs one of the suite's ten tests on a suite of
// its own, over a factory of its own as the other tests of the test app start theirs.
[Trait("Category", "Docker")]
public sealed class TestAppTokenAttacks
{
    [Fact]
    public Task NoToken_Is401Unauthenticated() => RunAsync(suite => suite.NoTokenIs401Unauthenticated());

    [Fact]
    public Task AlgNone_Is401AuthnFailed() => RunAsync(suite => suite.AlgNoneIs401AuthnFailed());

    [Fact]
    public Task OtherKey_Is401AuthnFailed() => RunAsync(suite => suite.OtherKeyIs401AuthnFailed());

    [Fact]
    public Task HmacWithPublicKey_Is401AuthnFailed() => RunAsync(suite => suite.HmacWithPublicKeyIs401AuthnFailed());

    [Fact]
    public Task WrongIssuer_Is401AuthnFailed() => RunAsync(suite => suite.WrongIssuerIs401AuthnFailed());

    [Fact]
    public Task WrongAudience_Is401AuthnFailed() => RunAsync(suite => suite.WrongAudienceIs401AuthnFailed());

    [Fact]
    public Task Expired_Is401AuthnFailed() => RunAsync(suite => suite.ExpiredIs401AuthnFailed());

    [Fact]
    public Task NotYetValid_Is401AuthnFailed() => RunAsync(suite => suite.NotYetValidIs401AuthnFailed());

    [Fact]
    public Task MissingSubject_Is401Unauthenticated() => RunAsync(suite => suite.MissingSubjectIs401Unauthenticated());

    [Fact]
    public Task Oversized_Is401AuthnFailed() => RunAsync(suite => suite.OversizedIs401AuthnFailed());

    private static async Task RunAsync(Func<Suite, Task> attack)
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        await attack(new Suite(factory)).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : TokenAttacks<Program, TestAppContext>(factory)
    {
        protected override string ProtectedPath => "/notes/export";
    }
}
