using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using YAF.Application.Authorization;
using YAF.Application.Configuration;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Security.Protection;
using YAF.Core.Classification;
using YAF.Domain.Mementos;
using YAF.Infrastructure.Health;
using YAF.Persistence.EfCore.Audit;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Registers the services of field protection for a context (<c>05</c> §6). <c>AddYafDbContext</c> calls it once per context, so that
/// protection's registrations stay in this file: the subject key store of a context that implements <see cref="ISubjectKeysDbContext"/>,
/// scoped as the key ring it wraps keys with, which is also its <see cref="ISubjectKeys"/>, and the instance's cache of unwrapped keys, a
/// singleton that takes no scoped service; the field protector, scoped as the key ring, for a context whose model has a protected field or
/// that implements <see cref="ISubjectKeysDbContext"/>, which then requires the <c>encryption</c> and <c>lookup</c> rings; and for such a
/// context its <see cref="IReEncryption"/>, a singleton that takes no scoped service, and the readiness check of its re-encryption, degraded
/// while values are left (<c>12</c> §6), and the cron job <c>yaf.reencrypt</c> with the job it schedules, which a host with
/// <c>AddYafJobs</c> runs (<c>07</c> §3; plan 0032, T56). A context that implements <see cref="IAuditDbContext"/> and reaches an audited class, as the audit
/// interceptor decides it (a class marked <see cref="AuditedAttribute"/>, or an aggregate or child data class not marked
/// <see cref="NotAuditedAttribute"/>), whose memento has a <see cref="StoredInClearAttribute"/> member also gets the field protector
/// and the two rings, which the audit trail seals that member with (<c>05</c> §7), but no re-encryption: the audit's values are never
/// rewritten (plan 0025, T5). A context that reaches a protected data class marked <see cref="SharedAcrossTenantsAttribute"/>, or an
/// aggregate data class whose graph has a class with protected fields that declares
/// <see cref="SharedAcrossTenantsAttribute.ProtectedData"/> differently from it, gets the startup check
/// <see cref="ProtectedDataStartupCheck"/>, which refuses a marked class that does not declare it, one with a field protected with a data
/// subject's key, and the disagreeing graph (plan 0025, deviation 1). The protector and the subject keys are the host's, not bound
/// per context, so a context with protected data or subject keys registered after another context is refused with an
/// <see cref="InvalidOperationException"/> naming both: the first context registered, the unit-of-work context, holds them (<c>05</c> §5).
/// </summary>
internal static class ProtectionRegistration
{
    private const BindingFlags AllInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static IServiceCollection Add<TContext>(IServiceCollection services, Type? unitOfWorkContext)
        where TContext : YafDbContext
    {
        var keepsSubjectKeys = typeof(ISubjectKeysDbContext).IsAssignableFrom(typeof(TContext));
        var reached = Reached(SetTypes(typeof(TContext)));
        var protectedClasses = reached.Where(type => typeof(IProtectedData).IsAssignableFrom(type)).ToList();
        if ((keepsSubjectKeys || protectedClasses.Count > 0) && unitOfWorkContext is not null)
        {
            throw YafDbContextServiceCollectionExtensions.NotTheUnitOfWorkContext(
                typeof(TContext), keepsSubjectKeys ? $"implements {nameof(ISubjectKeysDbContext)}" : "holds protected data", unitOfWorkContext);
        }

        if (keepsSubjectKeys)
        {
            services.TryAddScoped<SubjectKeyStore<TContext>>();
            services.TryAddSingleton<SubjectKeyCache<TContext>>();
            services.TryAddScoped<ISubjectKeys>(provider => provider.GetRequiredService<SubjectKeyStore<TContext>>());
        }

        var shared = protectedClasses.Where(type => type.IsDefined(typeof(SharedAcrossTenantsAttribute), inherit: false)).ToList();
        var disagreeing = DisagreeingGraphs(reached);
        if (shared.Count > 0 || disagreeing.Count > 0)
        {
            services.AddSingleton<IStartupCheck>(new ProtectedDataStartupCheck(shared, disagreeing));
        }

        if (keepsSubjectKeys || protectedClasses.Count > 0 || AuditsClearMembers(typeof(TContext), reached))
        {
            services.AddYafKeyPurpose(KeyPurposes.Encryption);
            services.AddYafKeyPurpose(KeyPurposes.Lookup);
            services.TryAddScoped<IFieldProtector, FieldProtector<TContext>>();
        }

        if (keepsSubjectKeys || protectedClasses.Count > 0)
        {
            services.TryAddSingleton<ReEncryption<TContext>>();
            services.TryAddSingleton<IReEncryption>(provider => provider.GetRequiredService<ReEncryption<TContext>>());
            services.AddHealthChecks().Add(new HealthCheckRegistration(
                $"yaf.reencryption.{typeof(TContext).Name}",
                provider => new ReEncryptionHealthCheck(provider.GetRequiredService<ReEncryption<TContext>>().LastRemaining),
                HealthStatus.Degraded,
                [YafHealthTags.Ready],
                TimeSpan.FromSeconds(2)));

            // A factory, so that a host without AddYafJobs, which has no scheduler and no trigger, still passes validation on build.
            services.TryAddScoped(provider => new ReEncryptionCron(
                provider.GetRequiredService<IJobScheduler>(), provider.GetRequiredService<ITenantElevation>()));
            services.TryAddScoped<ReEncryptionJobHandler>();
            services.AddSingleton(CronJobRegistration.Create<ReEncryptionCron>(ReEncryptionCron.Name, ReEncryptionCron.DefaultSchedule));
            services.AddSingleton(JobHandlerRegistration.Create<ReEncryptionJob, ReEncryptionJobHandler>());
        }

        return services;
    }

    // The aggregate data classes among the reached ones whose graph has classes with protected fields that declare
    // SharedAcrossTenants.ProtectedData differently from the aggregate's data class, each with those classes. The repository seals a whole graph
    // under its root's tenant, the read-model helpers and re-encryption each class under its own declaration, so they agree only when the graph
    // does (plan 0025, deviation 1).
    private static Dictionary<Type, IReadOnlyList<Type>> DisagreeingGraphs(List<Type> reached)
    {
        var graphs = new Dictionary<Type, IReadOnlyList<Type>>();
        foreach (var aggregate in reached.Where(type => typeof(AggregateData).IsAssignableFrom(type)))
        {
            var declares = DeclaresProtectedData(aggregate);
            var disagreeing = Reached([aggregate])
                .Where(type => type != aggregate && typeof(IProtectedData).IsAssignableFrom(type) && DeclaresProtectedData(type) != declares)
                .ToList();
            if (disagreeing.Count > 0)
            {
                graphs.Add(aggregate, disagreeing);
            }
        }

        return graphs;
    }

    // Whether the context is audited and reaches an audited class, as the audit interceptor decides it, whose memento has a member stored in
    // clear, which the audit trail seals with the field protector (05 §7). An audit context is always the unit-of-work context:
    // AuditRegistration refuses it otherwise.
    private static bool AuditsClearMembers(Type context, List<Type> reached) => typeof(IAuditDbContext).IsAssignableFrom(context)
        && reached.Any(type => AuditInterceptor.IsAudited(type)
            && type.GetInterfaces()
                .Where(memento => typeof(IEntityMemento).IsAssignableFrom(memento))
                .SelectMany(memento => memento.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                .Any(member => member.IsDefined(typeof(StoredInClearAttribute), inherit: false)));

    private static bool DeclaresProtectedData(Type type) => type.GetCustomAttribute<SharedAcrossTenantsAttribute>()?.ProtectedData == true;

    // The entity types of the context's DbSet properties, public or not. The model is not built when services are registered.
    private static IEnumerable<Type> SetTypes(Type context) => context.GetProperties(AllInstance)
        .Where(property => property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
        .Select(property => property.PropertyType.GetGenericArguments()[0]);

    // The given types and the data classes they reach, through their child collections and references. Applied to the context's sets it finds
    // the data classes with protected fields. A data class the context configures only in OnModelCreating, with no set that reaches it, is not
    // found: the context then has no IFieldProtector, and the repository base, which requires one for a protected data class, throws instead
    // of saving clear text.
    private static List<Type> Reached(IEnumerable<Type> types)
    {
        var pending = new Stack<Type>(types);
        var seen = new HashSet<Type>();
        var found = new List<Type>();
        while (pending.TryPop(out var type))
        {
            if (!seen.Add(type))
            {
                continue;
            }

            found.Add(type);
            foreach (var property in type.GetProperties(AllInstance))
            {
                var reached = property.PropertyType.IsGenericType ? property.PropertyType.GetGenericArguments()[0] : property.PropertyType;
                if (typeof(AggregateData).IsAssignableFrom(reached) || typeof(OwnedEntityData).IsAssignableFrom(reached))
                {
                    pending.Push(reached);
                }
            }
        }

        return found;
    }
}
