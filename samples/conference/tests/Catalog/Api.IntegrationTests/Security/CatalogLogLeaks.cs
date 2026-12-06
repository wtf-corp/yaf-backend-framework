using System.Net.Http.Json;
using YAF.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Security;

// The log leak suite on the catalog API (15 §5; 16 §3; plan 0020, T48): its four tests, inherited, send the probes to POST /api/v1/sessions
// on the collection's host as an organiser with sessions.manage. The first probe creates a session whose title is the name marker; the
// second is refused by the validator (capacity 0), with the name marker in the title too. Both carry every marker in a header of their own.
// Not in the route or the query, which ASP.NET Core's hosting writes to its own records (#1068).
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class CatalogLogLeaks(CatalogApiHost host) : LogLeaks<Program, CatalogDbContext>(host)
{
    protected override IReadOnlyCollection<Permission> Permissions => [Capabilities.Sessions["manage"]];

    protected override IEnumerable<HttpRequestMessage> Probes(LeakMarkers markers)
    {
        ArgumentNullException.ThrowIfNull(markers);
        return CreateSessions(markers);
    }

    private static IEnumerable<HttpRequestMessage> CreateSessions(LeakMarkers markers)
    {
        yield return CreateSession(markers, new CreateSessionCommand(markers.Name, 12, "talk", 0m, "EUR"));
        yield return CreateSession(markers, new CreateSessionCommand(markers.Name, 0, "talk", 0m, "EUR"));
    }

    private static HttpRequestMessage CreateSession(LeakMarkers markers, CreateSessionCommand command)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/sessions", UriKind.Relative))
        {
            Content = JsonContent.Create(command),
        };
        request.Headers.Add("X-Contact", markers.All);
        return request;
    }
}
