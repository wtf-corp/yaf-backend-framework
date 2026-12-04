using IntegrationTestApp;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The authorization inventory suite on the test app (15 §5; 08 §2; plan 0018, T52). xUnit runs public classes only, and a public class
// cannot derive from the suite over the app's internal context (CA1515), so each test runs one of the suite's tests on a suite of its own,
// as TestAppTokenAttacks does. The suite is created in this file, so its approved file is authorization.approved.txt next to it. The test
// app has two deliberate faults, each the only failure of its check: /undeclared dispatches no request and declares nothing, and
// /context/open lets anonymous callers through to the [UserScoped] GetContextQuery. The two tests assert the suite's message, since that is
// what names the endpoint at fault.
[Trait("Category", "Docker")]
public sealed class TestAppAuthorizationInventory
{
    [Fact]
    public Task Inventory_MatchesTheApprovedFile() => RunAsync(suite => suite.InventoryMatchesTheApprovedFile());

    [Fact]
    public async Task EndpointWithoutRequestOrDeclaration_Fails()
    {
        var check = () => RunAsync(suite => suite.EveryEndpointDeclaresItsAccess());

        (await check.Should().ThrowAsync<YafAssertionException>()).Which.Message.Should()
            .Be("GET /undeclared dispatches no request and declares no access.");
    }

    [Fact]
    public async Task HandWrittenAttribute_ThatDiffersFromTheMarker_Fails()
    {
        var check = () => RunAsync(suite => suite.EveryEndpointMatchesItsRequestMarker());

        (await check.Should().ThrowAsync<YafAssertionException>()).Which.Message.Should()
            .Be("GET /context/open is 'anonymous -', but its request IntegrationTestApp.Authorization.GetContextQuery declares 'authenticated -'.");
    }

    private static async Task RunAsync(Action<Suite> check)
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        check(new Suite(factory));
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : AuthorizationInventory<Program, TestAppContext>(factory);
}
