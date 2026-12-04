using IntegrationTestApp;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.DependencyInjection;
using YAF.Http.Authorization;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The cross-tenant request suite on the test app's permission-checked endpoints (15 §5; plan 0018, T51). xUnit runs public classes only,
// and a public class cannot derive from the suite over the app's internal context (CA1515), so each test runs one of the suite's tests on
// a suite of its own, as TestAppTokenAttacks does. One endpoint of the test app has the tenant in its route, so the suite runs its route
// branch on it; on the others the mismatch goes in the query parameter of the same name, which the framework checks alike.
public sealed class TestAppCrossTenantRequests
{
    private const string Own = "01a24029-7c9a-79f1-8367-991e21e376e1";
    private const string Other = "01a24029-7c9a-79f1-8367-991e21e376e2";
    private const string Id = "00000000-0000-7000-8000-000000000001";

    [Fact]
    [Trait("Category", "Docker")]
    public Task NoTenant_IsRefused() => RunAsync(suite => suite.NoTenantIsRefused());

    [Fact]
    [Trait("Category", "Docker")]
    public Task MalformedTenant_IsRefused() => RunAsync(suite => suite.MalformedTenantIsRefused());

    [Fact]
    [Trait("Category", "Docker")]
    public Task ForeignTenant_IsRefused() => RunAsync(suite => suite.ForeignTenantIsRefused());

    [Fact]
    [Trait("Category", "Docker")]
    public Task RouteTenantMismatch_IsRefused() => RunAsync(suite => suite.RouteTenantMismatchIsRefused());

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Suite_FindsEveryTenantScopedEndpoint()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        var endpoints = EndpointList.TenantScoped(factory.Services);

        endpoints.Select(endpoint => $"{endpoint.Method} {endpoint.Route.RawText}").Should()
            .BeEquivalentTo("GET /notes/{id:guid}", "GET /notes/export", "GET /tenants/{tenantId:guid}/notes/{id:guid}");
    }

    [Theory]
    [InlineData(Other, null, $"/tenants/{Other}/notes/{Id}")]
    [InlineData(null, null, $"/tenants/{Own}/notes/{Id}")]
    [InlineData("not-a-tenant", null, $"/tenants/{Own}/notes/{Id}")]
    [InlineData(Own, Other, $"/tenants/{Other}/notes/{Id}")]
    public void Address_RouteWithTenant_BindsTheTenantOfTheCase(string? tenant, string? addressTenant, string expected)
    {
        var endpoint = Entry("/tenants/{tenantId:guid}/notes/{id:guid}");

        var address = EndpointList.Address(Binders(), endpoint, "tenantId", tenant, addressTenant, Own);

        address.Should().Be(expected);
    }

    [Fact]
    public void Address_RouteWithoutTenant_PutsTheAddressTenantInTheQuery()
    {
        var endpoint = Entry("/notes/{id:guid}");

        var address = EndpointList.Address(Binders(), endpoint, "tenantId", Own, Other, Own);

        address.Should().Be($"/notes/{Id}?tenantId={Other}");
    }

    private static EndpointList.Entry Entry(string route) =>
        new("GET", RoutePatternFactory.Parse(route), new RequirePermissionAttribute("notes", "view"), CrossTenant: false);

    private static TemplateBinderFactory Binders() =>
        new ServiceCollection().AddRouting().BuildServiceProvider().GetRequiredService<TemplateBinderFactory>();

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
