extern alias catalog;
extern alias registrations;

using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Messaging.IntegrationTests;

// Catalog and Registrations, each in a host of its own with its own database, on the transport ConferenceBroker names (06 §8 item 6; plan
// 0028, T21). Registrations starts first, so that on RabbitMq its queue and bindings exist before Catalog publishes. On InMemory two hosts
// cannot talk (06 §6.1): CarryAsync and DeliverAgainAsync do what the broker does on RabbitMq. One instance per test: a public fixture shared
// by a class or a collection would need an exemption from CA1515, and these two tests need no more.
internal sealed class TwoServices(YafRabbitMqFixture rabbit) : IAsyncDisposable
{
    private readonly Principal _tester = Principal.User(UserId.New());

    public ServiceHost<catalog::Program, CatalogDbContext> Catalog { get; } = new("catalog", ConferenceBroker.MessagingConfiguration(rabbit));

    public ServiceHost<registrations::Program, RegistrationsDbContext> Registrations { get; } =
        new("registrations", ConferenceBroker.MessagingConfiguration(rabbit));

    public async Task StartAsync()
    {
        await Registrations.InitializeAsync().ConfigureAwait(false);
        await Catalog.InitializeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await Catalog.DisposeAsync().ConfigureAwait(false);
        await Registrations.DisposeAsync().ConfigureAwait(false);
    }

    // On InMemory, hands every SessionPublishedV1 Catalog published to Registrations, in the tenant, as a broker would; call it once. On
    // RabbitMq the broker carries them, and this does nothing.
    public async Task CarryAsync(TenantId tenant, CancellationToken ct)
    {
        if (!ConferenceBroker.IsInMemory)
        {
            return;
        }

        await Catalog.Messaging.WaitForIdleAsync(ct).ConfigureAwait(false);
        foreach (var published in Catalog.Messaging.Published<SessionPublishedV1>())
        {
            await Registrations.Messaging.DeliverAsync(published, tenant, ct: ct).ConfigureAwait(false);
        }

        await Registrations.Messaging.WaitForIdleAsync(ct).ConfigureAwait(false);
    }

    // Delivers the message Registrations' consumer took in the tenant once more, with its id. On RabbitMq Catalog publishes its outbox row
    // again, as a relay does that stopped between the publish and marking the row; on InMemory Registrations' transport redelivers it.
    public async Task DeliverAgainAsync(TenantId tenant, CancellationToken ct)
    {
        var messageId = Guid.Empty;
        await Registrations.SeedAsync(tenant, _tester, async services => messageId = await services.GetRequiredService<RegistrationsDbContext>()
            .Inbox.AsNoTracking().Select(row => row.MessageId).SingleAsync(ct).ConfigureAwait(false)).ConfigureAwait(false);
        if (ConferenceBroker.IsInMemory)
        {
            await Registrations.Messaging.RedeliverAsync(MessageId.From(messageId), ct).ConfigureAwait(false);
            await Registrations.Messaging.WaitForIdleAsync(ct).ConfigureAwait(false);
            return;
        }

        await Catalog.SeedAsync(tenant, _tester, async services =>
        {
            var database = services.GetRequiredService<CatalogDbContext>().Database;
            var transaction = await database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                await database.ExecuteSqlAsync($"UPDATE yaf_outbox SET published_at = NULL WHERE id = {messageId}", ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
        Catalog.Services.GetRequiredService<IOutboxSignal>().Notify();
    }
}

// A service's API under test, on the messaging settings it is given and with its own appsettings files as content root (see the project
// file). Its name is its connection name and the folder of its settings.
internal sealed class ServiceHost<TProgram, TDbContext>(string name, IReadOnlyList<KeyValuePair<string, string?>> messaging)
    : YafWebApplicationFactory<TProgram, TDbContext>(name)
    where TProgram : class
    where TDbContext : YafDbContext
{
    private readonly string _contentRoot = Path.Combine(AppContext.BaseDirectory, name);

    protected override IEnumerable<KeyValuePair<string, string?>> MessagingConfiguration() => messaging;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseContentRoot(_contentRoot);
    }
}
