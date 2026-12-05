using System.Net.Http.Json;
using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using YAF.Application.Authorization;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The log leak suite on the test app (15 §5; 12 §2, §3; plan 0020, T44). xUnit runs public classes only, and a public class cannot derive
// from the suite over the app's internal context (CA1515), so each test runs one of the suite's tests on a suite of its own, as
// TestAppTokenAttacks does. The probes go to GET /notes/{id} (notes.view; an unknown note is 404, past the check, through the YAF pipeline)
// with the markers in a JSON body and in a header of their own. Not in the route or the query: ASP.NET Core's hosting writes the path and
// the query in its "Request starting" record (Information) and the path in the scope it opens for every record of the request, and the
// suite finds a marker there (plan 0020, T44, the pull request's deviation).
[Trait("Category", "Docker")]
public sealed class TestAppLogLeaks
{
    [Fact]
    public Task Markers_AreInNoLogRecord() => RunAsync(suite => suite.MarkersAreInNoLogRecord());

    [Fact]
    public Task Markers_AreInNoSpanAttribute() => RunAsync(suite => suite.MarkersAreInNoSpanAttribute());

    [Fact]
    public Task Markers_AreInNoMetricTag() => RunAsync(suite => suite.MarkersAreInNoMetricTag());

    [Fact]
    public Task BearerToken_IsInNoLogRecord() => RunAsync(suite => suite.BearerTokenIsInNoLogRecord());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory)).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : LogLeaks<Program, TestAppContext>(factory)
    {
        protected override IReadOnlyCollection<Permission> Permissions => [TestAppCapabilities.Notes["view"]];

        protected override IEnumerable<HttpRequestMessage> Probes(LeakMarkers markers)
        {
            yield return new HttpRequestMessage(HttpMethod.Get, Note()) { Content = JsonContent.Create(markers.All) };

            var header = new HttpRequestMessage(HttpMethod.Get, Note());
            header.Headers.Add("X-Leak", markers.All);
            yield return header;
        }

        private static Uri Note() => new($"/notes/{Guid.CreateVersion7()}", UriKind.Relative);
    }
}
