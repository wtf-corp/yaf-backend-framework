using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Http.Authentication;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The API key attack suite on the test app (15 §5; 09 §3; plan 0023, T61). The test app enables API keys with its TestApiKeyStore, so every
// case runs: nine on the app as it starts (the four throttling cases in a host of the suite's own), and the disabled scheme's case on a factory that sets Auth:ApiKey:Enabled to false. xUnit runs
// public classes only, and a public class cannot derive from the suite over the app's internal context (CA1515), so each test runs one of
// the suite's tests on a suite of its own, over a factory of its own, as TestAppTokenAttacks does.
[Trait("Category", "Docker")]
public sealed class TestAppApiKeyAttacks
{
    [Fact]
    public Task Malformed_Is401() => RunAsync(new YafWebApplicationFactory<Program, TestAppContext>("app"), suite => suite.MalformedIs401());

    [Fact]
    public Task Unknown_Is401() => RunAsync(new YafWebApplicationFactory<Program, TestAppContext>("app"), suite => suite.UnknownIs401());

    [Fact]
    public Task Expired_Is401() => RunAsync(new YafWebApplicationFactory<Program, TestAppContext>("app"), suite => suite.ExpiredIs401());

    [Fact]
    public Task RevokedWithinTheCacheWindow_RefusedAfterIt() =>
        RunAsync(new YafWebApplicationFactory<Program, TestAppContext>("app"), suite => suite.RevokedWithinTheCacheWindowIsRefusedAfterIt());

    [Fact]
    public Task ValidKey_ActsAsOwner() => RunAsync(new YafWebApplicationFactory<Program, TestAppContext>("app"), suite => suite.ValidKeyActsAsOwner());

    [Fact]
    public Task RepeatedUnknownKeys_AreThrottled() =>
        RunAsync(new YafWebApplicationFactory<Program, TestAppContext>("app"), suite => suite.RepeatedUnknownKeysAreThrottled());

    [Fact]
    public Task RepeatedWrongSecretsForAKnownKey_AreThrottled() =>
        RunAsync(new YafWebApplicationFactory<Program, TestAppContext>("app"), suite => suite.RepeatedWrongSecretsForAKnownKeyAreThrottled());

    [Fact]
    public Task AThrottledAddress_IsRefusedWithoutALookup() =>
        RunAsync(new YafWebApplicationFactory<Program, TestAppContext>("app"), suite => suite.AThrottledAddressIsRefusedWithoutALookup());

    [Fact]
    public Task TheEvent_IsAuthnThrottled() =>
        RunAsync(new YafWebApplicationFactory<Program, TestAppContext>("app"), suite => suite.TheEventIsAuthnThrottled());

    [Fact]
    public Task DisabledScheme_HeaderGrantsNothing() => RunAsync(new DisabledFactory(), suite => suite.DisabledSchemeHeaderGrantsNothing());

    private static async Task RunAsync(YafWebApplicationFactory<Program, TestAppContext> factory, Func<Suite, Task> attack)
    {
        using (factory)
        {
            await factory.InitializeAsync().ConfigureAwait(true);
            await attack(new Suite(factory, factory.Services.GetRequiredService<TestApiKeyStore>())).ConfigureAwait(true);
        }
    }

    // The test app with API keys turned off, as a service that never enables them. A setting, so that Program sees it.
    private sealed class DisabledFactory() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Auth:ApiKey:Enabled", "false");
            base.ConfigureWebHost(builder);
        }
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory, TestApiKeyStore store)
        : ApiKeyAttacks<Program, TestAppContext>(factory)
    {
        protected override string ProtectedPath => "/notes/export";

        protected override Permission OwnerPermission => TestAppCapabilities.Notes["export"];

        protected override ValueTask SaveAsync(StoredApiKey stored, CancellationToken ct)
        {
            store.Save(stored);
            return ValueTask.CompletedTask;
        }

        protected override ValueTask RevokeAsync(string keyId, CancellationToken ct)
        {
            store.Revoke(keyId);
            return ValueTask.CompletedTask;
        }
    }
}
