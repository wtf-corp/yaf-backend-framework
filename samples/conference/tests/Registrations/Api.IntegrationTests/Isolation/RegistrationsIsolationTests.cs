using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Auth;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Isolation;

// The tenant isolation of Registrations (16 §3; 05 §11; 09 §5): every tenant-owned table is under row-level security, and an attendee of
// one tenant does not exist for another. Each test acts in tenants of its own on the collection's host.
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

    // The check above covers the tables the model has; this one names the projection's and the inbox's, so that a model without one fails too.
    [Theory]
    [InlineData("session_summaries")]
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
}
