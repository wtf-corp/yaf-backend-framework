using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Audit;

namespace YAF.Testing.Integration;

/// <summary>
/// Runs the app's audit sealer and chain verifier once, from a test, so that it need not wait for the sealer's interval (15 §3.2):
/// <c>await factory.Audit.SealAsync()</c>, then <c>await factory.Audit.VerifyAsync()</c>.
/// </summary>
/// <remarks>
/// Each call resolves <see cref="IAuditSealer"/> or <see cref="IAuditChainVerifier"/> from a new scope of the app, as the system principal
/// with origin <c>test</c>, inside a cross-tenant elevation (reason <c>test</c>), since both read the rows of every tenant: the app records
/// <c>elevation.started</c> and <c>elevation.ended</c>. The app registers both when its context implements <see cref="IAuditDbContext"/>.
/// Calling either starts the app.
/// </remarks>
/// <example>
/// <code>
/// await app.SeedAsync(tenant, actor, async services => { /* change an audited entity and save */ });
///
/// await app.Audit.SealAsync();
///
/// (await app.Audit.VerifyAsync()).Should().BeTrue();
/// </code>
/// </example>
public sealed class AuditOperations
{
    private const string Origin = "test";

    private readonly Func<IServiceProvider> _services;

    internal AuditOperations(Func<IServiceProvider> services) => _services = services;

    /// <summary>Seals the audit rows committed so far into their tenants' hash chains, once.</summary>
    /// <param name="ct">Cancels the run between batches; the batches already sealed stay sealed.</param>
    /// <returns>The number of rows sealed; zero when none was sealable or the app's own sealer was sealing at that moment.</returns>
    /// <exception cref="InvalidOperationException">The app registers no <see cref="IAuditSealer"/>: its context does not implement
    /// <see cref="IAuditDbContext"/>.</exception>
    public Task<int> SealAsync(CancellationToken ct = default) =>
        RunAsync<IAuditSealer, int>((sealer, token) => sealer.SealAsync(token), ct);

    /// <summary>Verifies the hash chain of every tenant once.</summary>
    /// <param name="ct">Cancels the verification between tenants.</param>
    /// <returns><see langword="true"/> when every chain verified; <see langword="false"/> when at least one is broken, for which the app
    /// records <c>audit.chain_broken</c>.</returns>
    /// <exception cref="InvalidOperationException">The app registers no <see cref="IAuditChainVerifier"/>: its context does not implement
    /// <see cref="IAuditDbContext"/>.</exception>
    public Task<bool> VerifyAsync(CancellationToken ct = default) =>
        RunAsync<IAuditChainVerifier, bool>((verifier, token) => verifier.VerifyAsync(token), ct);

    private async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> run, CancellationToken ct)
        where TService : class
    {
        var scope = _services().CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var service = scope.ServiceProvider.GetService<TService>() ?? throw new InvalidOperationException(
                $"The app registers no {typeof(TService).FullName}: its context must implement {typeof(IAuditDbContext).FullName}.");
            var context = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
            using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(context))
            {
                var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync(Origin, ct)
                    .ConfigureAwait(false);
                await using (elevation.ConfigureAwait(false))
                {
                    return await run(service, ct).ConfigureAwait(false);
                }
            }
        }
    }
}
