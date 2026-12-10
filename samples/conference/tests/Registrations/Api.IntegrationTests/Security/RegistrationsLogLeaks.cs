using System.Net.Http.Json;
using YAF.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Security;

// The log leak suite on the Registrations API (09 §12 item 1; 15 §5; 12 §2, §3): its four tests, inherited, send the probes to
// POST /api/v1/attendees on the collection's host as an organiser with attendees.manage. The first probe registers an attendee whose email,
// names and dietary note are the markers; the second is refused by the validator (no given name), with the same markers. Both carry every
// marker in a header of their own too. Not in the route or the query, which ASP.NET Core's hosting writes to its own records (#1068).
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class RegistrationsLogLeaks(RegistrationsApiHost host) : LogLeaks<Program, RegistrationsDbContext>(host)
{
    protected override IReadOnlyCollection<Permission> Permissions => [Capabilities.Attendees["manage"]];

    protected override IEnumerable<HttpRequestMessage> Probes(LeakMarkers markers)
    {
        ArgumentNullException.ThrowIfNull(markers);
        return RegisterAttendees(markers);
    }

    private static IEnumerable<HttpRequestMessage> RegisterAttendees(LeakMarkers markers)
    {
        yield return RegisterAttendee(markers, new RegisterAttendeeCommand(markers.Email, markers.Name, markers.Name, markers.Secret));
        yield return RegisterAttendee(markers, new RegisterAttendeeCommand(markers.Email, string.Empty, markers.Name, markers.Secret));
    }

    private static HttpRequestMessage RegisterAttendee(LeakMarkers markers, RegisterAttendeeCommand command)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/attendees", UriKind.Relative))
        {
            Content = JsonContent.Create(command),
        };
        request.Headers.Add("X-Contact", markers.All);
        return request;
    }
}
