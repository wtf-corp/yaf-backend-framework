using Microsoft.EntityFrameworkCore;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.OutboxFixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application.Messaging;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Messaging;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging;

// The acceptance of the outbox on PostgreSQL (06 §8 outbox 1–4, 7, 8; 05 §11; plan 0027, T35): commands of a running service publish through
// the outbox of their unit of work, and its relay publishes the rows through the host's in-memory transport, which the tests read and await
// through MessagingOperations. Each test has a database of its own.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
[Control("C-RS-1")]
public sealed class OutboxAcceptanceTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    // Past the default Outbox:ClaimDuration, so that the claims of a relay that died have expired.
    private static readonly TimeSpan s_pastTheClaim = TimeSpan.FromMinutes(2);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();

    [Fact]
    public async Task CommittedCommand_IsPublishedExactlyOnce()
    {
        var host = await StartAsync(await CreateDatabaseAsync());
        await using var stop = host.ConfigureAwait(true);

        var result = await host.SendAsync(_tenant, publisher => publisher.Publish(new CourseAnnouncedV1(1)), _ct);
        await host.Messaging.WaitForIdleAsync(_ct);
        await host.Messaging.WaitForIdleAsync(_ct);

        result.ShouldSucceed();
        host.Messaging.Published<CourseAnnouncedV1>().Should().Equal(new CourseAnnouncedV1(1));
        (await RowsAsync(host)).Should().ContainSingle().Which.PublishedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task RolledBackCommand_PublishesNothing()
    {
        var host = await StartAsync(await CreateDatabaseAsync());
        await using var stop = host.ConfigureAwait(true);

        var result = await host.SendAsync(_tenant, publisher => publisher.Publish(new CourseAnnouncedV1(1)), _ct, refuse: true);
        await host.Messaging.WaitForIdleAsync(_ct);

        result.ShouldFailWith(CourseErrors.Refused);
        host.Messaging.Published<CourseAnnouncedV1>().Should().BeEmpty();
        (await RowsAsync(host)).Should().BeEmpty();
    }

    [Fact]
    public async Task RelayStoppedBeforeMark_PublishesAgain()
    {
        var database = await CreateDatabaseAsync();
        var crashing = new RelayProbe { Crash = true };
        IReadOnlyList<CourseAnnouncedV1> beforeTheCrash;
        var first = await StartAsync(database, crashing);
        await using (first.ConfigureAwait(true))
        {
            await first.SendAsync(_tenant, publisher => publisher.Publish(new CourseAnnouncedV1(1)), _ct);
            await crashing.MarkReached.Task.WaitAsync(_ct);
            beforeTheCrash = first.Messaging.Published<CourseAnnouncedV1>();
        }

        _clock.Advance(s_pastTheClaim);
        var second = await StartAsync(database);
        await using var stop = second.ConfigureAwait(true);
        await second.Messaging.WaitForIdleAsync(_ct);

        beforeTheCrash.Should().Equal(new CourseAnnouncedV1(1));
        second.Messaging.Published<CourseAnnouncedV1>().Should().Equal(new CourseAnnouncedV1(1));
        (await RowsAsync(second)).Should().ContainSingle().Which.PublishedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task TwoRelays_PublishEachRowOnceAndKeepKeyOrder()
    {
        var database = await CreateDatabaseAsync();
        // The first relay is slow to mark, so the second has the time to take a later row of a key the first holds, if the claim let it.
        var slow = new RelayProbe { MarkDelay = TimeSpan.FromMilliseconds(20) };
        var one = await StartAsync(database, slow);
        await using var stopOne = one.ConfigureAwait(true);
        var two = await StartAsync(database, new RelayProbe { Marked = slow.Marked });
        await using var stopTwo = two.ConfigureAwait(true);

        // One command, so the rows' ids grow in the order they are published: three keys, interleaved.
        await one.SendAsync(_tenant, publisher =>
        {
            for (var sequence = 0; sequence < 30; sequence++)
            {
                publisher.Publish(new CourseAnnouncedV1(sequence), new PublishOptions(PartitionKey: $"course-{sequence % 3}"));
            }
        }, _ct);
        await Task.WhenAll(one.Messaging.WaitForIdleAsync(_ct), two.Messaging.WaitForIdleAsync(_ct));

        var published = one.Messaging.Published<CourseAnnouncedV1>().Concat(two.Messaging.Published<CourseAnnouncedV1>()).Select(e => e.Sequence);
        published.Should().HaveCount(30).And.BeEquivalentTo(Enumerable.Range(0, 30));
        var rows = await RowsAsync(one);
        rows.Should().OnlyContain(row => row.PublishedAt != null);
        foreach (var key in rows.GroupBy(row => row.PartitionKey))
        {
            // A row is marked after its publish and the next row of its key is claimed only after that mark, so the marks are in the order
            // the two relays published the key's rows.
            var ids = key.Select(row => row.Id).ToHashSet();
            slow.Marked.Where(ids.Contains).Should().Equal(key.Select(row => row.Id), "key {0} is published in its order", key.Key);
        }
    }

    [Fact]
    public async Task RowsOfTwoTenants_AreBothPublished()
    {
        var host = await StartAsync(await CreateDatabaseAsync());
        await using var stop = host.ConfigureAwait(true);

        await host.SendAsync(_tenant, publisher => publisher.Publish(new CourseAnnouncedV1(1)), _ct);
        await host.SendAsync(TenantId.New(), publisher => publisher.Publish(new CourseAnnouncedV1(2)), _ct);
        await host.Messaging.WaitForIdleAsync(_ct);

        host.Messaging.Published<CourseAnnouncedV1>().Should().BeEquivalentTo([new CourseAnnouncedV1(1), new CourseAnnouncedV1(2)]);
    }

    [Fact]
    [Control("S4")]
    public async Task TenantA_CannotReadTenantBsRows()
    {
        var host = await StartAsync(await CreateDatabaseAsync());
        await using var stop = host.ConfigureAwait(true);
        var ours = await host.SendAsync(_tenant, publisher => publisher.Publish(new CourseAnnouncedV1(1)), _ct);
        var theirs = await host.SendAsync(TenantId.New(), publisher => publisher.Publish(new CourseAnnouncedV1(2)), _ct);
        await host.Messaging.WaitForIdleAsync(_ct);

        var (filtered, raw) = await host.ReadAsync(_tenant, async db => (
            await db.Outbox.Select(row => row.TenantId).ToListAsync(_ct).ConfigureAwait(true),
            await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM yaf_outbox").SingleAsync(_ct).ConfigureAwait(true)));

        // Both commands wrote a row, so that one row is hidden from tenant A.
        ours.ShouldSucceed();
        theirs.ShouldSucceed();
        filtered.Should().Equal(_tenant.Value);
        raw.Should().Be(1);
    }

    [Fact]
    public async Task ClassifiedPayload_IsNotReadableInTheRow_AndArrivesClear()
    {
        const string Email = "ada.lovelace@example.org";
        var host = await StartAsync(await CreateDatabaseAsync());
        await using var stop = host.ConfigureAwait(true);

        await host.SendAsync(_tenant, publisher => publisher.Publish(new LearnerInvitedV1(Email)), _ct);
        await host.Messaging.WaitForIdleAsync(_ct);

        var row = (await RowsAsync(host)).Should().ContainSingle().Subject;
        row.Envelope.Should().NotContain("ada.lovelace").And.NotContain("example.org");
        row.PublishedAt.Should().NotBeNull();
        host.Messaging.Published<LearnerInvitedV1>().Should().Equal(new LearnerInvitedV1(Email));
    }

    // The test's tenant's outbox rows, in the order of their ids.
    private Task<List<OutboxRow>> RowsAsync(OutboxHost host)
        => host.ReadAsync(_tenant, db => db.Outbox.AsNoTracking().OrderBy(row => row.Id).ToListAsync(_ct));

    private Task<OutboxHost> StartAsync(string database, RelayProbe? probe = null)
        => OutboxHost.StartAsync(database, _clock, probe ?? new RelayProbe(), _ct);

    // A database of the test model, migrated by the migrator; returns the runtime role's connection string.
    private async Task<string> CreateDatabaseAsync()
        => (await MigratedDatabase.CreateAsync(postgres, $"outbox_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true)).RuntimeConnectionString;
}
