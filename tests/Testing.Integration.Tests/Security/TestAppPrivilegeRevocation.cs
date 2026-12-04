using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using YAF.Application.Authorization;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The privilege revocation suite on the test app (15 §5; 09 §4 item 6; plan 0018, T53). xUnit runs public classes only, and a public class
// cannot derive from the suite over the app's internal context (CA1515), so each test runs one of the suite's tests on a suite of its own,
// as TestAppTokenAttacks does. The ordinary request is GET /notes/{id} (notes.view; an unknown note is 404, past the check). The privileged
// request is GET /notes/export: the test app declares notes.export privileged, so its hand-written check asks the privilege source every time.
[Trait("Category", "Docker")]
public sealed class TestAppPrivilegeRevocation
{
    [Fact]
    public Task Privileged_Revoked_IsRefusedOnTheNextRequest() => RunAsync(suite => suite.PrivilegedRevokedIsRefusedOnTheNextRequest());

    [Fact]
    public Task Ordinary_Revoked_IsRefusedAfterTheCacheLifetime() => RunAsync(suite => suite.OrdinaryRevokedIsRefusedAfterTheCacheLifetime());

    [Fact]
    public Task Ordinary_Revoked_IsRefusedAtOnceAfterEvict() => RunAsync(suite => suite.OrdinaryRevokedIsRefusedAtOnceAfterEvict());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory)).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : PrivilegeRevocation<Program, TestAppContext>(factory)
    {
        protected override Permission PrivilegedPermission => TestAppCapabilities.Notes["export"];

        protected override Permission OrdinaryPermission => TestAppCapabilities.Notes["view"];

        protected override HttpRequestMessage PrivilegedRequest() => new(HttpMethod.Get, new Uri("/notes/export", UriKind.Relative));

        protected override HttpRequestMessage OrdinaryRequest() => new(HttpMethod.Get, new Uri($"/notes/{Guid.CreateVersion7()}", UriKind.Relative));
    }
}
