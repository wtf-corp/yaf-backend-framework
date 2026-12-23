using System.Reflection;
using System.Runtime.CompilerServices;
using YAF.Application.Security;

namespace Application.Tests.Security;

public sealed class SecurityEventTests
{
    [Fact]
    public void Types_AreTheNamesOfTheSpecification()
    {
        var constants = typeof(SecurityEventTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .ToDictionary(field => field.Name, field => (string?)field.GetRawConstantValue());

        constants.Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            ["AuthnFailed"] = "authn.failed",
            ["AuthnThrottled"] = "authn.throttled",
            ["AuthzDenied"] = "authz.denied",
            ["AuthzPrivilegedUsed"] = "authz.privileged_used",
            ["AuthzUndeclaredRequest"] = "authz.undeclared_request",
            ["TenantViolation"] = "tenant.violation",
            ["ElevationStarted"] = "elevation.started",
            ["ElevationEnded"] = "elevation.ended",
            ["ConfigInsecureFlag"] = "config.insecure_flag",
            ["CryptoDecryptFailed"] = "crypto.decrypt_failed",
            ["CryptoKeyMissing"] = "crypto.key_missing",
            ["CryptoKeyRotated"] = "crypto.key_rotated",
            ["CryptoSubjectKeyDestroyed"] = "crypto.subject_key_destroyed",
            ["AuditChainBroken"] = "audit.chain_broken",
            ["AuditSealLag"] = "audit.seal_lag",
            ["AuditPartitionDropped"] = "audit.partition_dropped",
            ["OutboxParked"] = "outbox.parked",
            ["OutboxDiscarded"] = "outbox.discarded",
            ["JobsParked"] = "jobs.parked",
        });
    }

    [Fact]
    public void JobsParked_IsNamedAsTheSpecificationNamesIt()
    {
        SecurityEventTypes.JobsParked.Should().Be("jobs.parked");
    }

    [Fact]
    public void AuthnThrottled_IsNamedAsTheSpecificationNamesIt()
    {
        SecurityEventTypes.AuthnThrottled.Should().Be("authn.throttled");
    }

    [Fact]
    public void Event_RequiresAType()
    {
        var type = typeof(SecurityEvent).GetProperty(nameof(SecurityEvent.Type))!;

        type.IsDefined(typeof(RequiredMemberAttribute)).Should().BeTrue();
        typeof(SecurityEvent).GetProperties().Where(property => property.IsDefined(typeof(RequiredMemberAttribute)))
            .Should().ContainSingle().Which.Should().BeSameAs(type);
    }

    [Fact]
    public void Event_WithCopiesAndChanges()
    {
        var denied = new SecurityEvent { Type = SecurityEventTypes.AuthzDenied, Severity = SecurityEventSeverity.Warning, Outcome = SecurityEventOutcome.Denied };

        var changed = denied with { Reason = "core.authorization.forbidden" };

        changed.Should().NotBeSameAs(denied);
        changed.Type.Should().Be(SecurityEventTypes.AuthzDenied);
        changed.Severity.Should().Be(SecurityEventSeverity.Warning);
        changed.Outcome.Should().Be(SecurityEventOutcome.Denied);
        changed.Reason.Should().Be("core.authorization.forbidden");
        denied.Reason.Should().BeNull();
    }
}
