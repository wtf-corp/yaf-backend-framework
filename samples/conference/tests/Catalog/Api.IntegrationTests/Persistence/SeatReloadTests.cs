using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// A session's seats survive a reload (16 §3; 05 §3): the repository restores a session with its seats, matched by id, and a seat reserved on
// a stored session gives the session a new version, though only a child row changed. Each scope saves the context as the unit of work does;
// the repository never saves. Seats come back in the order of their ids, whatever order PostgreSQL returns their rows in. The test acts in a
// tenant of its own on the collection's host.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SeatReloadTests(CatalogApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly Principal _organiser = Principal.User(UserId.New());

    [Fact]
    public async Task ReservedSeat_IsStoredAndRestoredAsync()
    {
        var session = Published();
        session.ReserveSeat(RegistrationId.New()).ShouldSucceed();
        await AddAsync(session).ConfigureAwait(true);

        var found = await FindAsync(session.Id).ConfigureAwait(true);

        found!.Seats.Should().ContainSingle().Which.Should().BeEquivalentTo(new { session.Seats[0].Id, session.Seats[0].RegistrationId });
    }

    [Fact]
    public async Task ReservedSeats_AreRestoredInTheOrderOfTheirIdsAsync()
    {
        var session = Published();
        for (var i = 0; i < 3; i++)
        {
            session.ReserveSeat(RegistrationId.New()).ShouldSucceed();
        }

        await AddAsync(session).ConfigureAwait(true);
        var ids = session.Seats.Select(seat => seat.Id.Value).OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();

        var rows = await StoreInReverseAsync(session.Id.Value, ids).ConfigureAwait(true);
        var found = await FindAsync(session.Id).ConfigureAwait(true);

        rows.Should().Equal(Enumerable.Reverse(ids));
        found!.Seats.Select(seat => seat.Id.Value).Should().Equal(ids);
    }

    [Fact]
    public async Task ReserveSeat_RaisesTheVersionAsync()
    {
        var session = Published();
        await AddAsync(session).ConfigureAwait(true);
        var before = (await FindAsync(session.Id).ConfigureAwait(true))!.Version;

        await app.SeedAsync(_tenant, _organiser, async services =>
        {
            var sessions = services.GetRequiredService<ISessionRepository>();
            var stored = (await sessions.FindAsync(session.Id, _ct).ConfigureAwait(true))!;
            stored.ReserveSeat(RegistrationId.New()).ShouldSucceed();
            await sessions.UpdateAsync(stored, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);

        var after = await FindAsync(session.Id).ConfigureAwait(true);
        after!.Seats.Should().ContainSingle();
        after.Version.Should().NotBe(before);
    }

    private static Session Published()
    {
        var price = new Money(49m, Currency.FromCode("EUR").ShouldSucceed());
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, price).ShouldSucceed();
        session.Publish().ShouldSucceed();
        return session;
    }

    private Task AddAsync(Session session) =>
        app.SeedAsync(_tenant, _organiser, async services =>
        {
            await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        });

    // Rewrites the seats, ids given in the order PostgreSQL sorts uuids (that of their text), from the last id to the first, each with a new
    // registration that sorts lower than the one before. Each update writes a new row version and new index entries, so a scan of the table
    // and one of the index on session and registration both return the seats from the last id to the first. Runs as the migrator login,
    // which owns the tables, with row-level security bypassed; returns the seats' ids in the order of their rows in the table.
    private async Task<List<Guid>> StoreInReverseAsync(Guid session, Guid[] ids)
    {
        var registrations = ids.Select(_ => Guid.CreateVersion7()).OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();
        var connection = new NpgsqlConnection(app.Services.GetRequiredService<IConfiguration>().GetConnectionString("catalog-migrator"));
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using (transaction.ConfigureAwait(true))
            {
                var batch = new NpgsqlBatch(connection, transaction)
                {
                    BatchCommands = { new("SELECT set_config('yaf.tenant_ids', '', true), set_config('yaf.bypass_rls', 'on', true)") },
                };
                for (var i = 0; i < ids.Length; i++)
                {
                    batch.BatchCommands.Add(new("UPDATE seats SET registration_id = $2 WHERE id = $1")
                    {
                        Parameters = { new() { Value = ids[^(i + 1)] }, new() { Value = registrations[i] } },
                    });
                }

                await using (batch.ConfigureAwait(true))
                {
                    await batch.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                }

                List<Guid> rows = [];
                var select = new NpgsqlCommand("SELECT id FROM seats WHERE session_id = $1 ORDER BY ctid", connection, transaction)
                {
                    Parameters = { new() { Value = session } },
                };
                await using (select.ConfigureAwait(true))
                {
                    var reader = await select.ExecuteReaderAsync(_ct).ConfigureAwait(true);
                    await using (reader.ConfigureAwait(true))
                    {
                        while (await reader.ReadAsync(_ct).ConfigureAwait(true))
                        {
                            rows.Add(reader.GetGuid(0));
                        }
                    }
                }

                await transaction.CommitAsync(_ct).ConfigureAwait(true);
                return rows;
            }
        }
    }

    private async Task<Session?> FindAsync(SessionId id)
    {
        Session? found = null;
        await app.SeedAsync(_tenant, _organiser, async services =>
            found = await services.GetRequiredService<ISessionRepository>().FindAsync(id, _ct).ConfigureAwait(true)).ConfigureAwait(true);
        return found;
    }
}
