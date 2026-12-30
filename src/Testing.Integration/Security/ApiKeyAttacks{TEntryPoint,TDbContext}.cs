using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Http;
using YAF.Http.Authentication;
using YAF.Persistence.EfCore;
using Xunit;
using Xunit.v3;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The API key attack suite (<c>15</c> §5; <c>09</c> §3, §11): keys in the header <c>X-Api-Key</c> sent to <see cref="ProtectedPath"/> of
/// the factory's app. A malformed, unknown or expired key is refused with <c>401</c> and records <c>authn.failed</c>; a key revoked in the
/// app's store is refused once the cache window of 60 seconds has passed on the factory's
/// <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.Clock"/>; a valid key acts as its owner, with the owner's permissions.
/// After five refused keys from one address in a minute the next key is refused unchecked: <c>429</c>
/// <c>core.authentication.throttled</c> with <c>Retry-After</c>, without a lookup in the store, recording <c>authn.throttled</c> once.
/// </summary>
/// <remarks>
/// The suite reads <see cref="ApiKeyAuthOptions.Enabled"/> of the app. With API keys disabled only
/// <see cref="DisabledSchemeHeaderGrantsNothing"/> runs: a well-formed key on <see cref="ProtectedPath"/> is <c>401</c>
/// <c>core.authorization.unauthenticated</c>, as with no credential, and records no <c>authn.failed</c>. The other tests are reported as
/// skipped with that reason, and with API keys enabled that test is. Each key the suite creates is new, made with the app's
/// <see cref="ApiKeys"/> over its key ring, for a new user in a new tenant, and stored with <see cref="SaveAsync"/>. Keys that need no store
/// are random. The four throttling cases run in a host of their own, built with
/// <see cref="WebApplicationFactory{TEntryPoint}.WithWebHostBuilder"/> and <c>RateLimiting:FailedCredentials:PermitsPerMinute</c> at 5, so
/// that the factory's host keeps the lifted limit. That host asks the factory's <see cref="IApiKeyStore"/>, in a scope of the factory's
/// services, and counts the lookups, so a key stored with <see cref="SaveAsync"/> is found there too.
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogApiKeyAttacks(CatalogApiHost host) : ApiKeyAttacks&lt;Program, CatalogDbContext&gt;(host), IClassFixture&lt;CatalogApiHost&gt;
/// {
///     protected override string ProtectedPath => "/api/v1/sessions";
///     protected override Permission OwnerPermission => Capabilities.Sessions["view"];
/// }
/// </code>
/// </example>
public abstract class ApiKeyAttacks<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    // The longest an app may serve a stored key from its cache (09 §3).
    private static readonly TimeSpan s_cacheWindow = TimeSpan.FromSeconds(60);

    // The refused credentials per address and minute in the throttling cases' host (09 §3).
    private const int FailedCredentialLimit = 5;

    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app the keys are sent to.</param>
    protected ApiKeyAttacks(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>Gets the path of an endpoint that needs <see cref="OwnerPermission"/> in the request's tenant, requested with <c>GET</c>.</summary>
    protected abstract string ProtectedPath { get; }

    /// <summary>Gets the permission of the app's capability catalogue that <see cref="ProtectedPath"/> needs.</summary>
    protected abstract Permission OwnerPermission { get; }

    /// <summary>Stores <paramref name="stored"/> in the app's <see cref="IApiKeyStore"/>, so that it finds the key by its id. A service with
    /// API keys enabled overrides it.</summary>
    /// <param name="stored">What <see cref="ApiKeys.Create"/> returned to store.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>A task that completes when the key is stored.</returns>
    /// <exception cref="NotSupportedException">Not overridden.</exception>
    protected virtual ValueTask SaveAsync(StoredApiKey stored, CancellationToken ct) =>
        throw new NotSupportedException($"Override {nameof(SaveAsync)} to store API keys in the app's {nameof(IApiKeyStore)}.");

    /// <summary>Removes the key with the id <paramref name="keyId"/> from the app's <see cref="IApiKeyStore"/>, as the app revokes a key. A
    /// service with API keys enabled overrides it.</summary>
    /// <param name="keyId">The id of a key stored with <see cref="SaveAsync"/>.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>A task that completes when the store no longer finds the key.</returns>
    /// <exception cref="NotSupportedException">Not overridden.</exception>
    protected virtual ValueTask RevokeAsync(string keyId, CancellationToken ct) =>
        throw new NotSupportedException($"Override {nameof(RevokeAsync)} to revoke API keys in the app's {nameof(IApiKeyStore)}.");

    /// <summary>A key that does not have the form <c>yaf_&lt;key id&gt;_&lt;secret&gt;</c> is <c>401</c> and records
    /// <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task MalformedIs401() => When(enabled: true, () => RefusedAsync(RandomKey()[..^1]));

    /// <summary>A well-formed key whose id the app's store does not know is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task UnknownIs401() => When(enabled: true, () => RefusedAsync(RandomKey()));

    /// <summary>A stored key whose expiry has passed is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task ExpiredIs401() => When(enabled: true, ExpiredAsync);

    /// <summary>A key revoked in the app's store while the app has it cached is <c>401</c>, recording <c>authn.failed</c>, once the cache
    /// window of 60 seconds has passed.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task RevokedWithinTheCacheWindowIsRefusedAfterIt() => When(enabled: true, RevokedAsync);

    /// <summary>A valid key acts as its owner: it passes the check of <see cref="OwnerPermission"/> when its owner holds that permission in
    /// the request's tenant, and is <c>403</c> when its owner does not.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task ValidKeyActsAsOwner() => When(enabled: true, ValidKeyAsync);

    /// <summary>With API keys disabled, a well-formed key in <c>X-Api-Key</c> grants nothing: <c>401</c>
    /// <c>core.authorization.unauthenticated</c>, and no <c>authn.failed</c>, as a request without a credential.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task DisabledSchemeHeaderGrantsNothing() => When(enabled: false, DisabledSchemeAsync);

    /// <summary>After five unknown keys from one address in a minute, each <c>401</c>, the sixth is <c>429</c>
    /// <c>core.authentication.throttled</c> with <c>Retry-After</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task RepeatedUnknownKeysAreThrottled() => When(enabled: true, RepeatedUnknownKeysAsync);

    /// <summary>After five wrong secrets for a stored key's id in a minute, each <c>401</c>, a sixth wrong secret and then the right key are
    /// <c>429</c> <c>core.authentication.throttled</c> with <c>Retry-After</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task RepeatedWrongSecretsForAKnownKeyAreThrottled() => When(enabled: true, RepeatedWrongSecretsAsync);

    /// <summary>Once an address is throttled, its next key is refused without a lookup in the app's <see cref="IApiKeyStore"/>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AThrottledAddressIsRefusedWithoutALookup() => When(enabled: true, WithoutALookupAsync);

    /// <summary>Two throttled requests in one window record <c>authn.throttled</c> once.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task TheEventIsAuthnThrottled() => When(enabled: true, TheEventAsync);

    private async Task ExpiredAsync()
    {
        var (owner, _) = GrantedOwner();
        var created = await CreateKeyAsync(owner, _factory.Clock.Now.AddSeconds(-1)).ConfigureAwait(false);
        await RefusedAsync(created.Key).ConfigureAwait(false);
    }

    private async Task RevokedAsync()
    {
        var (owner, tenant) = GrantedOwner();
        var created = await CreateKeyAsync(owner, _factory.Clock.Now.AddDays(1)).ConfigureAwait(false);
        await AcceptedAsync(created.Key, tenant, "before it was revoked").ConfigureAwait(false);

        await RevokeAsync(created.Stored.KeyId, TestContext.Current.CancellationToken).ConfigureAwait(false);
        _factory.Clock.Advance(s_cacheWindow);
        await RefusedAsync(created.Key).ConfigureAwait(false);
    }

    private async Task ValidKeyAsync()
    {
        var (owner, tenant) = GrantedOwner();
        var created = await CreateKeyAsync(owner, _factory.Clock.Now.AddDays(1)).ConfigureAwait(false);
        await AcceptedAsync(created.Key, tenant, $"with {Name(OwnerPermission)} granted to its owner").ConfigureAwait(false);

        var other = await CreateKeyAsync(UserId.New(), _factory.Clock.Now.AddDays(1)).ConfigureAwait(false);
        var (_, status) = await SendAsync(other.Key, tenant).ConfigureAwait(false);
        if (status != HttpStatusCode.Forbidden)
        {
            throw new YafAssertionException(
                $"Expected 403 from GET {ProtectedPath} with a key whose owner holds no permission, got {(int)status}.");
        }
    }

    private async Task DisabledSchemeAsync()
    {
        var before = _factory.SecurityEvents.Count;
        var (code, status) = await SendAsync(RandomKey(), tenant: null).ConfigureAwait(false);
        var failures = AuthnFailures(before);
        if (status != HttpStatusCode.Unauthorized || code != AuthorizationErrors.Unauthenticated.Code || failures > 0)
        {
            throw new YafAssertionException(
                $"Expected 401 {AuthorizationErrors.Unauthenticated.Code} and no {SecurityEventTypes.AuthnFailed} from GET {ProtectedPath} with " +
                $"API keys disabled; got {(int)status} '{code}' and {failures} event(s).");
        }
    }

    private async Task RepeatedUnknownKeysAsync()
    {
        var (host, _) = ThrottledHost();
        using (host)
        {
            await RefuseFiveAsync(host, RandomKey).ConfigureAwait(false);
            await ThrottledAsync(host, RandomKey(), "an unknown key").ConfigureAwait(false);
        }
    }

    private async Task RepeatedWrongSecretsAsync()
    {
        var (owner, _) = GrantedOwner();
        var created = await CreateKeyAsync(owner, _factory.Clock.Now.AddDays(1)).ConfigureAwait(false);
        var wrongSecret = () => $"yaf_{created.Stored.KeyId}_{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))}";
        var (host, _) = ThrottledHost();
        using (host)
        {
            await RefuseFiveAsync(host, wrongSecret).ConfigureAwait(false);
            await ThrottledAsync(host, wrongSecret(), "a wrong secret for a stored key").ConfigureAwait(false);
            await ThrottledAsync(host, created.Key, "the stored key with its right secret").ConfigureAwait(false);
        }
    }

    private async Task WithoutALookupAsync()
    {
        var (host, store) = ThrottledHost();
        using (host)
        {
            await RefuseFiveAsync(host, RandomKey).ConfigureAwait(false);
            var before = store.Lookups;
            await ThrottledAsync(host, RandomKey(), "an unknown key").ConfigureAwait(false);
            if (before < FailedCredentialLimit || store.Lookups != before)
            {
                throw new YafAssertionException(
                    $"Expected {FailedCredentialLimit} lookups in the {nameof(IApiKeyStore)} for the refused keys and none for the throttled one; " +
                    $"got {before}, then {store.Lookups - before}.");
            }
        }
    }

    private async Task TheEventAsync()
    {
        var (host, _) = ThrottledHost();
        using (host)
        {
            await RefuseFiveAsync(host, RandomKey).ConfigureAwait(false);
            var before = _factory.SecurityEvents.Count;
            await ThrottledAsync(host, RandomKey(), "an unknown key").ConfigureAwait(false);
            await ThrottledAsync(host, RandomKey(), "a second unknown key").ConfigureAwait(false);
            var throttled = _factory.SecurityEvents.Skip(before).Count(recorded => recorded.Type == SecurityEventTypes.AuthnThrottled);
            if (throttled != 1)
            {
                throw new YafAssertionException(
                    $"Expected {SecurityEventTypes.AuthnThrottled} recorded once for two throttled requests in a window, got {throttled}.");
            }
        }
    }

    // A host of its own with the failed-credential limit at 5, whose IApiKeyStore is the factory's, counted.
    private (WebApplicationFactory<TEntryPoint> Host, CountingStore Store) ThrottledHost()
    {
        var store = new CountingStore(_factory.Services);
        var host = _factory.WithWebHostBuilder(builder => builder
            .ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
                [KeyValuePair.Create<string, string?>("RateLimiting:FailedCredentials:PermitsPerMinute", FailedCredentialLimit.ToString(CultureInfo.InvariantCulture))]))
            .ConfigureTestServices(services => services.AddSingleton<IApiKeyStore>(store)));
        return (host, store);
    }

    // Sends five keys of next to the host; each must be 401 with authn.failed.
    private async Task RefuseFiveAsync(WebApplicationFactory<TEntryPoint> host, Func<string> next)
    {
        for (var attempt = 1; attempt <= FailedCredentialLimit; attempt++)
        {
            await RefusedAsync(next(), host).ConfigureAwait(false);
        }
    }

    // Sends the key to the host and requires 429 core.authentication.throttled with Retry-After in whole seconds.
    private async Task ThrottledAsync(WebApplicationFactory<TEntryPoint> host, string key, string what)
    {
        var (code, status, retryAfter) = await SendAsync(host, key, tenant: null).ConfigureAwait(false);
        if (status != HttpStatusCode.TooManyRequests || code != HttpErrors.CredentialsThrottled.Code || retryAfter is not > 0)
        {
            throw new YafAssertionException(
                $"Expected 429 {HttpErrors.CredentialsThrottled.Code} with Retry-After from GET {ProtectedPath} with {what} after " +
                $"{FailedCredentialLimit} refused keys; got {(int)status} '{code}', Retry-After {retryAfter?.ToString(CultureInfo.InvariantCulture) ?? "none"}.");
        }
    }

    // Runs the check, or skips the test unless the app's API keys are as the check needs. The skip is xUnit v3's dynamic skip contract,
    // which Assert.Skip uses too: this package references no assertion library.
    private Task When(bool enabled, Func<Task> check)
    {
        var actual = _factory.Services.GetService<IOptions<ApiKeyAuthOptions>>()?.Value.Enabled == true;
        if (actual != enabled)
        {
            throw new InvalidOperationException(
                $"{DynamicSkipToken.Value}API keys are {(actual ? "enabled" : "disabled")} on this host (Auth:ApiKey:Enabled).");
        }

        return check();
    }

    // A new user, granted OwnerPermission in a new tenant.
    private (UserId Owner, TenantId Tenant) GrantedOwner()
    {
        var (owner, tenant) = (UserId.New(), _factory.NewTenant());
        _factory.Auth.User(owner).InTenant(tenant).With(OwnerPermission);
        return (owner, tenant);
    }

    // A new key of owner, made by the app's ApiKeys and stored with SaveAsync.
    private async Task<CreatedApiKey> CreateKeyAsync(UserId owner, DateTimeOffset expiresAt)
    {
        var scope = _factory.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var created = scope.ServiceProvider.GetRequiredService<ApiKeys>().Create(Principal.User(owner), expiresAt);
            await SaveAsync(created.Stored, TestContext.Current.CancellationToken).ConfigureAwait(false);
            return created;
        }
    }

    // A key of the right form that no app stored: random key id and secret.
    private static string RandomKey() =>
        $"yaf_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}_{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))}";

    private async Task AcceptedAsync(string key, TenantId tenant, string when)
    {
        var (_, status) = await SendAsync(key, tenant).ConfigureAwait(false);
        ApiKeyAcceptance.Check(status, ProtectedPath, when);
    }

    // Sends the key and checks the 401 and the authn.failed events recorded meanwhile. The tests of one class run one after another.
    private async Task RefusedAsync(string key, WebApplicationFactory<TEntryPoint>? host = null)
    {
        var before = _factory.SecurityEvents.Count;
        var (_, status, _) = await SendAsync(host ?? _factory, key, tenant: null).ConfigureAwait(false);
        var failures = AuthnFailures(before);
        if (status != HttpStatusCode.Unauthorized || failures == 0)
        {
            throw new YafAssertionException(
                $"Expected 401 from GET {ProtectedPath} and {SecurityEventTypes.AuthnFailed} recorded; got {(int)status} and {failures} event(s).");
        }
    }

    private int AuthnFailures(int before) => _factory.SecurityEvents.Skip(before).Count(recorded => recorded.Type == SecurityEventTypes.AuthnFailed);

    private async Task<(string? Code, HttpStatusCode Status)> SendAsync(string key, TenantId? tenant)
    {
        var (code, status, _) = await SendAsync(_factory, key, tenant).ConfigureAwait(false);
        return (code, status);
    }

    // Sends GET ProtectedPath with the key to the host, and the tenant in the app's tenant header; returns the problem's code, if any, the
    // status and Retry-After in seconds, if any.
    private async Task<(string? Code, HttpStatusCode Status, int? RetryAfter)> SendAsync(
        WebApplicationFactory<TEntryPoint> host, string key, TenantId? tenant)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ProtectedPath, UriKind.Relative));
        request.Headers.Add("X-Api-Key", key);
        if (tenant is { } id)
        {
            request.Headers.Add(_factory.Services.GetRequiredService<IOptions<TenantResolutionOptions>>().Value.Header, id.ToString());
        }

        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var retryAfter = response.Headers.RetryAfter?.Delta is { } delta ? (int?)delta.TotalSeconds : null;
        try
        {
            using var problem = JsonDocument.Parse(body);
            return (problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null, response.StatusCode, retryAfter);
        }
        catch (JsonException)
        {
            return (null, response.StatusCode, retryAfter);
        }
    }

    private static string Name(Permission permission) => $"{permission.Feature}.{permission.Name}";

    // The throttling host's store: asks the factory's IApiKeyStore, in a scope of the factory's services, and counts the lookups.
    private sealed class CountingStore(IServiceProvider services) : IApiKeyStore
    {
        private int _lookups;

        public int Lookups => Volatile.Read(ref _lookups);

        public async ValueTask<StoredApiKey?> FindAsync(string keyId, CancellationToken ct)
        {
            Interlocked.Increment(ref _lookups);
            var scope = services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                return await scope.ServiceProvider.GetRequiredService<IApiKeyStore>().FindAsync(keyId, ct).ConfigureAwait(false);
            }
        }
    }
}

/// <summary>The acceptance step of <see cref="ApiKeyAttacks{TEntryPoint, TDbContext}"/>: whether the request of a valid key passed.</summary>
internal static class ApiKeyAcceptance
{
    // Only a success accepts the key: a 404 from a wrong path or a 500 shows nothing about it (#1294).
    public static void Check(HttpStatusCode status, string path, string when)
    {
        if ((int)status is < 200 or > 299)
        {
            throw new YafAssertionException($"Expected GET {path} to succeed (2xx) with a valid key {when}, got {(int)status}.");
        }
    }
}
