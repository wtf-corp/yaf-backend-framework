extern alias catalog;
extern alias registrations;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Contracts.Registrations;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Registrations.SubmitRegistration;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;
using CatalogCapabilities = YAF.Samples.Conference.Catalog.Application.Authorization.Capabilities;
using CatalogSessionId = YAF.Samples.Conference.Catalog.Domain.Sessions.SessionId;
using RegistrationsCapabilities = YAF.Samples.Conference.Registrations.Application.Authorization.Capabilities;

namespace YAF.Samples.Conference.Messaging.IntegrationTests;

// Catalog and Registrations, each in a host of its own with its own database, on the transport ConferenceBroker names (06 §8 item 6; plan
// 0028, T21), or on the in-memory transport whatever it names (InMemory). Registrations starts first, so that on RabbitMq its queue and
// bindings exist before Catalog publishes. On InMemory two hosts cannot talk (06 §6.1): the Carry methods and DeliverAgainAsync do what the
// broker does on RabbitMq. One instance per test: a public fixture shared by a class or a collection would need an exemption from CA1515, and
// these tests need no more.
internal sealed class TwoServices : IAsyncDisposable
{
    private readonly Principal _tester = Principal.User(UserId.New());
    private readonly bool _inMemory;

    // How many messages of each type the Carry methods handed over so far; each type is published by one service only.
    private readonly Dictionary<Type, int> _carried = [];

    public TwoServices(YafRabbitMqFixture rabbit)
        : this(ConferenceBroker.IsInMemory, ConferenceBroker.MessagingConfiguration(rabbit))
    {
    }

    private TwoServices(bool inMemory, IReadOnlyList<KeyValuePair<string, string?>> messaging)
    {
        _inMemory = inMemory;
        Catalog = new("catalog", messaging);
        Registrations = new("registrations", messaging);
    }

    public ServiceHost<catalog::Program, CatalogDbContext> Catalog { get; }

    public ServiceHost<registrations::Program, RegistrationsDbContext> Registrations { get; }

    // Both services on the in-memory transport, for a test that must hold a message back, which nothing allows on RabbitMq.
    public static TwoServices InMemory() => new(
        true,
        [KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"), KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision")]);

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

    // On InMemory, hands every message of the registration flow one service published to the other, in the tenant, as a broker would, until
    // neither has anything new; a message is handed over once, however often this is called. On RabbitMq the broker carries them, and this
    // does nothing.
    public Task CarryAsync(TenantId tenant, CancellationToken ct) => CarryAsync(tenant, null, ct);

    // As CarryAsync, with the initiator a broker would find in each envelope.
    public async Task CarryAsync(TenantId tenant, PrincipalRef? initiator, CancellationToken ct)
    {
        while (await CarryToCatalogAsync(tenant, initiator, ct).ConfigureAwait(false) + await CarryToRegistrationsAsync(tenant, initiator, ct)
            .ConfigureAwait(false) > 0)
        {
        }
    }

    // On InMemory, hands what Registrations published since the last call and Catalog consumes to Catalog, each with its session as partition
    // key, and waits until Catalog is idle; returns how many it handed over. On RabbitMq it does nothing.
    public async Task<int> CarryToCatalogAsync(TenantId tenant, PrincipalRef? initiator, CancellationToken ct)
    {
        if (!_inMemory)
        {
            return 0;
        }

        await Registrations.Messaging.WaitForIdleAsync(ct).ConfigureAwait(false);
        var carried = await CarryNewAsync<ReserveSeatRequestedV1>(Registrations.Messaging, Catalog.Messaging, e => e.SessionId, tenant, initiator, ct)
            .ConfigureAwait(false);
        carried += await CarryNewAsync<ReleaseSeatRequestedV1>(Registrations.Messaging, Catalog.Messaging, e => e.SessionId, tenant, initiator, ct)
            .ConfigureAwait(false);
        await Catalog.Messaging.WaitForIdleAsync(ct).ConfigureAwait(false);
        return carried;
    }

    // As CarryToCatalogAsync, the other way: what Catalog published and Registrations consumes. SessionCancelledV1 is not carried: Registrations
    // takes only the second version, so no broker routes the first one to it.
    public async Task<int> CarryToRegistrationsAsync(TenantId tenant, PrincipalRef? initiator, CancellationToken ct)
    {
        if (!_inMemory)
        {
            return 0;
        }

        await Catalog.Messaging.WaitForIdleAsync(ct).ConfigureAwait(false);
        var carried = await CarryNewAsync<SessionPublishedV1>(Catalog.Messaging, Registrations.Messaging, e => e.SessionId, tenant, initiator, ct)
            .ConfigureAwait(false);
        carried += await CarryNewAsync<SeatReservedV1>(Catalog.Messaging, Registrations.Messaging, e => e.SessionId, tenant, initiator, ct)
            .ConfigureAwait(false);
        carried += await CarryNewAsync<SeatReservationRejectedV1>(
            Catalog.Messaging, Registrations.Messaging, e => e.SessionId, tenant, initiator, ct).ConfigureAwait(false);
        carried += await CarryNewAsync<SessionCancelledV2>(Catalog.Messaging, Registrations.Messaging, e => e.SessionId, tenant, initiator, ct)
            .ConfigureAwait(false);
        await Registrations.Messaging.WaitForIdleAsync(ct).ConfigureAwait(false);
        return carried;
    }

    // Delivers the message Registrations' consumer took in the tenant once more, with its id. On RabbitMq Catalog publishes its outbox row
    // again, as a relay does that stopped between the publish and marking the row; on InMemory Registrations' transport redelivers it.
    public async Task DeliverAgainAsync(TenantId tenant, CancellationToken ct)
    {
        var messageId = Guid.Empty;
        await Registrations.SeedAsync(tenant, _tester, async services => messageId = await services.GetRequiredService<RegistrationsDbContext>()
            .Inbox.AsNoTracking().Select(row => row.MessageId).SingleAsync(ct).ConfigureAwait(false)).ConfigureAwait(false);
        if (_inMemory)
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

    private async Task<int> CarryNewAsync<T>(
        MessagingOperations from, MessagingOperations to, Func<T, Guid> session, TenantId tenant, PrincipalRef? initiator, CancellationToken ct)
        where T : IIntegrationEvent
    {
        var published = from.Published<T>();
        var carried = _carried.GetValueOrDefault(typeof(T));
        foreach (var message in published.Skip(carried))
        {
            await to.DeliverAsync(message, tenant, initiator, session(message).ToString(), ct).ConfigureAwait(false);
        }

        _carried[typeof(T)] = published.Count;
        return published.Count - carried;
    }
}

// The registration flow over both services' APIs in one tenant (16 §1.1, §5): an organiser publishes sessions through Catalog, and an
// attendant, who may register attendees and submit and read registrations, submits through Registrations. Built once both hosts run.
internal sealed class RegistrationFlow
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private readonly TwoServices _services;
    private readonly UserId _organiser = UserId.New();
    private readonly UserId _attendant = UserId.New();
    private int _attendees;

    public RegistrationFlow(TwoServices services, TenantId tenant)
    {
        _services = services;
        Tenant = tenant;
        services.Catalog.Auth.User(_organiser).InTenant(tenant).With(CatalogCapabilities.Sessions.All);
        services.Registrations.Auth.User(_attendant).InTenant(tenant)
            .With(RegistrationsCapabilities.Attendees["manage"], RegistrationsCapabilities.Sessions["view"])
            .With(RegistrationsCapabilities.Registrations.All);
    }

    public TenantId Tenant { get; }

    // The initiator a broker finds on the messages that follow a submit.
    public PrincipalRef Attendant => new(PrincipalKind.User, _attendant);

    // Creates a session of the capacity through Catalog's API and publishes it, then waits until Registrations keeps its summary; returns its
    // id.
    public async Task<Guid> PublishSessionAsync(int capacity, CancellationToken ct)
    {
        using var catalog = _services.Catalog.CreateClient().As(_organiser, Tenant);
        using var created = await catalog.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Event storming", capacity, "talk", 0m, "EUR"), ct)
            .ConfigureAwait(false);
        var session = (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(ct).ConfigureAwait(false))!.Id.Value;
        using var published = await catalog.PostAsync(new Uri($"/api/v1/sessions/{session}/publish", UriKind.Relative), null, ct)
            .ConfigureAwait(false);
        published.StatusCode.Should().Be(HttpStatusCode.NoContent);

        await _services.CarryToRegistrationsAsync(Tenant, new PrincipalRef(PrincipalKind.User, _organiser), ct).ConfigureAwait(false);
        using var registrations = _services.Registrations.CreateClient().As(_attendant, Tenant);
        await Eventually.Async(
            async () =>
            {
                using var summary = await registrations.GetAsync(new Uri($"/api/v1/session-summaries/{session}", UriKind.Relative), ct)
                    .ConfigureAwait(false);
                summary.StatusCode.Should().Be(HttpStatusCode.OK);
            },
            s_timeout,
            ct).ConfigureAwait(false);
        return session;
    }

    // Cancels the session through Catalog's API as the organiser, and carries the cancellation to Registrations with the organiser as initiator.
    public async Task CancelSessionAsync(Guid session, CancellationToken ct)
    {
        using var catalog = _services.Catalog.CreateClient().As(_organiser, Tenant);
        using var cancelled = await catalog.PostAsync(new Uri($"/api/v1/sessions/{session}/cancel", UriKind.Relative), null, ct)
            .ConfigureAwait(false);
        cancelled.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await _services.CarryToRegistrationsAsync(Tenant, new PrincipalRef(PrincipalKind.User, _organiser), ct).ConfigureAwait(false);
    }

    // Registers a new attendee and submits a registration of it for the session through Registrations' API; returns the registration's id.
    public async Task<Guid> SubmitAsync(Guid session, CancellationToken ct)
    {
        using var client = _services.Registrations.CreateClient().As(_attendant, Tenant);
        var command = new RegisterAttendeeCommand(SyntheticData.Email(++_attendees), "Ada", "Lovelace", null);
        using var registered = await client.PostAsJsonAsync("/api/v1/attendees", command, ct).ConfigureAwait(false);
        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        var attendee = (await registered.Content.ReadFromJsonAsync<RegisterAttendeeResponse>(ct).ConfigureAwait(false))!.Id.Value;
        using var submitted = await client.PostAsJsonAsync("/api/v1/registrations", new { attendeeId = attendee, sessionId = session }, ct)
            .ConfigureAwait(false);
        submitted.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await submitted.Content.ReadFromJsonAsync<SubmitRegistrationResponse>(ct).ConfigureAwait(false))!.Id.Value;
    }

    // The registration's status and reason ('-' when none), as Registrations' API answers.
    public async Task<string> RegistrationAsync(Guid registration, CancellationToken ct)
    {
        using var client = _services.Registrations.CreateClient().As(_attendant, Tenant);
        using var body = JsonDocument.Parse(
            await client.GetStringAsync(new Uri($"/api/v1/registrations/{registration}", UriKind.Relative), ct).ConfigureAwait(false));
        return $"{body.RootElement.GetProperty("status").GetString()} {body.RootElement.GetProperty("reason").GetString() ?? "-"}";
    }

    // Waits until the registration has the status and reason, carrying the flow's messages and running Registrations' due jobs meanwhile: the
    // commands its process sends are jobs.
    public Task WaitForAsync(Guid registration, string expected, CancellationToken ct) => Eventually.Async(
        async () =>
        {
            await _services.CarryAsync(Tenant, Attendant, ct).ConfigureAwait(false);
            await _services.Registrations.Jobs.RunDueAsync(ct).ConfigureAwait(false);
            (await RegistrationAsync(registration, ct).ConfigureAwait(false)).Should().Be(expected);
        },
        s_timeout,
        ct);

    // How many seats Catalog holds for the session, read through its repository in the tenant.
    public async Task<int> SeatsAsync(Guid session, CancellationToken ct)
    {
        var seats = -1;
        await _services.Catalog.SeedAsync(Tenant, Principal.User(_organiser), async services =>
            seats = (await services.GetRequiredService<ISessionRepository>().FindAsync(CatalogSessionId.From(session), ct).ConfigureAwait(false))!
                .Seats.Count).ConfigureAwait(false);
        return seats;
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
