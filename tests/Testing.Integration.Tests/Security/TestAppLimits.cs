using IntegrationTestApp;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The limits suite on the test app (15 §5; plan 0038, T52). The body cases go to POST /notes, the app's one endpoint with a JSON body. It
// accepts {}, so the control body at the limit passes and the oversized case runs; an endpoint that refused {} as malformed would have it
// skipped (plan 0041, T25). The app has no [ListQuery] endpoint, so the page size case is reported as skipped. Each test runs one of the
// suite's tests on a suite of its own, as TestAppTransportSecurity does.
public sealed class TestAppLimits
{
    [Fact]
    [Trait("Category", "Docker")]
    public Task AnOversizedBody_IsRefused() => RunAsync(suite => suite.AnOversizedBodyIsRefused());

    [Fact]
    [Trait("Category", "Docker")]
    public Task DeepJson_IsRefused() => RunAsync(suite => suite.DeepJsonIsRefused());

    [Fact]
    [Trait("Category", "Docker")]
    public Task AnUnknownMember_IsRefused() => RunAsync(suite => suite.AnUnknownMemberIsRefused());

    [Fact]
    [Trait("Category", "Docker")]
    public Task AHugePageSize_IsClampedOrRefused() => RunAsync(suite => suite.AHugePageSizeIsClampedOrRefused());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory)).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : Limits<Program, TestAppContext>(factory);
}
