using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using YAF.Application.Authorization;
using YAF.Core.Ids;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace Testing.Integration.Tests.Context;

// The test app's endpoint /context answers with the execution context its request runs with, which the app derives from the token and
// the tenant header that client.As sets. The host adds no context of its own: a request without a token runs as anonymous.
public sealed class RequestContextTests
{
    [Fact]
    [Trait("Category", "Docker")]
    public async Task Request_As_RunsWithThatContext()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var (user, tenant) = (UserId.New(), factory.NewTenant());
        factory.Auth.User(user).InTenant(tenant).With(TestAppCapabilities.Notes["view"]);
        using var client = factory.CreateClient().As(user, tenant);

        var context = await GetContextAsync(client).ConfigureAwait(true);

        context.Should().Be($"User|{user}|{tenant}|http");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Request_AsWithoutTenant_HasNoTenant()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var user = UserId.New();
        using var client = factory.CreateClient().As(user);

        var context = await GetContextAsync(client).ConfigureAwait(true);

        context.Should().Be($"User|{user}||http");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task As_Twice_UsesTheLatest()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var (user, tenant) = (UserId.New(), factory.NewTenant());
        factory.Auth.User(user).InTenant(tenant).With(TestAppCapabilities.Notes["view"]);
        using var client = factory.CreateClient().As(UserId.New(), factory.NewTenant()).As(user, tenant);

        var context = await GetContextAsync(client).ConfigureAwait(true);

        context.Should().Be($"User|{user}|{tenant}|http");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task RequestWithoutAToken_GetsAnAnonymousContext()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        using var client = factory.CreateClient();

        // /context/open lets the request past the edge; with no context at all the dispatcher would throw and the answer would be 500.
        using var response = await client.GetAsync(new Uri("/context/open", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(true);
        problem.GetProperty("code").GetString().Should().Be(AuthorizationErrors.Unauthenticated.Code);
    }

    private static async Task<string?> GetContextAsync(HttpClient client) =>
        await client.GetFromJsonAsync<string>(new Uri("/context", UriKind.Relative), TestContext.Current.CancellationToken).ConfigureAwait(false);

    private static async Task<YafWebApplicationFactory<Program, TestAppContext>> StartAsync()
    {
        var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        return factory;
    }
}
