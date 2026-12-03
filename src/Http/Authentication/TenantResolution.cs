using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http.Authorization;

namespace YAF.Http.Authentication;

/// <summary>
/// Finds the tenant of a request from the source that <see cref="TenantResolutionOptions"/> names (<c>08</c> §3; <c>09</c> §4 item 2, §5).
/// A tenant id that is not a UUID is <see cref="HttpErrors.MalformedTenant"/>. A route value or query parameter named
/// <see cref="TenantResolutionOptions.RouteParameter"/> that differs from the tenant found is <see cref="HttpErrors.TenantMismatch"/> and
/// the event <c>tenant.violation</c>, unless the endpoint carries <see cref="CrossTenantAttribute"/>. An authenticated caller must hold a
/// grant in the tenant, otherwise <see cref="AuthorizationErrors.Forbidden"/> and the event <c>authz.denied</c>. An anonymous caller's
/// tenant is taken as given: it selects which tenant's anonymous data is read and grants nothing.
/// </summary>
/// <remarks>The events name the endpoint and the place of the refusal, never a tenant id the request carried. One instance per scope.</remarks>
internal sealed class TenantResolution(
    IOptions<TenantResolutionOptions> options,
    IOptions<JwtAuthOptions> authOptions,
    IPermissionEvaluator evaluator,
    ISecurityEventRecorder recorder)
{
    private const string Section = "TenantResolution";

    /// <summary>
    /// Registers the resolution, with <see cref="TenantResolutionOptions"/> bound to the section <c>TenantResolution</c> and validated when
    /// the host starts. Calling it again changes nothing.
    /// </summary>
    public static void Register(IHostApplicationBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(TenantResolution)))
        {
            return;
        }

        services.AddOptions<TenantResolutionOptions>()
            .Bind(builder.Configuration.GetSection(Section))
            .Validate(resolution => Enum.IsDefined(resolution.Source), $"{Section}:Source must be Header, RouteSegment or Claim.")
            .Validate(resolution => !string.IsNullOrWhiteSpace(resolution.Header), $"{Section}:Header must not be empty.")
            .Validate(resolution => !string.IsNullOrWhiteSpace(resolution.RouteParameter), $"{Section}:RouteParameter must not be empty.")
            .ValidateOnStart();
        services.AddScoped<TenantResolution>();
    }

    /// <summary>
    /// Gets the tenant of <paramref name="context"/> for <paramref name="caller"/>, or <see langword="null"/> when the request names none; a
    /// failure with the error that refuses the request otherwise.
    /// </summary>
    public async ValueTask<Result<TenantId?>> ResolveAsync(HttpContext context, Principal caller, CancellationToken ct)
    {
        var settings = options.Value;
        var request = context.Request;
        var source = settings.Source switch
        {
            TenantSource.Header => request.Headers[settings.Header],
            TenantSource.RouteSegment => RouteValue(request, settings.RouteParameter),
            _ when context.User.Identity?.IsAuthenticated == true =>
                new StringValues([.. context.User.FindAll(authOptions.Value.Claims.Tenant).Select(claim => claim.Value)]),
            _ => StringValues.Empty,
        };

        // One id or none: several values, as several tenant claims, name no single tenant and are refused like a malformed one.
        TenantId? tenant = null;
        if (source.Count == 1 && TenantId.TryParse(source[0], null, out var parsed))
        {
            tenant = parsed;
        }
        else if (source.Count != 0)
        {
            return HttpErrors.MalformedTenant;
        }

        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<CrossTenantAttribute>() is null)
        {
            foreach (var (place, named) in new[] { ("route", RouteValue(request, settings.RouteParameter)), ("query", request.Query[settings.RouteParameter]) })
            {
                foreach (var value in named)
                {
                    if (!TenantId.TryParse(value, null, out var other))
                    {
                        return HttpErrors.MalformedTenant;
                    }

                    if (other != tenant)
                    {
                        Record(SecurityEventTypes.TenantViolation, caller, endpoint, place);
                        return HttpErrors.TenantMismatch;
                    }
                }
            }
        }

        if (tenant is { } id && caller.Kind != PrincipalKind.Anonymous && !await evaluator.HasAnyAsync(caller, id, ct).ConfigureAwait(false))
        {
            Record(SecurityEventTypes.AuthzDenied, caller, endpoint, AuthorizationErrors.Forbidden.Code);
            return AuthorizationErrors.Forbidden;
        }

        return tenant;
    }

    private static StringValues RouteValue(HttpRequest request, string name) =>
        request.RouteValues.TryGetValue(name, out var value) && value is not null ? new StringValues(value.ToString()) : StringValues.Empty;

    private void Record(string type, Principal caller, Endpoint? endpoint, string reason) => recorder.Record(new SecurityEvent
    {
        Type = type,
        Severity = SecurityEventSeverity.Warning,
        Outcome = SecurityEventOutcome.Denied,
        Actor = caller,
        Origin = "http",
        Resource = endpoint?.DisplayName,
        Reason = reason,
    });
}
