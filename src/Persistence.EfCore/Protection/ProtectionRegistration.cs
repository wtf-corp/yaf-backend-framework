using Microsoft.Extensions.DependencyInjection;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Registers the services of field protection for a context (<c>05</c> §6). <c>AddYafDbContext</c> calls it once per context, so that
/// protection's registrations stay in this file. Nothing is registered yet: the subject key store, the field protector and re-encryption are
/// added here.
/// </summary>
internal static class ProtectionRegistration
{
    public static IServiceCollection Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
        => services;
}
