using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Audit;

// The catalog's audit trail (16 §3; 05 §7): every change of a session and its speakers leaves a row in yaf_audit in the change's
// transaction, the rows are sealed into the tenant's hash chain and verify, an altered row is detected, and the runtime role cannot update
// a row. The rows are read with SQL, as the runtime role under the tenant's row-level security; the alteration is made as the migrator
// login, which owns the tables, as whoever can alter the tables would. Each test acts as a new organiser in a tenant of its own on the
// collection's host, whose chains of every tenant the verifier checks, so a test that alters a row restores it.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class AuditTrailTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public AuditTrailTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task CreateAndPublishSession_WritesRowsThatSealAndVerifyAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);
        using var published = await client.PostAsync(new Uri($"/api/v1/sessions/{session}/publish", UriKind.Relative), null, _ct)
            .ConfigureAwait(true);

        await SealUntilSealedAsync(session).ConfigureAwait(true);

        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await QueryAsync<string>($"SELECT entity || ' ' || operation || ' ' || actor AS \"Value\" FROM yaf_audit WHERE entity_id = {session.Value} ORDER BY xact_id, id")
            .ConfigureAwait(true)).Should().Equal($"Session.IMemento insert user:{_organiser}", $"Session.IMemento update user:{_organiser}");
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_audit_seals s JOIN yaf_audit a ON a.id = s.audit_id AND a.occurred_at = s.occurred_at WHERE a.entity_id = {session.Value}")
            .ConfigureAwait(true)).Should().Equal(2);
        (await _app.Audit.VerifyAsync(_ct).ConfigureAwait(true)).Should().BeTrue();
    }

    [Fact]
    public async Task AddSpeaker_ChangesHoldCiphertextOnlyAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);

        using var response = await client.PostAsJsonAsync(
                new Uri($"/api/v1/sessions/{session}/speakers", UriKind.Relative),
                new { Email = SyntheticData.Email(1, "speaker"), GivenName = "Given-0001", FamilyName = "Family-0001" },
                _ct)
            .ConfigureAwait(true);
        var speaker = (await response.Content.ReadFromJsonAsync<AddSpeakerResponse>(_ct).ConfigureAwait(true))!.Id;

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var changes = (await QueryAsync<string>($"SELECT changes::text AS \"Value\" FROM yaf_audit WHERE entity_id = {speaker.Value} AND operation = 'insert'")
            .ConfigureAwait(true)).Should().ContainSingle().Which;
        changes.Should().NotContain("speaker-0001").And.NotContain("Given-0001").And.NotContain("Family-0001").And.NotContain("Hash");
        using var document = JsonDocument.Parse(changes);
        foreach (var member in new[] { "Email", "GivenName", "FamilyName" })
        {
            document.RootElement.GetProperty(member).GetProperty("new").GetString().Should().StartWith("yaf1:s.", member);
        }
    }

    [Fact]
    public async Task AlteredRow_IsDetectedAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);
        await SealUntilSealedAsync(session).ConfigureAwait(true);
        var origin = (await QueryAsync<string>($"SELECT origin AS \"Value\" FROM yaf_audit WHERE entity_id = {session.Value}").ConfigureAwait(true))
            .Should().ContainSingle().Which;

        // The forged row is restored also when the verifier throws, so the other tests' chains on the shared host still verify.
        bool altered;
        await MigratorAsync("UPDATE yaf_audit SET origin = 'forged' WHERE entity_id = $1", session.Value).ConfigureAwait(true);
        try
        {
            altered = await _app.Audit.VerifyAsync(_ct).ConfigureAwait(true);
        }
        finally
        {
            await MigratorAsync("UPDATE yaf_audit SET origin = $2 WHERE entity_id = $1", session.Value, origin).ConfigureAwait(true);
        }

        altered.Should().BeFalse();
        _app.SecurityEvents.Should().ContainSingle(e => e.Type == SecurityEventTypes.AuditChainBroken && e.Tenant == _tenant)
            .Which.Severity.Should().Be(SecurityEventSeverity.Critical);
        (await _app.Audit.VerifyAsync(_ct).ConfigureAwait(true)).Should().BeTrue();
    }

    [Fact]
    public async Task RuntimeRole_CannotUpdateAuditRowsAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);

        // In a transaction, as the unit of work writes: outside one the runtime role's statements are read-only.
        var update = () => _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
        {
            var db = services.GetRequiredService<CatalogDbContext>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                var transaction = await db.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
                await using (transaction.ConfigureAwait(true))
                {
                    await db.Database.ExecuteSqlAsync($"UPDATE yaf_audit SET origin = 'forged' WHERE entity_id = {session.Value}", _ct)
                        .ConfigureAwait(true);
                }
            }).ConfigureAwait(true);
        });

        (await update.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    private async Task<SessionId> CreateSessionAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Audited", 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    // Seals until no row of the session is left unsealed, since one seal may rightly seal nothing (AuditOperations.SealAsync): the app's own
    // sealer holds its lock while it runs, which a test of the collection that moves the host's clock starts, and a row is sealable only once
    // every transaction older than it has ended.
    private Task SealUntilSealedAsync(SessionId session) => Eventually.Async(
        async () =>
        {
            await _app.Audit.SealAsync(_ct).ConfigureAwait(true);
            (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_audit a WHERE a.entity_id = {session.Value} AND NOT EXISTS (SELECT 1 FROM yaf_audit_seals s WHERE s.audit_id = a.id AND s.occurred_at = a.occurred_at)")
                .ConfigureAwait(true)).Should().Equal(0);
        },
        TimeSpan.FromSeconds(30),
        _ct);

    // The values the query returns, as the test's tenant reads them with SQL under row-level security.
    private async Task<IReadOnlyList<T>> QueryAsync<T>(FormattableString sql)
    {
        IReadOnlyList<T> values = [];
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            values = await services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<T>(sql).ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return values;
    }

    // Runs the statement as the migrator login, which owns the tables, with row-level security bypassed; $1, $2, … are the values.
    private async Task MigratorAsync(string statement, params object[] values)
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
                    BatchCommands = { new("SELECT set_config('yaf.tenant_ids', '', true), set_config('yaf.bypass_rls', 'on', true)") },
                };
                var command = new NpgsqlBatchCommand(statement);
                foreach (var value in values)
                {
                    command.Parameters.Add(new NpgsqlParameter { Value = value });
                }

                batch.BatchCommands.Add(command);
                await using (batch.ConfigureAwait(true))
                {
                    await batch.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                }

                await transaction.CommitAsync(_ct).ConfigureAwait(true);
            }
        }
    }
}
