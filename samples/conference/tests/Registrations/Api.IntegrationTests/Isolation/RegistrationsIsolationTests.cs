using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Auth;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Isolation;

// The tenant isolation of Registrations (16 §3; 05 §11; 09 §5): every tenant-owned table is under row-level security, and an attendee or a
// registration of one tenant does not exist for another. Each test acts in tenants of its own on the collection's host.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class RegistrationsIsolationTests(RegistrationsApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly UserId _organiser = UserId.New();

    [Fact]
    [Control("S4")]
    public Task AllTenantTables_HaveThePolicyAsync() =>
        app.SeedAsync(_tenant, Principal.User(_organiser), services =>
            RowLevelSecurityAssert.AllTenantTablesProtectedAsync(services.GetRequiredService<RegistrationsDbContext>(), _ct));

    // The check above covers the tables the model has; this one names the projection's, the registrations' and the inbox's, so that a model
    // without one fails too.
    [Theory]
    [InlineData("session_summaries")]
    [InlineData("registrations")]
    [InlineData("yaf_inbox")]
    [InlineData("yaf_inbox_dead")]
    [Control("S4")]
    public async Task Table_HasThePolicyAsync(string table)
    {
        IReadOnlyList<bool> protectedTables = [];

        await app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            protectedTables = await services.GetRequiredService<RegistrationsDbContext>().Database.SqlQuery<bool>(
                $"""
                SELECT c.relrowsecurity AND c.relforcerowsecurity AND EXISTS (
                    SELECT 1 FROM pg_policies p WHERE p.schemaname = n.nspname AND p.tablename = c.relname AND p.policyname = 'yaf_tenant') AS "Value"
                FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = current_schema() AND c.relname = {table}
                """).ToListAsync(_ct).ConfigureAwait(true)).ConfigureAwait(true);

        protectedTables.Should().Equal(true);
    }

    [Fact]
    [Control("S4")]
    public async Task AttendeeOfAnotherTenant_IsNotFoundAsync()
    {
        app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Attendees.All);
        using var organiser = app.CreateClient().As(_organiser, _tenant);
        using var registered = await organiser.PostAsJsonAsync(
            "/api/v1/attendees", new RegisterAttendeeCommand(SyntheticData.Email(1), "Ada", "Lovelace", null), _ct).ConfigureAwait(true);
        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        var (stranger, other) = (UserId.New(), app.NewTenant());
        app.Auth.User(stranger).InTenant(other).With(Capabilities.Attendees.All);
        using var client = app.CreateClient().As(stranger, other);

        using var response = await client.GetAsync(registered.Headers.Location, _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        problem.RootElement.GetProperty("code").GetString().Should().Be(Attendee.Errors.NotFound.Code);
    }

    // A registration of another tenant is not found through the repository, and SQL as the runtime role does not see its row either.
    [Fact]
    [Control("S4")]
    public async Task RegistrationOfAnotherTenant_IsInvisibleAlsoToSqlAsync()
    {
        var other = app.NewTenant();
        var registration = Registration.Submit(RegistrationId.New(), AttendeeId.New(), SessionId.New()).ShouldSucceed();
        await app.SeedAsync(other, Principal.User(_organiser), async services =>
        {
            await services.GetRequiredService<IRegistrationRepository>().AddAsync(registration, _ct).ConfigureAwait(true);
            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        (Registration? Found, int Rows) seen = (null, -1);

        await app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            seen = (
                await services.GetRequiredService<IRegistrationRepository>().FindAsync(registration.Id, _ct).ConfigureAwait(true),
                await services.GetRequiredService<RegistrationsDbContext>().Database.SqlQuery<int>(
                    $"""SELECT count(*)::int AS "Value" FROM registrations WHERE id = {registration.Id.Value}""")
                    .SingleAsync(_ct).ConfigureAwait(true))).ConfigureAwait(true);

        seen.Should().Be(((Registration?)null, 0));
    }
}
