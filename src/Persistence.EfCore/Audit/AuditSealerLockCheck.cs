using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Infrastructure.Workers;
using YAF.Persistence.EfCore.Workers;

namespace YAF.Persistence.EfCore.Audit;

// Fails the start of an audited host that has no lock to seal under (07 §4, amendment of 2026-12-17; 10 §1, fail at startup): the app calls
// no AddYafSingletonWorker for the sealer, so the worker host's own check would not name the remedies. It also fails the start of one without
// the execution context services of AddYafApplication, in which the sealer can neither take a lease lock nor open its scope (deny by default,
// the owner's decision of 2026-12-18 on #1968). A migrator seals nothing and is not checked. The failure is reported as every start check's is.
internal sealed class AuditSealerLockCheck(IServiceProviderIsService services, Type context, bool migrator) : IStartupCheck
{
    public string Name => "audit-sealer-lock";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        if (migrator)
        {
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }

        var failures = new List<string>();
        if (!services.IsService(typeof(IDistributedLock)))
        {
            failures.Add($"{context.FullName} keeps the audit trail, and its sealer runs under a lock, but this host has none: "
                + $"implement {nameof(ILeasesDbContext)} on {context.Name} and add a migration, so that the leases are kept in yaf_leases, or set "
                + "ConnectionStrings:<name>-direct, with the connection name given to AddYafPostgres, for a session advisory lock.");
        }

        if (!services.IsService(typeof(IExecutionContextScopeFactory)))
        {
            failures.Add($"{context.FullName} keeps the audit trail, and its sealer runs as the system principal, but this host has no "
                + "execution context services: call AddYafApplication.");
        }

        return ValueTask.FromResult(failures.Count == 0 ? StartupCheckResult.Ok() : StartupCheckResult.Failed(string.Join(" ", failures)));
    }
}
