using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Security;

// The input guard suite on the catalog's pipeline (18 §2 row M4; 15 §5; 09 §7): CreateSessionCommand with the text as its title, sent
// through the catalog's dispatcher, and GetSessionQuery to read the title back. The suite acts as a new user of its own, whom no test can
// grant a permission, and the pipeline checks the permission before the input; so each test starts a catalog of its own whose privilege
// source grants every user sessions.manage and sessions.view, as TestAppInputGuard starts the test app with requests of its own.
[Trait("Category", "Docker")]
public sealed class CatalogInputGuard
{
    [Fact]
    public Task ControlCharacter_IsRefusedAsync() => RunAsync(suite => suite.ControlCharacterIsRefused());

    [Fact]
    public Task UnpairedSurrogate_IsRefusedAsync() => RunAsync(suite => suite.UnpairedSurrogateIsRefused());

    [Fact]
    public Task AngleBracketsAndAmpersand_ComeBackUnchangedAsync() => RunAsync(suite => suite.AngleBracketsAndAmpersandComeBackUnchanged());

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var factory = new Factory();
        await factory.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(factory)).ConfigureAwait(true);
    }

    private sealed class Factory() : YafWebApplicationFactory<Program, CatalogDbContext>("catalog")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.RemoveAll<IPrivilegeSource>().AddSingleton<IPrivilegeSource>(new Organisers()));
        }
    }

    // Every user may create and read sessions in every tenant; nothing else.
    private sealed class Organisers : IPrivilegeSource
    {
        public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(new HashSet<PermissionGrant> { new("sessions", "manage"), new("sessions", "view") });
    }

    private sealed class Suite(Factory factory) : InputGuard<Program, CatalogDbContext>(factory)
    {
        protected override async ValueTask<IResult> CommandWith(IDispatcher dispatcher, string text, CancellationToken ct) =>
            await dispatcher.SendAsync(new CreateSessionCommand(text, 12, "talk", 0m, "EUR"), ct).ConfigureAwait(false);

        protected override async ValueTask<Result<string>> ReadBack(IDispatcher dispatcher, IResult stored, CancellationToken ct)
        {
            var id = ((Result<CreateSessionResponse>)stored).Value.Id;
            return (await dispatcher.SendAsync(new GetSessionQuery(id), ct).ConfigureAwait(false)).Map(session => session.Title);
        }
    }
}
