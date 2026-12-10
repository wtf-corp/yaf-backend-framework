using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Cryptography;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Attendees;

// An attendee is the data subject of its personal members (16 §3; 05 §6): the store keeps the email, the given name and the dietary note
// encrypted with the attendee's key and the email's lookup hash, while the family name, stored in clear for the sorted list, stays readable.
// The attendee is registered through the API; the stored text is read with SQL, as the runtime role under the tenant's row-level security.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class AttendeeProtectionTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly RegistrationsApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public AttendeeProtectionTests(RegistrationsApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Attendees.All);
    }

    [Fact]
    public async Task Email_IsCiphertextInTheRow_AndFoundByItsHashAsync()
    {
        var id = await RegisterAsync(new RegisterAttendeeCommand(SyntheticData.Email(1), "Ada", "Lovelace", null)).ConfigureAwait(true);
        IReadOnlyList<string> email = [];
        IReadOnlyList<Guid> found = [];

        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
        {
            var db = services.GetRequiredService<RegistrationsDbContext>();
            email = await db.Database.SqlQuery<string>($"SELECT email_protected AS \"Value\" FROM attendees WHERE id = {id}")
                .ToListAsync(_ct).ConfigureAwait(true);
            var candidates = services.GetRequiredService<ILookupHasher>().Candidates(SyntheticData.Email(1)).ToArray();
            found = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM attendees WHERE email_hash = ANY({candidates})")
                .ToListAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);

        email.Should().ContainSingle().Which.Should().StartWith("yaf1:s.").And.NotContain("attendee-0001");
        found.Should().Equal(id);
    }

    [Fact]
    public async Task FamilyName_IsAPlainColumnAsync()
    {
        var id = await RegisterAsync(new RegisterAttendeeCommand(SyntheticData.Email(2), "Grace", "Hopper", "Vegan")).ConfigureAwait(true);
        IReadOnlyList<string> stored = [];

        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            stored = await services.GetRequiredService<RegistrationsDbContext>().Database.SqlQuery<string>(
                    $"SELECT unnest(ARRAY[given_name_protected, family_name, dietary_note_protected]) AS \"Value\" FROM attendees WHERE id = {id}")
                .ToListAsync(_ct).ConfigureAwait(true)).ConfigureAwait(true);

        stored.Should().SatisfyRespectively(
            givenName => givenName.Should().StartWith("yaf1:s.").And.NotContain("Grace"),
            familyName => familyName.Should().Be("Hopper"),
            dietaryNote => dietaryNote.Should().StartWith("yaf1:s.").And.NotContain("Vegan"));
    }

    private async Task<Guid> RegisterAsync(RegisterAttendeeCommand command)
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        using var registered = await client.PostAsJsonAsync("/api/v1/attendees", command, _ct).ConfigureAwait(true);
        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await registered.Content.ReadFromJsonAsync<RegisterAttendeeResponse>(_ct).ConfigureAwait(true))!.Id.Value;
    }
}
