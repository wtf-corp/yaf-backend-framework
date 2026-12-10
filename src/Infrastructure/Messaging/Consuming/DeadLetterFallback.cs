using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Consuming;

// Where a message the runtime dead-letters goes (06 §6, amendment of 2026-12-09; plan 0027, owner's option (a)). On a transport with
// DeadLetter the broker keeps it. On one without, it is written to yaf_inbox_dead through IDeadLetterStore and acknowledged: a message with a
// readable tenant in a scope of that tenant with no elevation; one without in the one scope this service keeps for the life of the host,
// actor Principal.System("inbox-dead-letter") with one standing elevation of that reason, opened at start only on such a transport and never
// in a migrator host or a host without handlers. Writes through that scope are serialised; each is a transaction of the store's own.
internal sealed class DeadLetterFallback(IServiceProvider services, IntegrationEventRegistry registry, bool isMigrator) : IHostedService, IDisposable
{
    public const string Name = "inbox-dead-letter";

    private readonly SemaphoreSlim _tenantless = new(1, 1);
    private Standing? _standing;
    private bool _started;

    // Whether this runtime keeps dead letters itself, so that Inbox:MaxDeliveries applies.
    public bool KeepsDeadLetters => _standing is not null;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _started = true;
        if (isMigrator || registry.Handlers.Count == 0
            || services.GetRequiredService<IMessageTransport>().Capabilities.HasFlag(TransportCapabilities.DeadLetter))
        {
            return;
        }

        var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>()
            .Begin(new ExecutionContextSeed(null, Principal.System(Name), null, CorrelationId.New(), Name));
        var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync(Name, cancellationToken).ConfigureAwait(false);
        _standing = new Standing(scope, context, elevation);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _standing, null) is { } standing)
        {
            await _tenantless.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await standing.Elevation.DisposeAsync().ConfigureAwait(false);
                standing.Context.Dispose();
                await standing.Scope.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _tenantless.Release();
            }
        }
    }

    // Dead-letters the message: DeadLetter for the broker, or written here and Ack. Throws when the runtime has not started, so the message
    // is never acknowledged without being kept.
    public async ValueTask<Settlement> DeadLetterAsync(IncomingMessage message, string consumer, string reason, CancellationToken ct)
    {
        if (!_started)
        {
            throw new InvalidOperationException("The consumer runtime has not started; a dead letter cannot be kept.");
        }

        if (_standing is not { } standing)
        {
            return Settlement.DeadLetter(reason);
        }

        var (id, type, tenant, correlation) = Describe(message.Body.Span);
        var dead = new DeadLetteredMessage(consumer, reason, message.Body, Math.Max(message.DeliveryCount, 1),
            services.GetRequiredService<TimeProvider>().GetUtcNow()) { MessageId = id, Type = type, TenantId = tenant };
        if (tenant is { } owner)
        {
            var scope = services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>()
                    .Begin(new ExecutionContextSeed(owner, Principal.System(Name), null, correlation ?? CorrelationId.New(), Name)))
                {
                    await scope.ServiceProvider.GetRequiredService<IDeadLetterStore>().AddAsync(dead, ct).ConfigureAwait(false);
                }
            }
        }
        else
        {
            await _tenantless.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await standing.Scope.ServiceProvider.GetRequiredService<IDeadLetterStore>().AddAsync(dead, ct).ConfigureAwait(false);
            }
            finally
            {
                _tenantless.Release();
            }
        }

        return Settlement.Ack;
    }

    public void Dispose() => _tenantless.Dispose();

    // What can be read of the envelope; a tenant only when it is a tenant id other than the empty one (09 §5).
    private static (MessageId? Id, string? Type, TenantId? Tenant, CorrelationId? Correlation) Describe(ReadOnlySpan<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return default;
            }

            var root = document.RootElement;
            return (
                MessageId.TryParse(Text(root, "id"), CultureInfo.InvariantCulture, out var id) ? id : null,
                Text(root, "type"),
                TenantId.TryParse(Text(root, "yaftenant"), CultureInfo.InvariantCulture, out var tenant) && tenant.Value != Guid.Empty ? tenant : null,
                CorrelationId.TryParse(Text(root, "yafcorrelation"), CultureInfo.InvariantCulture, out var correlation) ? correlation : null);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record Standing(AsyncServiceScope Scope, IDisposable Context, IAsyncDisposable Elevation);
}
