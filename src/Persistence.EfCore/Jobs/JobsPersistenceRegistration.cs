using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;
using YAF.Application.Jobs;
using YAF.Application.UnitOfWork;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Persistence.EfCore.UnitOfWork;

namespace YAF.Persistence.EfCore.Jobs;

// What UseJobs registers for the unit-of-work context (plan 0032, T40, T47, T48): the job store and the cron occurrence store on the scope's
// context over the provider's statements, the job admin on the scope's context, and the start check that a provider registered the
// statements. It refuses a context without IJobsDbContext and one that is not the unit-of-work context, since a job's row is written in that
// unit of work's transaction.
internal static class JobsPersistenceRegistration
{
    internal static void Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
    {
        var method = $"{nameof(YafJobsPersistenceExtensions.UseJobs)}<{typeof(TContext).Name}>";
        if (!typeof(IJobsDbContext).IsAssignableFrom(typeof(TContext)))
        {
            throw new InvalidOperationException(
                $"{method}: {typeof(TContext).FullName} does not implement {nameof(IJobsDbContext)}, so its model has no table for jobs. "
                + $"Implement {nameof(IJobsDbContext)} on the context and add a migration.");
        }

        var unitOfWork = services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(IUnitOfWork) && !descriptor.IsKeyedService)
            ?.ImplementationType;
        var unitOfWorkContext = unitOfWork is { IsGenericType: true } && unitOfWork.GetGenericTypeDefinition() == typeof(EfUnitOfWork<>)
            ? unitOfWork.GetGenericArguments()[0]
            : null;
        if (unitOfWorkContext != typeof(TContext))
        {
            throw new InvalidOperationException(unitOfWorkContext is null
                ? $"{method}: no unit-of-work context is registered. Register {typeof(TContext).FullName} with AddYafDbContext or "
                    + "AddYafPostgres first, before AddYafJobs."
                : $"{method}: {typeof(TContext).FullName} is not the unit-of-work context; {unitOfWorkContext.FullName} is, and a job's row "
                    + $"is written in its transaction. Use {unitOfWorkContext.Name}.");
        }

        if (services.Any(descriptor => descriptor.ServiceType == typeof(IJobStore)))
        {
            return;
        }

        services.AddScoped<IJobStore>(provider => new EfJobStore(
            provider.GetRequiredService<TContext>(), provider.GetRequiredService<IJobStatements>(), provider.GetRequiredService<TimeProvider>()));
        services.AddScoped<ICronOccurrenceStore>(provider => new EfCronOccurrenceStore(
            provider.GetRequiredService<TContext>(), provider.GetRequiredService<IJobStatements>(), provider.GetRequiredService<TimeProvider>()));
        services.AddScoped<IJobAdmin>(provider => new EfJobAdmin(provider.GetRequiredService<TContext>(), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IStartupCheck>(provider => new JobStatementsStartupCheck(
            provider.GetRequiredService<IServiceProviderIsService>(), typeof(TContext)));
    }
}

// Fails the start when no provider registered the statements the store writes with (10 §1, fail at startup), instead of at the first schedule.
file sealed class JobStatementsStartupCheck(IServiceProviderIsService services, Type context) : IStartupCheck
{
    public string Name => "jobs-statements";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(services.IsService(typeof(IJobStatements))
        ? StartupCheckResult.Ok()
        : StartupCheckResult.Failed($"UseJobs<{context.Name}> writes job rows with the provider's {nameof(IJobStatements)}, and none is "
            + $"registered: register {context.FullName} with its provider's method, such as AddYafPostgres."));
}
