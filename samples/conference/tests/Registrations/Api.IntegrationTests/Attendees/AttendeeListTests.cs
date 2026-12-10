using System.Net;
using System.Net.Http.Json;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Attendees;

// Listing attendees over HTTP (16 §3; 05 §3, §6): the store sorts them by the family name it keeps in clear, and the read model returns the
// encrypted email and given name in clear through the helper. The test acts as a new organiser in a tenant of its own and registers the
// attendees through the API.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class AttendeeListTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly RegistrationsApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public AttendeeListTests(RegistrationsApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Attendees.All);
    }

    [Fact]
    public async Task List_IsSortedByFamilyNameAndReturnsClearValuesAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        (int Index, string Given, string Family)[] attendees = [(1, "Ada", "Lovelace"), (2, "Charles", "Babbage"), (3, "Grace", "Hopper")];
        foreach (var (index, given, family) in attendees)
        {
            using var registered = await client.PostAsJsonAsync(
                "/api/v1/attendees", new RegisterAttendeeCommand(SyntheticData.Email(index), given, family, null), _ct).ConfigureAwait(true);
            registered.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        using var response = await client.GetAsync(new Uri("/api/v1/attendees", UriKind.Relative), _ct).ConfigureAwait(true);
        var list = await response.Content.ReadFromJsonAsync<ListAttendeesResponse>(_ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        list!.Items.Select(attendee => (attendee.FamilyName, attendee.GivenName, attendee.Email)).Should().Equal(
            ("Babbage", "Charles", SyntheticData.Email(2)),
            ("Hopper", "Grace", SyntheticData.Email(3)),
            ("Lovelace", "Ada", SyntheticData.Email(1)));
        list.HasMore.Should().BeFalse();
    }
}
