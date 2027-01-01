using System.Globalization;
using System.Net.Http.Json;
using ParityApp;
using ParityApp.MinimalApis;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Http.Parity.Tests;

// The limits suite against the parity application on minimal APIs (15 §5; 05 §3; plan 0041, T26). The body cases go to POST /items,
// which the suite finds from the JSON body the endpoint says it accepts, and the page size case to GET /items, the
// application's [ListQuery] endpoint, with the items the suite below creates. Each test runs one of the suite's cases on a suite of its
// own, over a host of its own, as MinimalApisParity does. ControllersLimits runs the same cases on the other host.
[Trait("Category", "Docker")]
public sealed class MinimalApisLimits
{
    [Fact]
    public Task AnOversizedBody_IsRefused() => RunAsync(suite => suite.AnOversizedBodyIsRefused());

    [Fact]
    public Task DeepJson_IsRefused() => RunAsync(suite => suite.DeepJsonIsRefused());

    [Fact]
    public Task AnUnknownMember_IsRefused() => RunAsync(suite => suite.AnUnknownMemberIsRefused());

    [Fact]
    public Task AHugePageSize_IsClampedOrRefused() => RunAsync(suite => suite.AHugePageSizeIsClampedOrRefused());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var host = new YafWebApplicationFactory<MinimalApisHost, ParityContext>(ParityServices.ConnectionName);
        await host.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(host)).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<MinimalApisHost, ParityContext> host) : Limits<MinimalApisHost, ParityContext>(host)
    {
        // The list and the create endpoint share the path /items. An item that is not created fails the case here, not as a short page.
        protected override async Task<bool> SeedListAsync(HttpClient caller, string path, int count, CancellationToken ct)
        {
            for (var number = 1; number <= count; number++)
            {
                var item = new { name = string.Create(CultureInfo.InvariantCulture, $"Limits item {number}"), description = (string?)null };
                using var created = await caller.PostAsJsonAsync(new Uri(path, UriKind.Relative), item, ct).ConfigureAwait(false);
                created.EnsureSuccessStatusCode();
            }

            return true;
        }
    }
}
