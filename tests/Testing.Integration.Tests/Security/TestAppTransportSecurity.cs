using IntegrationTestApp;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The transport security suite on the test app (15 §5; plan 0038, T51 and T63). The app calls AddCors() and lists no origin, so the preflight case
// meets the policy and not its absence. xUnit runs public classes only, and a public class cannot derive from the suite over the app's
// internal context (CA1515), so each test runs one of the suite's tests on a suite of its own, as TestAppCrossTenantRequests does.
public sealed class TestAppTransportSecurity
{
    [Fact]
    [Trait("Category", "Docker")]
    public Task EveryEndpoint_SendsTheSecurityHeaders() => RunAsync(suite => suite.EveryEndpointSendsTheSecurityHeaders());

    [Fact]
    [Trait("Category", "Docker")]
    public Task APreflightFromAnUnlistedOrigin_IsRefused() => RunAsync(suite => suite.APreflightFromAnUnlistedOriginIsRefused());

    [Fact]
    [Trait("Category", "Docker")]
    public Task NoForwardedHeaderIsTrustedByDefault() => RunAsync(suite => suite.NoForwardedHeaderIsTrustedByDefault());

    [Fact]
    [Trait("Category", "Docker")]
    public Task HstsOutsideDevelopment() => RunAsync(suite => suite.HstsOutsideDevelopment());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory)).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : TransportSecurity<Program, TestAppContext>(factory);
}
