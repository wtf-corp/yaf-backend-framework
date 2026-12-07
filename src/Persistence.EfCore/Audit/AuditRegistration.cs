using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Registers the services of the audit trail for a context (<c>05</c> §7). <c>AddYafDbContext</c> calls it once per context, so that the
/// audit trail's registrations stay in this file. A context that does not implement <see cref="IAuditDbContext"/> gets nothing (Q9).
/// </summary>
internal static class AuditRegistration
{
    private const string AuditSection = "Audit";

    public static IServiceCollection Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
    {
        if (typeof(IAuditDbContext).IsAssignableFrom(typeof(TContext)))
        {
            services.AddYafOptions<AuditOptions>(AuditSection);
        }

        return services;
    }
}
