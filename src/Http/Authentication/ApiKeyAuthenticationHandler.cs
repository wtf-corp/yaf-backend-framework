using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Security;
using YAF.Application.Telemetry;

namespace YAF.Http.Authentication;

/// <summary>
/// The API key scheme (<c>09</c> §3), to which the policy scheme <c>Bearer</c> sends a request with the header <c>X-Api-Key</c>. A key of
/// the right form whose stored key the <see cref="IApiKeyStore"/> finds, whose secret <see cref="ApiKeys.Verify"/> accepts and that has not
/// expired authenticates as the stored key's owner (<see cref="ApiKeyIdentity"/>). Any other is refused: it records <c>authn.failed</c>
/// (<c>09</c> §8) with the kind of the failure as its reason and writes log event 3002 with the key id, never the key, and the challenge
/// is a <c>401</c> problem document with <see cref="AuthorizationErrors.Unauthenticated"/>, which does not say which check failed. Each
/// refusal counts against the client address in the <see cref="FailedCredentialThrottle"/>; over its limit a key is refused before it is
/// parsed or looked up, and the challenge is <c>429</c> <see cref="HttpErrors.CredentialsThrottled"/> with <c>Retry-After</c>.
/// </summary>
/// <remarks>Resolved per request, with <see cref="ApiKeys"/> over the scoped key ring. Stored keys come through the
/// <see cref="ApiKeyCache"/>; the secret and the expiry are checked on every request.</remarks>
internal sealed partial class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    ApiKeys apiKeys,
    IApiKeyStore store,
    ApiKeyCache cache,
    ISecurityEventRecorder recorder,
    FailedCredentialThrottle throttle,
    TimeProvider timeProvider)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    /// <summary>The header that carries the key.</summary>
    public const string Header = "X-Api-Key";

    // Set when this request's key was refused unchecked; the handler is created per request.
    private TimeSpan? _throttled;

    /// <inheritdoc/>
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var values = Request.Headers[Header];
        if (values.Count == 0)
        {
            return AuthenticateResult.NoResult();
        }

        if (throttle.Check(Context, recorder) is { } retryAfter)
        {
            _throttled = retryAfter;
            return AuthenticateResult.Fail("The client is over the limit of refused credentials.");
        }

        if (values.Count != 1 || !ApiKeys.TryParse(values[0], out var keyId, out var secret))
        {
            return Refuse(keyId: null, "Malformed");
        }

        var stored = await cache.FindAsync(keyId, store, Context.RequestAborted).ConfigureAwait(false);
        // A store that gives back a key of another id would let one key's secret stand for another id: fail closed (Q4).
        if (stored is null || !string.Equals(stored.KeyId, keyId, StringComparison.Ordinal))
        {
            return Refuse(keyId, "UnknownKey");
        }

        bool verified;
        try
        {
            verified = apiKeys.Verify(stored, secret);
        }
        catch (CryptographicException)
        {
            // The pepper key the hash names has left the ring: fail closed.
            return Refuse(keyId, "UnknownPepperKey");
        }

        if (!verified)
        {
            return Refuse(keyId, "InvalidSecret");
        }

        if (stored.ExpiresAt <= timeProvider.GetUtcNow())
        {
            return Refuse(keyId, "Expired");
        }

        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ApiKeyIdentity(stored.Owner)), Scheme.Name));
    }

    /// <inheritdoc/>
    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (_throttled is { } retryAfter)
        {
            await FailedCredentialThrottle.ChallengeAsync(Context, retryAfter).ConfigureAwait(false);
            return;
        }

        var mapper = Context.RequestServices.GetRequiredService<IProblemDetailsMapper>();
        await TypedResults.Problem(mapper.Map([AuthorizationErrors.Unauthenticated.ToError()], Context)).ExecuteAsync(Context).ConfigureAwait(false);
    }

    private AuthenticateResult Refuse(string? keyId, string failure)
    {
        recorder.Record(new SecurityEvent
        {
            Type = SecurityEventTypes.AuthnFailed,
            Severity = SecurityEventSeverity.Warning,
            Outcome = SecurityEventOutcome.Failure,
            Reason = failure,
        });
        RefusalLog.AuthnFailed(Logger, keyId, failure);
        throttle.Count(Context);
        return AuthenticateResult.Fail("The API key was refused.");
    }

    // Without EventName: the logging generator refuses a second explicit event name AuthnFailed in the assembly (LOGGEN027), which
    // BearerEvents has. The name defaults to the method's, so the event is 3002 AuthnFailed all the same.
    private static partial class RefusalLog
    {
        [LoggerMessage(EventId = TelemetryCatalog.AuthnFailed, Level = LogLevel.Warning, Message = "Refused the API key {KeyId}: {Failure}")]
        public static partial void AuthnFailed(ILogger logger, string? keyId, string failure);
    }
}
