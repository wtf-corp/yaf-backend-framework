using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;

namespace YAF.Messaging.RabbitMq;

// 06 §5 (TLS of a broker endpoint outside Development), §4 (Inbox:Retention against the retry span, deviation 8); 10 §2; plan 0028, T10.
// Only a host whose Messaging:Transport selects RabbitMq is checked: one on another transport needs no broker, and a migrator host neither
// publishes nor consumes. The connection string ConnectionStrings:<ConnectionName> must be an absolute amqp:// or amqps:// URI, amqps://
// outside Development (or without an IHostEnvironment), and Inbox:Retention must be longer than MaxDeliveries × RetryDelay, the longest a
// message is redelivered. Failures name configuration keys and never quote a value. The connection string is read through the reader Register
// hands it (YAF10001: no IConfiguration is injected here).
internal sealed class RabbitMqStartupCheck(IServiceProvider services, Func<string, string?> connectionString, bool migratorHost) : IStartupCheck
{
    internal const string Section = "Messaging:RabbitMq";

    internal const string TransportKey = "RabbitMq";

    // The migrator worker of YAF.Persistence.EfCore, which this package does not reference, by its full name.
    private const string MigratorWorker = "YAF.Persistence.EfCore.Migrator.MigratorWorker`1";

    public string Name => "rabbitmq-transport";

    /// <summary>Registers the options and this check once; whether the host is a migrator is read when the container is built.</summary>
    internal static void Register(IServiceCollection services)
    {
        services.AddYafOptions<RabbitMqTransportOptions>(Section);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(RabbitMqStartupCheck)))
        {
            return;
        }

        services.AddSingleton(provider => new RabbitMqStartupCheck(
            provider, name => provider.GetService<IConfiguration>()?.GetConnectionString(name), services.Any(IsMigratorWorker)));
        services.AddSingleton<IStartupCheck>(provider => provider.GetRequiredService<RabbitMqStartupCheck>());
    }

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(Check());

    private static bool IsMigratorWorker(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IHostedService)
        && descriptor is { IsKeyedService: false, ImplementationType: { IsGenericType: true } type }
        && type.GetGenericTypeDefinition().FullName == MigratorWorker;

    private StartupCheckResult Check()
    {
        // Messaging:Transport is built without its validators, which report a missing or invalid section themselves.
        var transport = new OptionsFactory<MessagingOptions>(
            services.GetServices<IConfigureOptions<MessagingOptions>>(), services.GetServices<IPostConfigureOptions<MessagingOptions>>(), [])
            .Create(Options.DefaultName).Transport;
        if (migratorHost || !string.Equals(transport, TransportKey, StringComparison.Ordinal))
        {
            return StartupCheckResult.Ok();
        }

        RabbitMqTransportOptions options;
        InboxOptions inbox;
        try
        {
            options = services.GetRequiredService<IOptions<RabbitMqTransportOptions>>().Value;
            inbox = services.GetRequiredService<IOptions<InboxOptions>>().Value;
        }
        catch (Exception exception) when (exception is OptionsValidationException or InvalidOperationException)
        {
            // The validation of the section reports it.
            return StartupCheckResult.Ok();
        }

        var problems = new List<(string Key, string Message)>();
        var key = $"ConnectionStrings:{options.ConnectionName}";
        var development = services.GetService<IHostEnvironment>()?.IsDevelopment() == true;
        if (connectionString(options.ConnectionName) is not { Length: > 0 } value)
        {
            problems.Add((key, $"{key} is not set: the RabbitMQ transport connects to the broker's AMQP URI it holds ({Section}:ConnectionName names it)."));
        }
        else if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("amqp" or "amqps"))
        {
            problems.Add((key, $"{key} is not an AMQP URI: set amqps://<host>:<port>/<virtual host>, or amqp:// in Development."));
        }
        else if (uri.Scheme != "amqps" && !development)
        {
            problems.Add((key, $"{key} does not use TLS: outside Development the broker's URI must be amqps://."));
        }

        if ((Int128)inbox.Retention.Ticks <= (Int128)options.RetryDelay.Ticks * options.MaxDeliveries)
        {
            problems.Add(("Inbox:Retention",
                $"Inbox:Retention must be longer than the RabbitMQ transport's retry span, {Section}:MaxDeliveries × {Section}:RetryDelay: " +
                "raise it, or lower those."));
        }

        return problems.Count == 0
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems.Select(problem => problem.Message)), problems[0].Key);
    }
}
