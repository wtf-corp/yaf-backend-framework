using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Authorization;

public sealed class StepUpTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("7d3f2c5a-4e6b-4a8c-9d0e-1f2a3b4c5d06"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("8e4a3d6b-5f7c-4b9d-8e1f-2a3b4c5d6e07"));
    private static readonly Dictionary<string, string?> s_requireMfa = new() { ["Auth:StepUp:RequiredAmr:0"] = "mfa" };

    [Fact]
    public async Task Privileged_WithoutARequiredMethod_NeedsStepUp()
    {
        var result = await SendAsync(new CloseRoomCommand(), s_requireMfa, ["pwd"], acr: null);

        result.ShouldFailWith(AuthorizationErrors.StepUpRequired);
    }

    [Fact]
    public async Task Privileged_WithTheMethod_Passes()
    {
        var result = await SendAsync(new CloseRoomCommand(), s_requireMfa, ["pwd", "mfa"], acr: null);

        result.ShouldSucceed();
    }

    [Fact]
    public async Task Ordinary_IsNotAffected()
    {
        var result = await SendAsync(new BookRoomCommand(), s_requireMfa, ["pwd"], acr: null);

        result.ShouldSucceed();
    }

    [Fact]
    public async Task RequiredAcr_IsChecked()
    {
        var requireHigh = new Dictionary<string, string?> { ["Auth:StepUp:RequiredAcr:0"] = "urn:loa:high" };

        (await SendAsync(new CloseRoomCommand(), requireHigh, ["mfa"], acr: "urn:loa:low")).ShouldFailWith(AuthorizationErrors.StepUpRequired);
        (await SendAsync(new CloseRoomCommand(), requireHigh, ["mfa"], acr: null)).ShouldFailWith(AuthorizationErrors.StepUpRequired);
        (await SendAsync(new CloseRoomCommand(), requireHigh, [], acr: "urn:loa:high")).ShouldSucceed();
    }

    [Fact]
    public async Task NothingConfigured_Passes()
    {
        var result = await SendAsync(new CloseRoomCommand(), [], [], acr: null);

        result.ShouldSucceed();
    }

    [Fact]
    public void RequiredAmr_IsReadFromTheSectionsChildren()
    {
        using var provider = Build(new()
        {
            ["Auth:StepUp:RequiredAmr:0"] = "mfa",
            ["Auth:StepUp:RequiredAmr:1"] = "hwk",
            ["Auth:StepUp:RequiredAcr:0"] = "urn:loa:high",
        });

        var options = provider.GetRequiredService<IOptions<StepUpOptions>>().Value;

        options.RequiredAmr.Should().BeEquivalentTo("mfa", "hwk");
        options.RequiredAcr.Should().Equal("urn:loa:high");
    }

    private static async Task<Result> SendAsync<TRequest>(TRequest request, Dictionary<string, string?> configuration, string[] amr, string? acr)
        where TRequest : IRequest<Result>
    {
        using var provider = Build(configuration);
        using var scope = provider.CreateScope();
        var context = FakeExecutionContext.ForUser(s_user, s_tenant).WithActor(Principal.User(s_user, amr, acr));
        var middleware = ActivatorUtilities.CreateInstance<AuthorizationMiddleware<TRequest, Result>>(scope.ServiceProvider, context);
        return await middleware.InvokeAsync(request, _ => ValueTask.FromResult(Result.Success()), TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static ServiceProvider Build(Dictionary<string, string?> configuration)
    {
        var services = new ServiceCollection().AddLogging().AddMetrics()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build())
            .AddSingleton<IPrivilegeSource>(new AllGrants());
        services.AddYafApplication(app => app.AddCapabilities<RoomCapabilities>());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private abstract class RoomCapabilities : ICapabilityCatalog
    {
        public static readonly Feature Rooms = Feature.Define("rooms", Permission.Define("book"), Permission.Define("close", privileged: true));
    }

    private sealed class AllGrants : IPrivilegeSource
    {
        public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(new HashSet<PermissionGrant> { new("rooms", "book"), new("rooms", "close") });
    }

    [RequiresPermission("rooms", "book")]
    private sealed record BookRoomCommand : ICommand<Result>;

    [RequiresPermission("rooms", "close")]
    private sealed record CloseRoomCommand : ICommand<Result>;
}
