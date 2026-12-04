using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using IntegrationTestApp.Notes;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace Testing.Integration.Tests.Auth;

// The bearer path of a host (15 §5): the test app authenticates the tokens of client.As as it would a provider's, and its endpoints deny
// by default. Each test starts a factory of its own, because the app's types are internal (CA1515).
public sealed class TestAuthTests
{
    [Fact]
    [Trait("Category", "Docker")]
    public async Task As_AuthenticatesThroughTheBearerPath()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var user = UserId.New();
        using var client = factory.CreateClient().As(user);

        var context = await client.GetFromJsonAsync<string>(new Uri("/context", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(true);

        context.Should().StartWith($"User|{user}|");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task NoToken_Is401()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        using var client = factory.CreateClient();

        using var response = await GetAsync(client, "/context").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CodeAsync(response).ConfigureAwait(true)).Should().Be(AuthorizationErrors.Unauthenticated.Code);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task GrantedUser_Reaches_TheProtectedEndpoint()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var (user, tenant) = (UserId.New(), factory.NewTenant());
        factory.Auth.User(user).InTenant(tenant).With(TestAppCapabilities.Notes["export"]);
        using var client = factory.CreateClient().As(user, tenant);

        using var response = await GetAsync(client, "/notes/export").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task UngrantedUser_Is403()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var (user, tenant) = (UserId.New(), factory.NewTenant());
        factory.Auth.User(user).InTenant(tenant).With(TestAppCapabilities.Notes["view"]);
        using var client = factory.CreateClient().As(user, tenant);

        using var response = await GetAsync(client, "/notes/export").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(response).ConfigureAwait(true)).Should().Be(AuthorizationErrors.Forbidden.Code);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task UndeclaredEndpoint_Is403()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        using var client = factory.CreateClient().As(UserId.New());

        using var response = await GetAsync(client, "/undeclared").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task AnonymousRequest_IsOpen()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        using var client = factory.CreateClient();

        using var response = await GetAsync(client, "/status").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Note_OfTheCallersTenant_IsFound()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var (user, tenant) = (UserId.New(), factory.NewTenant());
        var note = await SeedNoteAsync(factory, tenant).ConfigureAwait(true);
        factory.Auth.User(user).InTenant(tenant).With(TestAppCapabilities.Notes["view"]);
        using var client = factory.CreateClient().As(user, tenant);

        using var response = await GetAsync(client, $"/notes/{note}").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Note_OfAnotherTenant_IsNotFound()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var (user, tenant) = (UserId.New(), factory.NewTenant());
        var note = await SeedNoteAsync(factory, factory.NewTenant()).ConfigureAwait(true);
        factory.Auth.User(user).InTenant(tenant).With(TestAppCapabilities.Notes["view"]);
        using var client = factory.CreateClient().As(user, tenant);

        using var response = await GetAsync(client, $"/notes/{note}").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CodeAsync(response).ConfigureAwait(true)).Should().Be(NoteErrors.NotFound.Code);
    }

    private static async Task<Guid> SeedNoteAsync(YafWebApplicationFactory<Program, TestAppContext> factory, TenantId tenant)
    {
        var id = Guid.CreateVersion7();
        await factory.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            var db = services.GetRequiredService<TestAppContext>();
            db.Add(new NoteData { Id = id });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return id;
    }

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string path) =>
        client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false))
            .GetProperty("code").GetString();

    private static async Task<YafWebApplicationFactory<Program, TestAppContext>> StartAsync()
    {
        var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        return factory;
    }
}
