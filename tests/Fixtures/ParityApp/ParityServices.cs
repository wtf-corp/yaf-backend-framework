using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ParityApp.Items;
using YAF.Application;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.PostgreSql;

namespace ParityApp;

// What both hosts of the parity application register alike; each adds its own AddYafHttp and its style's endpoints.
public static class ParityServices
{
    // The connection string the hosts read, ConnectionStrings:parity.
    public const string ConnectionName = "parity";

    public static IHostApplicationBuilder AddParityApp(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddYafApplication(app => app
            .AddHandlersFrom<ParityContext>()
            .AddCapabilities<ParityCapabilities>()
            .UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafPostgres<ParityContext>(ConnectionName);
        builder.Services.AddYafIdempotency<ParityContext>();
        builder.Services.AddScoped<ItemRepository>();
        return builder;
    }
}
