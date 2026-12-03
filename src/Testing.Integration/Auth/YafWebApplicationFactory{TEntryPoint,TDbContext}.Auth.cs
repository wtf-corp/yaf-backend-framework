using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Authorization;
using YAF.Http.Authentication;
using YAF.Testing.Integration.Auth;

namespace YAF.Testing.Integration;

// TestAuth in the host (plan 0018, T90): Auth:Jwt names the test issuer, whose metadata the bearer handler reads in process, the grants of
// Auth.Privileges are the app's, and the subject of a test token is the user id it was made for.
public partial class YafWebApplicationFactory<TEntryPoint, TDbContext>
{
    /// <summary>Gets the test issuer and the grants of the host's users; <c>client.As(user, tenant)</c> attaches a token of this issuer.</summary>
    public TestAuth Auth { get; } = new();

    private IEnumerable<KeyValuePair<string, string?>> AuthConfiguration() =>
    [
        KeyValuePair.Create<string, string?>("Auth:Jwt:Authority", Auth.Issuer),
        KeyValuePair.Create<string, string?>("Auth:Jwt:Audiences:0", Auth.Audience),
    ];

    private void AddTestAuth(IServiceCollection services)
    {
        services.ConfigureAll<JwtBearerOptions>(options =>
        {
            if (options.Authority == Auth.Issuer)
            {
                options.BackchannelHttpHandler = Auth.MetadataHandler;
            }
        });
        services.RemoveAll<IPrivilegeSource>();
        services.AddSingleton<IPrivilegeSource>(Auth.Privileges);

        var appResolver = services.LastOrDefault(service => service.ServiceType == typeof(IUserIdResolver) && !service.IsKeyedService);
        services.RemoveAll<IUserIdResolver>();
        services.AddSingleton<IUserIdResolver>(provider => Auth.UserIdResolver(appResolver switch
        {
            null => null,
            { ImplementationInstance: IUserIdResolver instance } => instance,
            { ImplementationFactory: { } factory } => (IUserIdResolver)factory(provider),
            _ => (IUserIdResolver)ActivatorUtilities.CreateInstance(provider, appResolver.ImplementationType!),
        }));
    }
}
