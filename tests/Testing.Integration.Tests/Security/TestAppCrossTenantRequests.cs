using IntegrationTestApp;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The cross-tenant request suite on the test app's permission-checked endpoints (15 §5; plan 0018, T51). xUnit runs public classes only,
// and a public class cannot derive from the suite over the app's internal context (CA1515), so each test runs one of the suite's tests on
// a suite of its own, as TestAppTokenAttacks does. No endpoint of the test app has a route tenant: the mismatch goes in the query
// parameter of the same name, which the framework checks as it checks the route value.
[Trait("Category", "Docker")]
public sealed class TestAppCrossTenantRequests
{
    [Fact]
    public Task NoTenant_IsRefused() => RunAsync(suite => suite.NoTenantIsRefused());

    [Fact]
    public Task MalformedTenant_IsRefused() => RunAsync(suite => suite.MalformedTenantIsRefused());

    [Fact]
    public Task ForeignTenant_IsRefused() => RunAsync(suite => suite.ForeignTenantIsRefused());

    [Fact]
    public Task RouteTenantMismatch_IsRefused() => RunAsync(suite => suite.RouteTenantMismatchIsRefused());

    [Fact]
    public async Task Suite_FindsEveryTenantScopedEndpoint()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        var endpoints = EndpointList.TenantScoped(factory.Services);

        endpoints.Select(endpoint => $"{endpoint.Method} {endpoint.Route.RawText}").Should()
            .BeEquivalentTo("GET /notes/{id:guid}", "GET /notes/export");
    }

    private static async Task RunAsync(Func<Suite, Task> attack)
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        await attack(new Suite(factory)).ConfigureAwait(true);
    }

    private static async Task<YafWebApplicationFactory<Program, TestAppContext>> StartAsync()
    {
        var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        return factory;
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : CrossTenantRequests<Program, TestAppContext>(factory);
}
