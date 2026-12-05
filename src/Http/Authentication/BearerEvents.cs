using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application.Authorization;
using YAF.Application.Security;
using YAF.Application.Telemetry;

namespace YAF.Http.Authentication;

/// <summary>
/// The events of every JWT bearer scheme (<c>09</c> §3, §8). A refused token records <c>authn.failed</c> with the kind of the validation
/// failure as its reason and writes log event 3002 with the error code, never the token. A challenge is answered with a <c>401</c> problem
/// document and <c>WWW-Authenticate: Bearer</c>: <see cref="HttpErrors.InvalidToken"/> with <c>error="invalid_token"</c> when a token was
/// refused, <see cref="AuthorizationErrors.Unauthenticated"/> when there was none. The response does not say which check failed.
/// </summary>
/// <remarks>One instance per scope, set as the events type of every bearer scheme by <see cref="ExecutionContextMiddleware"/>.</remarks>
internal sealed partial class BearerEvents(ISecurityEventRecorder recorder, ILogger<BearerEvents> logger) : JwtBearerEvents
{
    /// <inheritdoc/>
    public override Task AuthenticationFailed(AuthenticationFailedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var reason = context.Exception.GetType().Name;
        recorder.Record(new SecurityEvent
        {
            Type = SecurityEventTypes.AuthnFailed,
            Severity = SecurityEventSeverity.Warning,
            Outcome = SecurityEventOutcome.Failure,
            Reason = reason,
        });
        Log.AuthnFailed(logger, HttpErrors.InvalidToken.Code, reason);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public override async Task Challenge(JwtBearerChallengeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.HandleResponse();
        var refused = context.AuthenticateFailure is not null;
        var httpContext = context.HttpContext;
        httpContext.Response.Headers.WWWAuthenticate = refused ? "Bearer error=\"invalid_token\"" : "Bearer";
        var error = refused ? HttpErrors.InvalidToken : AuthorizationErrors.Unauthenticated;
        var mapper = httpContext.RequestServices.GetRequiredService<IProblemDetailsMapper>();
        await TypedResults.Problem(mapper.Map([error.ToError()], httpContext)).ExecuteAsync(httpContext).ConfigureAwait(false);
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.AuthnFailed, EventName = nameof(TelemetryCatalog.AuthnFailed), Level = LogLevel.Warning, Message = "Refused a bearer token with {ErrorCode}: {Failure}")]
        public static partial void AuthnFailed(ILogger logger, string errorCode, string failure);
    }
}
