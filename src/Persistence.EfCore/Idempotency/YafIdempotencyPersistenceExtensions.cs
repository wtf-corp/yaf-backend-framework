using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Configuration;
using YAF.Application.Idempotency;
using YAF.Application.Registration;
using YAF.Application.UnitOfWork;
using YAF.Infrastructure.Idempotency;
using YAF.Persistence.EfCore.UnitOfWork;

namespace YAF.Persistence.EfCore.Idempotency;

/// <summary>Names the context that holds the keys of a host's idempotent commands (<c>04</c> §6).</summary>
public static class YafIdempotencyPersistenceExtensions
{
    private const string Section = "Idempotency";

    /// <summary>
    /// Keeps the keys of the host's idempotent commands in <typeparamref name="TContext"/>, the table <c>yaf_idempotency</c>, by registering its
    /// <see cref="IIdempotencyStore"/>, and binds <see cref="IdempotencyOptions"/> from the section <c>Idempotency</c>. A key is claimed under
    /// the provider's lock and its result stored in the command's transaction, so it commits with the change or not at all; a stored result is
    /// kept for <see cref="IdempotencyOptions.Retention"/>, then deleted by the cron job <c>yaf.idempotency.purge</c> (default
    /// <c>0 45 3 * * *</c>, rescheduled or turned off under <c>Cron:Jobs:yaf.idempotency.purge</c>), which a host without <c>AddYafJobs</c>
    /// does not run. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// A host keeps the keys in the context its unit of work runs on: the first context registered with
    /// <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/> or <c>AddYafPostgres</c>; register it first. The host
    /// fails at start, naming <see cref="IIdempotencyStatements"/>, when no provider registered them, as when the context is registered with
    /// <c>AddYafDbContext</c> alone.
    /// </remarks>
    /// <typeparam name="TContext">The unit-of-work context; it implements <see cref="IIdempotencyDbContext"/>.</typeparam>
    /// <param name="services">The application's services.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TContext"/> does not implement <see cref="IIdempotencyDbContext"/>, or it is not the unit-of-work context, also when
    /// no context is registered yet. The message names the context and, when there is one, the unit-of-work context.
    /// </exception>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafPostgres&lt;RegistrationsDbContext&gt;("registrations");
    /// builder.Services.AddYafIdempotency&lt;RegistrationsDbContext&gt;();
    /// </code>
    /// </example>
    public static IServiceCollection AddYafIdempotency<TContext>(this IServiceCollection services)
        where TContext : YafDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        var method = $"{nameof(AddYafIdempotency)}<{typeof(TContext).Name}>";
        if (!typeof(IIdempotencyDbContext).IsAssignableFrom(typeof(TContext)))
        {
            throw new InvalidOperationException(
                $"{method}: {typeof(TContext).FullName} does not implement {nameof(IIdempotencyDbContext)}, so its model has no table for "
                + $"idempotency keys. Implement {nameof(IIdempotencyDbContext)} on the context and add a migration.");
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
                    + "AddYafPostgres first."
                : $"{method}: {typeof(TContext).FullName} is not the unit-of-work context; {unitOfWorkContext.FullName} is, and a key's row "
                    + $"is written in its transaction. Use {unitOfWorkContext.Name}.");
        }

        if (services.Any(descriptor => descriptor.ServiceType == typeof(IIdempotencyStore)))
        {
            return services;
        }

        services.AddYafOptions<IdempotencyOptions>(Section);
        services.AddScoped<IIdempotencyStore>(provider => new EfIdempotencyStore(
            provider.GetRequiredService<TContext>(), provider.GetRequiredService<IIdempotencyStatements>(),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<IOptions<IdempotencyOptions>>()));
        services.AddSingleton<IStartupCheck>(provider => new IdempotencyStatementsStartupCheck(
            provider.GetRequiredService<IServiceProviderIsService>(), typeof(TContext)));

        // From a factory, so that a host without the elevation service of AddYafApplication still passes validation on build.
        services.AddScoped(provider => new IdempotencyPurgeJob(
            provider.GetRequiredService<TContext>(), provider.GetRequiredService<ITenantElevation>(), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(CronJobRegistration.Create<IdempotencyPurgeJob>(IdempotencyPurgeJob.Name, IdempotencyPurgeJob.DefaultSchedule));
        return services;
    }
}

// Fails the start when no provider registered the statement the store claims with (10 §1, fail at startup), instead of at the first command.
file sealed class IdempotencyStatementsStartupCheck(IServiceProviderIsService services, Type context) : IStartupCheck
{
    public string Name => "idempotency-statements";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(services.IsService(typeof(IIdempotencyStatements))
        ? StartupCheckResult.Ok()
        : StartupCheckResult.Failed($"AddYafIdempotency<{context.Name}> claims keys with the provider's {nameof(IIdempotencyStatements)}, and "
            + $"none is registered: register {context.FullName} with its provider's method, such as AddYafPostgres."));
}
