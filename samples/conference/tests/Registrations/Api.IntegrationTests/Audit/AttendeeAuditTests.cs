using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Audit;

// The audit trail of the attendees (16 §3; 05 §7): registering an attendee leaves a row in yaf_audit in the change's transaction, whose
// changes hold every personal member as ciphertext only, the family name, which the store keeps in clear, among them. The row is read
// with SQL, as the runtime role under the tenant's row-level security.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class AttendeeAuditTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly RegistrationsApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public AttendeeAuditTests(RegistrationsApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Attendees.All);
    }

    [Fact]
    public async Task Register_WritesAnAuditRowWithoutClearPersonalValuesAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        using var registered = await client.PostAsJsonAsync(
            "/api/v1/attendees", new RegisterAttendeeCommand(SyntheticData.Email(1), "Given-0001", "Family-0001", "Note-0001"), _ct)
            .ConfigureAwait(true);
        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await registered.Content.ReadFromJsonAsync<RegisterAttendeeResponse>(_ct).ConfigureAwait(true))!.Id.Value;
        IReadOnlyList<string> rows = [];

        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            rows = await services.GetRequiredService<RegistrationsDbContext>().Database.SqlQuery<string>(
                    $"SELECT operation || ' ' || actor || ' ' || changes::text AS \"Value\" FROM yaf_audit WHERE entity_id = {id}")
                .ToListAsync(_ct).ConfigureAwait(true)).ConfigureAwait(true);

        var row = rows.Should().ContainSingle().Which;
        row.Should().StartWith($"insert user:{_organiser} ").And.NotContain("attendee-0001").And.NotContain("Given-0001")
            .And.NotContain("Family-0001").And.NotContain("Note-0001").And.NotContain("Hash");
        using var changes = JsonDocument.Parse(row[row.IndexOf('{', StringComparison.Ordinal)..]);
        foreach (var member in new[] { "Email", "GivenName", "FamilyName", "DietaryNote" })
        {
            changes.RootElement.GetProperty(member).GetProperty("new").GetString().Should().StartWith("yaf1:s.", member);
        }
    }
}
