using IntegrationTestApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The privilege revocation suite on the test app (15 §5; 09 §4 item 6; plan 0018, T53). xUnit runs public classes only, and a public class
// cannot derive from the suite over the app's internal context (CA1515), so each test runs one of the suite's tests on a suite of its own,
// as TestAppTokenAttacks does. The ordinary request is GET /notes/{id} (notes.view; an unknown note is 404, past the check). The test app
// declares no privileged permission, so this factory's capability provider reports notes.export as privileged, which makes the
// hand-written check of GET /notes/export ask the privilege source every time; the sample's suite runs on a privileged permission of its own.
[Trait("Category", "Docker")]
public sealed class TestAppPrivilegeRevocation
{
    private static readonly Permission s_export = Permission.Define("export", privileged: true);
    private static readonly Feature s_notes = Feature.Define("notes", Permission.Define("view"), s_export);

    [Fact]
    public Task Privileged_Revoked_IsRefusedOnTheNextRequest() => RunAsync(suite => suite.PrivilegedRevokedIsRefusedOnTheNextRequest());

    [Fact]
    public Task Ordinary_Revoked_IsRefusedAfterTheCacheLifetime() => RunAsync(suite => suite.OrdinaryRevokedIsRefusedAfterTheCacheLifetime());

    [Fact]
    public Task Ordinary_Revoked_IsRefusedAtOnceAfterEvict() => RunAsync(suite => suite.OrdinaryRevokedIsRefusedAtOnceAfterEvict());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new Factory();
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory)).ConfigureAwait(true);
    }

    private sealed class Factory() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                var app = (ICapabilityProvider)services.Last(service => service.ServiceType == typeof(ICapabilityProvider)).ImplementationInstance!;
                services.AddSingleton<ICapabilityProvider>(new PrivilegedExport(app));
            });
        }
    }

    // The app's capabilities, with notes.export privileged.
    private sealed class PrivilegedExport(ICapabilityProvider app) : ICapabilityProvider
    {
        public IReadOnlyList<Feature> Features => app.Features;

        public Permission? Find(string feature, string permission) =>
            feature == s_notes.Name && permission == s_export.Name ? s_export : app.Find(feature, permission);
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : PrivilegeRevocation<Program, TestAppContext>(factory)
    {
        protected override Permission PrivilegedPermission => s_export;

        protected override Permission OrdinaryPermission => s_notes["view"];

        protected override HttpRequestMessage PrivilegedRequest() => new(HttpMethod.Get, new Uri("/notes/export", UriKind.Relative));

        protected override HttpRequestMessage OrdinaryRequest() => new(HttpMethod.Get, new Uri($"/notes/{Guid.CreateVersion7()}", UriKind.Relative));
    }
}
