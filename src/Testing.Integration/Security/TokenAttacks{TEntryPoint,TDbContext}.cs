using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using YAF.Application.Authorization;
using YAF.Application.Security;
using YAF.Persistence.EfCore;
using Xunit;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The token attack suite (<c>15</c> §5; <c>09</c> §11, §12): ten requests to <see cref="ProtectedPath"/> of the factory's app, each with a
/// token that must be refused with <c>401</c>, in Development as in every other environment.
/// </summary>
/// <remarks>
/// A token signed with no key or another key, an HMAC token signed with the issuer's public key, a wrong issuer or audience, an expired or
/// not yet valid token, and a token above the token library's size limit are refused by the bearer handler, which records
/// <c>authn.failed</c>. A request without a token, and a valid token without a subject, carry no identity: they are answered with
/// <c>core.authorization.unauthenticated</c> and record no <c>authn.failed</c>. Each token is a token of the factory's test issuer with one
/// thing changed, and the six attacks on a claim are signed with the issuer's own key, so that each refusal is caused by that one change.
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogTokenAttacks(CatalogApiHost host) : TokenAttacks&lt;Program, CatalogDbContext&gt;(host), IClassFixture&lt;CatalogApiHost&gt;
/// {
///     protected override string ProtectedPath => "/api/v1/sessions";
/// }
/// </code>
/// </example>
public abstract class TokenAttacks<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app the attacks are sent to.</param>
    protected TokenAttacks(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>Gets the path of an endpoint that needs an authenticated caller, requested with <c>GET</c>.</summary>
    protected abstract string ProtectedPath { get; }

    /// <summary>A request without a token is <c>401</c> <c>core.authorization.unauthenticated</c> and records no <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task NoTokenIs401Unauthenticated() => RefusedAsync(token: null, authnFailed: false);

    /// <summary>An unsigned token, <c>alg</c> <c>none</c>, is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AlgNoneIs401AuthnFailed() => RefusedAsync(AttackTokens.AlgNone(), authnFailed: true);

    /// <summary>A token signed with a key that is not the issuer's is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task OtherKeyIs401AuthnFailed() => RefusedAsync(AttackTokens.OtherKey(), authnFailed: true);

    /// <summary>An HS256 token whose secret is the issuer's public key is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task HmacWithPublicKeyIs401AuthnFailed() => RefusedAsync(AttackTokens.HmacWithPublicKey(), authnFailed: true);

    /// <summary>A token of another issuer is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task WrongIssuerIs401AuthnFailed() => RefusedAsync(AttackTokens.WrongIssuer(), authnFailed: true);

    /// <summary>A token for another audience is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task WrongAudienceIs401AuthnFailed() => RefusedAsync(AttackTokens.WrongAudience(), authnFailed: true);

    /// <summary>An expired token is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task ExpiredIs401AuthnFailed() => RefusedAsync(AttackTokens.Expired(), authnFailed: true);

    /// <summary>A token that is not yet valid is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task NotYetValidIs401AuthnFailed() => RefusedAsync(AttackTokens.NotYetValid(), authnFailed: true);

    /// <summary>A valid token without a subject is <c>401</c> <c>core.authorization.unauthenticated</c> and records no
    /// <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task MissingSubjectIs401Unauthenticated() => RefusedAsync(AttackTokens.MissingSubject(), authnFailed: false);

    /// <summary>A token above the token library's size limit is <c>401</c> and records <c>authn.failed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task OversizedIs401AuthnFailed() => RefusedAsync(AttackTokens.Oversized(), authnFailed: true);

    // Sends the request and checks the answer and the authn.failed events recorded meanwhile. The tests of one class run one after another.
    private async Task RefusedAsync(string? token, bool authnFailed)
    {
        var ct = TestContext.Current.CancellationToken;
        var before = _factory.SecurityEvents.Count;
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ProtectedPath, UriKind.Relative));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        var failures = _factory.SecurityEvents.Skip(before).Count(recorded => recorded.Type == SecurityEventTypes.AuthnFailed);

        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            throw new YafAssertionException($"Expected 401 from GET {ProtectedPath}, got {(int)response.StatusCode}.");
        }

        if (authnFailed && failures == 0)
        {
            throw new YafAssertionException($"Expected the refused token to record {SecurityEventTypes.AuthnFailed}; none was recorded.");
        }

        if (!authnFailed)
        {
            var code = await CodeAsync(response, ct).ConfigureAwait(false);
            if (code != AuthorizationErrors.Unauthenticated.Code || failures > 0)
            {
                throw new YafAssertionException(
                    $"Expected {AuthorizationErrors.Unauthenticated.Code} and no {SecurityEventTypes.AuthnFailed}; got code '{code}' and {failures} event(s).");
            }
        }
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            using var problem = JsonDocument.Parse(body);
            return problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
