using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Persistence.EfCore.Messaging;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Sessions;

// The consumer registrations.session-summary of Catalog's SessionPublishedV1 (16 §1.1, §3; 06 §4, §8 inbox): an event delivered as a broker
// would deliver it creates or updates the session's summary in the tenant of its envelope, with the inbox row in the same transaction. The
// host is shared, so each test delivers in a tenant of its own and reads that tenant's rows only.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class SessionSummaryTests(RegistrationsApiHost app)
{
    private static readonly DateTimeOffset s_start = new(2027, 5, 12, 9, 0, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly SessionPublishedV1 _published = new(SessionId.New(), "Domain modelling", s_start, 30);

    [Fact]
    public async Task SessionPublishedV1_Delivered_CreatesTheSummaryInItsTenantAsync()
    {
        await DeliverAsync(_published).ConfigureAwait(true);

        (await SummariesAsync(_tenant).ConfigureAwait(true)).Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            SessionId = _published.SessionId.Value,
            _published.Title,
            _published.StartsAt,
            _published.Capacity,
            TenantId = _tenant.Value,
        });
        (await InboxAsync().ConfigureAwait(true)).Should().ContainSingle().Which.Consumer.Should().Be("registrations.session-summary");
        (await SummariesAsync(app.NewTenant()).ConfigureAwait(true)).Should().BeEmpty();
    }

    // Between the two deliveries of the first message another one changes the title, so handling the first again would show.
    [Fact]
    public async Task DeliveredTwice_ChangesStateOnceAsync()
    {
        await DeliverAsync(_published).ConfigureAwait(true);
        var first = (await InboxAsync().ConfigureAwait(true)).Should().ContainSingle().Subject.MessageId;
        await DeliverAsync(_published with { Title = "Domain modelling, hands on" }).ConfigureAwait(true);

        await app.Messaging.RedeliverAsync(MessageId.From(first), _ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        (await SummariesAsync(_tenant).ConfigureAwait(true)).Should().ContainSingle().Which.Title.Should().Be("Domain modelling, hands on");
        (await InboxAsync().ConfigureAwait(true)).Should().HaveCount(2);
    }

    [Fact]
    public async Task SecondEventForTheSession_UpdatesTheSummaryAsync()
    {
        await DeliverAsync(_published).ConfigureAwait(true);

        await DeliverAsync(_published with { Title = "Domain modelling, hands on", StartsAt = null, Capacity = 24 }).ConfigureAwait(true);

        (await SummariesAsync(_tenant).ConfigureAwait(true)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { SessionId = _published.SessionId.Value, Title = "Domain modelling, hands on", StartsAt = (DateTimeOffset?)null, Capacity = 24 });
    }

    // The column holds 200 characters, so the save fails each time the message is delivered, until the transport dead-letters it.
    [Fact]
    public async Task EventThatCannotBeStored_LeavesNoSummaryAndNoInboxRowAsync()
    {
        await DeliverAsync(_published with { Title = new string('a', 201) }).ConfigureAwait(true);

        app.Messaging.DeadLetters.Should().ContainSingle(letter => letter.TenantId == _tenant);
        (await SummariesAsync(_tenant).ConfigureAwait(true)).Should().BeEmpty();
        (await InboxAsync().ConfigureAwait(true)).Should().BeEmpty();
    }

    private async Task DeliverAsync(SessionPublishedV1 published)
    {
        await app.Messaging.DeliverAsync(published, _tenant, ct: _ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
    }

    private Task<IReadOnlyList<SessionSummaryData>> SummariesAsync(TenantId tenant) => ReadAsync(tenant, db => db.SessionSummaries);

    private Task<IReadOnlyList<InboxRow>> InboxAsync() => ReadAsync(_tenant, db => db.Inbox);

    // The rows the tenant sees, read in a scope of their own.
    private async Task<IReadOnlyList<TRow>> ReadAsync<TRow>(TenantId tenant, Func<RegistrationsDbContext, IQueryable<TRow>> rows)
        where TRow : class
    {
        IReadOnlyList<TRow> read = [];
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            read = await rows(services.GetRequiredService<RegistrationsDbContext>()).AsNoTracking().ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return read;
    }
}
