using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Testing.Integration;

// The context seed of plan 0013, Q2: until M4 brings TestAuth, the test host begins each request's execution context with the seed a test
// set by ActAs, without any authentication handler. A request before ActAs gets no context, so work that needs one fails closed.
public partial class YafWebApplicationFactory<TEntryPoint, TDbContext>
{
    private ExecutionContextSeed? _seed;

    /// <summary>
    /// Makes every later in-process request run as <paramref name="user"/> in <paramref name="tenant"/>: the request's execution context has
    /// that user as its actor, that tenant, origin <c>test</c> and a new correlation id. A later call replaces the earlier one.
    /// </summary>
    /// <remarks>Without a call, a request has no execution context, and work that needs one throws
    /// <see cref="MissingExecutionContextException"/>.</remarks>
    /// <param name="user">The user the requests act as.</param>
    /// <param name="tenant">The tenant the requests work for.</param>
    public void ActAs(UserId user, TenantId tenant) =>
        Volatile.Write(ref _seed, new ExecutionContextSeed(tenant, Principal.User(user), null, default, "test"));

    private void AddRequestContext(IServiceCollection services)
    {
        services.TryAddScoped<ExecutionContextScope>();
        services.TryAddScoped<IExecutionContextAccessor>(provider => provider.GetRequiredService<ExecutionContextScope>());
        services.TryAddScoped<IExecutionContextScopeFactory>(provider => provider.GetRequiredService<ExecutionContextScope>());
        services.AddSingleton<IStartupFilter>(new RequestContextStartupFilter(this));
    }

    // Outermost of the app's pipeline: the request's scope gets its context before any of the app's middleware runs.
    private sealed class RequestContextStartupFilter(YafWebApplicationFactory<TEntryPoint, TDbContext> factory) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, nextMiddleware) =>
            {
                var seed = Volatile.Read(ref factory._seed);
                if (seed is null)
                {
                    await nextMiddleware(http).ConfigureAwait(false);
                    return;
                }

                var scopeFactory = http.RequestServices.GetRequiredService<IExecutionContextScopeFactory>();
                using (scopeFactory.Begin(seed with { CorrelationId = CorrelationId.New() }))
                {
                    await nextMiddleware(http).ConfigureAwait(false);
                }
            });
            next(app);
        };
    }
}
