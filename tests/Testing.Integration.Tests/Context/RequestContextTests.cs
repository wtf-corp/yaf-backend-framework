using IntegrationTestApp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests.Context;

// The test app has no endpoints, so each test adds one that answers with the context its request runs with.
public sealed class RequestContextTests
{
    [Fact]
    [Trait("Category", "Docker")]
    public async Task Request_AfterActAs_RunsWithThatContext()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var user = UserId.New();
        var tenant = factory.NewTenant();
        factory.ActAs(user, tenant);

        var context = await GetContextAsync(factory).ConfigureAwait(true);

        context.Should().Be($"User|{user}|{tenant}|test");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Request_WithoutActAs_HasNoContext()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        var context = await GetContextAsync(factory).ConfigureAwait(true);

        context.Should().Be("none");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task ActAs_Twice_UsesTheLatest()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var user = UserId.New();
        var tenant = factory.NewTenant();
        factory.ActAs(UserId.New(), factory.NewTenant());
        factory.ActAs(user, tenant);

        var context = await GetContextAsync(factory).ConfigureAwait(true);

        context.Should().Be($"User|{user}|{tenant}|test");
    }

    private static async Task<string> GetContextAsync(YafWebApplicationFactory<Program, TestAppContext> factory)
    {
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton<IStartupFilter>(new ContextEndpoint())));
        using var client = app.CreateClient();
        return await client.GetStringAsync(new Uri("/context", UriKind.Relative), TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    private static async Task<YafWebApplicationFactory<Program, TestAppContext>> StartAsync()
    {
        var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        return factory;
    }

    private sealed class ContextEndpoint : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Run(async http =>
            {
                string text;
                try
                {
                    var context = http.RequestServices.GetRequiredService<IExecutionContextAccessor>().Current;
                    text = $"{context.Actor.Kind}|{context.Actor.UserId}|{context.TenantId}|{context.Origin}";
                }
                catch (MissingExecutionContextException)
                {
                    text = "none";
                }

                await http.Response.WriteAsync(text).ConfigureAwait(false);
            });
            next(app);
        };
    }
}
