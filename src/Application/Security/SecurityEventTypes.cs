namespace YAF.Application.Security;

/// <summary>The security event types that M4's controls record (<c>09</c> §8). Use these constants for <see cref="SecurityEvent.Type"/>.</summary>
public static class SecurityEventTypes
{
    /// <summary><c>authn.failed</c>: an invalid token or key.</summary>
    public const string AuthnFailed = "authn.failed";

    /// <summary><c>authz.denied</c>: a permission, tenant or scope check refused.</summary>
    public const string AuthzDenied = "authz.denied";

    /// <summary><c>authz.privileged_used</c>: a privileged permission was exercised.</summary>
    public const string AuthzPrivilegedUsed = "authz.privileged_used";

    /// <summary><c>authz.undeclared_request</c>: a request type without an authorization marker reached the pipeline.</summary>
    public const string AuthzUndeclaredRequest = "authz.undeclared_request";

    /// <summary><c>tenant.violation</c>: a tenant mismatch on a write, route, message or key.</summary>
    public const string TenantViolation = "tenant.violation";

    /// <summary><c>elevation.started</c>: a cross-tenant or system elevation began, with its reason.</summary>
    public const string ElevationStarted = "elevation.started";

    /// <summary><c>elevation.ended</c>: a cross-tenant or system elevation ended.</summary>
    public const string ElevationEnded = "elevation.ended";

    /// <summary><c>config.insecure_flag</c>: an unsafe option is switched on, acknowledged or in Development (<c>09</c> §9).</summary>
    public const string ConfigInsecureFlag = "config.insecure_flag";
}
