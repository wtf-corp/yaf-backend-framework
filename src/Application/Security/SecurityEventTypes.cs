namespace YAF.Application.Security;

/// <summary>The security event types that YAF's controls record (<c>09</c> §8). Use these constants for <see cref="SecurityEvent.Type"/>.</summary>
public static class SecurityEventTypes
{
    /// <summary><c>authn.failed</c>: an invalid token or key.</summary>
    public const string AuthnFailed = "authn.failed";

    /// <summary><c>authn.throttled</c>: the failed-credential limit refused a client address (warning; once per address and window, <c>09</c> §3).</summary>
    public const string AuthnThrottled = "authn.throttled";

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

    /// <summary><c>crypto.decrypt_failed</c>: a protected value could not be decrypted.</summary>
    public const string CryptoDecryptFailed = "crypto.decrypt_failed";

    /// <summary><c>crypto.key_missing</c>: a key that a protected value names is not in its key ring.</summary>
    public const string CryptoKeyMissing = "crypto.key_missing";

    /// <summary><c>crypto.key_rotated</c>: a key ring got a new current key.</summary>
    public const string CryptoKeyRotated = "crypto.key_rotated";

    /// <summary><c>crypto.subject_key_destroyed</c>: a data subject's key was destroyed on erasure (<c>11</c>).</summary>
    public const string CryptoSubjectKeyDestroyed = "crypto.subject_key_destroyed";

    /// <summary><c>audit.chain_broken</c>: audit verification found a mismatch or a sealed row missing (critical).</summary>
    public const string AuditChainBroken = "audit.chain_broken";

    /// <summary><c>audit.seal_lag</c>: unsealed audit rows are older than <c>Audit:SealLagThreshold</c>.</summary>
    public const string AuditSealLag = "audit.seal_lag";

    /// <summary><c>audit.partition_dropped</c>: the retention job dropped an expired audit partition after its checkpoint.</summary>
    public const string AuditPartitionDropped = "audit.partition_dropped";

    /// <summary><c>outbox.parked</c>: the relay gave up on an outbox row after its last attempt.</summary>
    public const string OutboxParked = "outbox.parked";

    /// <summary><c>jobs.parked</c>: the job runner gave up on a job after its last attempt (<c>07</c> §1.1).</summary>
    public const string JobsParked = "jobs.parked";

    /// <summary><c>outbox.discarded</c>: an operator discarded a parked outbox row (warning; actor, reason, message id, type).</summary>
    public const string OutboxDiscarded = "outbox.discarded";
}
