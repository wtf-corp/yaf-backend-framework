using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;
using YAF.Application.UnitOfWork;
using YAF.Infrastructure.Processes;
using YAF.Persistence.EfCore.UnitOfWork;

namespace YAF.Persistence.EfCore.Processes;

// What UseProcessState registers for the unit-of-work context (plan 0032, T50): the process state store on the scope's context over the
// provider's locks, and the start check that a provider registered them. It refuses a context without IProcessDbContext and one that is not
// the unit-of-work context, since the state is written in that unit of work's transaction.
internal static class ProcessPersistenceRegistration
{
    internal static void Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
    {
        var method = $"{nameof(YafProcessPersistenceExtensions.UseProcessState)}<{typeof(TContext).Name}>";
        if (!typeof(IProcessDbContext).IsAssignableFrom(typeof(TContext)))
        {
            throw new InvalidOperationException(
                $"{method}: {typeof(TContext).FullName} does not implement {nameof(IProcessDbContext)}, so its model has no table for process "
                + $"state. Implement {nameof(IProcessDbContext)} on the context and add a migration.");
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
                : $"{method}: {typeof(TContext).FullName} is not the unit-of-work context; {unitOfWorkContext.FullName} is, and process state "
                    + $"is written in its transaction. Use {unitOfWorkContext.Name}.");
        }

        if (services.Any(descriptor => descriptor.ServiceType == typeof(IProcessStateStore)))
        {
            return;
        }

        services.AddScoped<IProcessStateStore>(provider => new EfProcessStateStore(
            provider.GetRequiredService<TContext>(), provider.GetRequiredService<IProcessStateLocks>(), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IStartupCheck>(provider => new ProcessStateLocksStartupCheck(
            provider.GetRequiredService<IServiceProviderIsService>(), typeof(TContext)));
    }
}

// Fails the start when no provider registered the locks the store works with (10 §1, fail at startup), instead of at the first message.
file sealed class ProcessStateLocksStartupCheck(IServiceProviderIsService services, Type context) : IStartupCheck
{
    public string Name => "process-state-locks";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(services.IsService(typeof(IProcessStateLocks))
        ? StartupCheckResult.Ok()
        : StartupCheckResult.Failed($"UseProcessState<{context.Name}> locks process rows with the provider's {nameof(IProcessStateLocks)}, and "
            + $"none is registered: register {context.FullName} with the method of a provider that has them."));
}
