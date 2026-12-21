using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// A session's speakers survive a reload (16 §3; 05 §3, §6): each request restores the session from the database in a scope of its own, with
// its speakers and their decrypted emails, so the duplicate check of Session.AddSpeaker sees a speaker an earlier request stored. Speakers
// come back in the order of their ids, whatever order PostgreSQL returns their rows in. The test acts as a new organiser in a tenant of its
// own on the collection's host.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SpeakerReloadTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public SpeakerReloadTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task AddSpeaker_DuplicateAfterReload_IsRefusedAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);
        var speaker = new { Email = SyntheticData.Email(1, "speaker"), GivenName = "Ada", FamilyName = "Lovelace" };
        using var first = await client.PostAsJsonAsync(SpeakersOf(session), speaker, _ct).ConfigureAwait(true);

        using var second = await client.PostAsJsonAsync(SpeakersOf(session), speaker, _ct).ConfigureAwait(true);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOfAsync(second).ConfigureAwait(true)).Should().Be(Session.Errors.SpeakerDuplicate.Code);
    }

    [Fact]
    public async Task Speakers_AreRestoredInTheOrderOfTheirIdsAsync()
    {
        var price = new Money(49m, Currency.FromCode("EUR").ShouldSucceed());
        var session = Session.Create(SessionId.New(), "Reloaded", 30, SessionFormat.Workshop, price).ShouldSucceed();
        for (var i = 1; i <= 3; i++)
        {
            var email = EmailAddress.Create(SyntheticData.Email(i, "speaker")).ShouldSucceed();
            session.AddSpeaker(SpeakerId.New(), email, $"Given-000{i}", $"Family-000{i}").ShouldSucceed();
        }

        await SaveAsync(session).ConfigureAwait(true);
        var ids = session.Speakers.Select(speaker => speaker.Id.Value).OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();

        var rows = await StoreInReverseAsync(session.Id.Value).ConfigureAwait(true);
        Session? found = null;
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            found = await services.GetRequiredService<ISessionRepository>().FindAsync(session.Id, _ct).ConfigureAwait(true)).ConfigureAwait(true);

        rows.Should().Equal(Enumerable.Reverse(ids));
        found!.Speakers.Select(speaker => speaker.Id.Value).Should().Equal(ids);
    }

    private static Uri SpeakersOf(SessionId session) => new($"/api/v1/sessions/{session}/speakers", UriKind.Relative);

    private async Task<SessionId> CreateSessionAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Reloaded", 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }

    // Adds the session in a transaction, as the unit of work does, because each speaker gets a subject key.
    private Task SaveAsync(Session session) =>
        _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
        {
            var db = services.GetRequiredService<CatalogDbContext>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                var transaction = await db.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
                await using var disposeTransaction = transaction.ConfigureAwait(true);
                await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
                await db.SaveChangesAsync(_ct).ConfigureAwait(true);
                await transaction.CommitAsync(_ct).ConfigureAwait(true);
            }).ConfigureAwait(true);
        });

    // Deletes the session's speakers and inserts them again from the last id, in the order PostgreSQL sorts uuids, to the first: the new rows
    // and their index entries are in that order, so a scan of the table or of the index on the session returns them from the last id. Runs as
    // the migrator login, which owns the tables, with row-level security bypassed; returns the ids in the order of their rows in the table.
    private async Task<List<Guid>> StoreInReverseAsync(Guid session)
    {
        var connection = new NpgsqlConnection(_app.Services.GetRequiredService<IConfiguration>().GetConnectionString("catalog-migrator"));
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using (transaction.ConfigureAwait(true))
            {
                var batch = new NpgsqlBatch(connection, transaction)
                {
                    BatchCommands =
                    {
                        new("SELECT set_config('yaf.tenant_ids', '', true), set_config('yaf.bypass_rls', 'on', true)"),
                        new("WITH moved AS (DELETE FROM speakers WHERE session_id = $1 RETURNING *) INSERT INTO speakers SELECT * FROM moved ORDER BY id DESC")
                        {
                            Parameters = { new() { Value = session } },
                        },
                    },
                };
                await using (batch.ConfigureAwait(true))
                {
                    await batch.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                }

                List<Guid> rows = [];
                var select = new NpgsqlCommand("SELECT id FROM speakers WHERE session_id = $1 ORDER BY ctid", connection, transaction)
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
}
