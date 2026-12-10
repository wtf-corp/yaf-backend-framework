using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Security;

// The input guard suite on the Registrations pipeline (09 §12 item 1; 15 §5; 09 §7): RegisterAttendeeCommand with the text as its dietary
// note, sent through the service's dispatcher, and GetAttendeeQuery to read the note back. The suite acts as a new user of its own, whom no
// test can grant a permission, and the pipeline checks the permission before the input; so each test starts a Registrations API of its own
// whose privilege source grants every user attendees.manage and attendees.view, as CatalogInputGuard does.
[Trait("Category", "Docker")]
public sealed class RegistrationsInputGuard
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

    private sealed class Factory() : YafWebApplicationFactory<Program, RegistrationsDbContext>("registrations")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.RemoveAll<IPrivilegeSource>().AddSingleton<IPrivilegeSource>(new Organisers()));
        }
    }

    // Every user may register and read attendees in every tenant; nothing else.
    private sealed class Organisers : IPrivilegeSource
    {
        public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(new HashSet<PermissionGrant> { new("attendees", "manage"), new("attendees", "view") });
    }

    private sealed class Suite(Factory factory) : InputGuard<Program, RegistrationsDbContext>(factory)
    {
        protected override async ValueTask<IResult> CommandWith(IDispatcher dispatcher, string text, CancellationToken ct) =>
            await dispatcher.SendAsync(new RegisterAttendeeCommand(SyntheticData.Email(1), "Ada", "Lovelace", text), ct).ConfigureAwait(false);

        protected override async ValueTask<Result<string>> ReadBack(IDispatcher dispatcher, IResult stored, CancellationToken ct)
        {
            var id = ((Result<RegisterAttendeeResponse>)stored).Value.Id;
            return (await dispatcher.SendAsync(new GetAttendeeQuery(id), ct).ConfigureAwait(false)).Map(attendee => attendee.DietaryNote ?? string.Empty);
        }
    }
}
