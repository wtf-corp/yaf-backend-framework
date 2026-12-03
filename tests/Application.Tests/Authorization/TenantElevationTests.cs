using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Pipeline;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Authorization;

public sealed class TenantElevationTests : IDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("9f5b4e7c-6a8d-4c0e-9f2a-3b4c5d6e7f08"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("a06c5f8d-7b9e-4d1f-8a3b-4c5d6e7f8019"));
    private static readonly FakeExecutionContext s_userContext = FakeExecutionContext.ForUser(s_user, s_tenant);

    private readonly HashSet<PermissionGrant> _grants = [];
    private readonly List<SecurityEvent> _events = [];
    private ServiceProvider? _provider;
    private IServiceScope? _scope;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CrossTenant_WithThePermission_WidensUntilDisposed()
    {
        _grants.Add(new PermissionGrant("yaf", "cross-tenant"));
        var tenantScope = Resolve<ITenantScope>(s_userContext);

        var elevation = await Resolve<ITenantElevation>(s_userContext).CrossTenantAsync("count sessions of every tenant", Ct);
        tenantScope.IsCrossTenant.Should().BeTrue();
        await elevation.DisposeAsync();

        tenantScope.IsCrossTenant.Should().BeFalse();
    }

    [Fact]
    public async Task CrossTenant_SystemActor_NeedsNoPermission()
    {
        var context = FakeExecutionContext.ForSystem("job:count-sessions", s_tenant);

        await using (await Resolve<ITenantElevation>(context).CrossTenantAsync("count sessions of every tenant", Ct))
        {
            Resolve<ITenantScope>(context).IsCrossTenant.Should().BeTrue();
        }
    }

    [Fact]
    public async Task CrossTenant_WithoutThePermission_Throws()
    {
        var elevation = Resolve<ITenantElevation>(s_userContext);

        var act = async () => await elevation.CrossTenantAsync("count sessions of every tenant", Ct).ConfigureAwait(false);

        await act.Should().ThrowAsync<ElevationDeniedException>();
        Resolve<ITenantScope>(s_userContext).IsCrossTenant.Should().BeFalse();
        _events.Should().ContainSingle().Which.Should().Match<SecurityEvent>(securityEvent =>
            securityEvent.Type == SecurityEventTypes.AuthzDenied
            && securityEvent.Outcome == SecurityEventOutcome.Denied
            && securityEvent.Reason == "count sessions of every tenant");
    }

    [Fact]
    public async Task CrossTenant_AnonymousActor_Throws()
    {
        _grants.Add(new PermissionGrant("yaf", "cross-tenant"));
        var context = s_userContext.WithActor(Principal.Anonymous);

        var act = async () => await Resolve<ITenantElevation>(context).CrossTenantAsync("count sessions of every tenant", Ct).ConfigureAwait(false);

        await act.Should().ThrowAsync<ElevationDeniedException>();
    }

    [Fact]
    public async Task Denied_BecomesForbiddenAtTheBoundary()
    {
        var elevation = Resolve<ITenantElevation>(s_userContext);
        var boundary = new ExceptionBoundaryMiddleware<CountCommand, Result>();

        var result = await boundary.InvokeAsync(new CountCommand(), async ct =>
        {
            var opened = await elevation.CrossTenantAsync("count sessions of every tenant", ct).ConfigureAwait(false);
            await opened.DisposeAsync().ConfigureAwait(false);
            return Result.Success();
        }, Ct);

        result.ShouldFailWith(AuthorizationErrors.Forbidden);
    }

    [Fact]
    public async Task StartAndEnd_AreRecordedWithTheReason()
    {
        _grants.Add(new PermissionGrant("yaf", "cross-tenant"));

        await using (await Resolve<ITenantElevation>(s_userContext).CrossTenantAsync("count sessions of every tenant", Ct))
        {
            _events.Select(securityEvent => securityEvent.Type).Should().Equal(SecurityEventTypes.ElevationStarted);
        }

        _events.Select(securityEvent => (securityEvent.Type, securityEvent.Outcome, securityEvent.Reason)).Should().Equal(
            (SecurityEventTypes.ElevationStarted, SecurityEventOutcome.Success, "count sessions of every tenant"),
            (SecurityEventTypes.ElevationEnded, SecurityEventOutcome.Success, "count sessions of every tenant"));
    }

    [Fact]
    public async Task Dispose_Twice_EndsOnce()
    {
        _grants.Add(new PermissionGrant("yaf", "cross-tenant"));
        var elevation = await Resolve<ITenantElevation>(s_userContext).CrossTenantAsync("count sessions of every tenant", Ct);

        await elevation.DisposeAsync();
        await elevation.DisposeAsync();

        _events.Count(securityEvent => securityEvent.Type == SecurityEventTypes.ElevationEnded).Should().Be(1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task EmptyReason_Throws(string reason)
    {
        _grants.Add(new PermissionGrant("yaf", "cross-tenant"));
        var elevation = Resolve<ITenantElevation>(s_userContext);

        var act = async () => await elevation.CrossTenantAsync(reason, Ct).ConfigureAwait(false);

        await act.Should().ThrowAsync<ArgumentException>();
        _events.Should().BeEmpty();
        Resolve<ITenantScope>(s_userContext).IsCrossTenant.Should().BeFalse();
    }

    [Fact]
    public async Task Nested_Throws()
    {
        _grants.Add(new PermissionGrant("yaf", "cross-tenant"));
        var elevation = Resolve<ITenantElevation>(s_userContext);

        await using (await elevation.CrossTenantAsync("count sessions of every tenant", Ct))
        {
            var act = async () => await elevation.CrossTenantAsync("again", Ct).ConfigureAwait(false);

            await act.Should().ThrowAsync<InvalidOperationException>();
            Resolve<ITenantScope>(s_userContext).IsCrossTenant.Should().BeTrue();
        }

        Resolve<ITenantScope>(s_userContext).IsCrossTenant.Should().BeFalse();
    }

    public void Dispose()
    {
        _scope?.Dispose();
        _provider?.Dispose();
    }

    private T Resolve<T>(FakeExecutionContext context)
        where T : notnull
    {
        _provider ??= Build(context);
        _scope ??= _provider.CreateScope();
        return _scope.ServiceProvider.GetRequiredService<T>();
    }

    private ServiceProvider Build(FakeExecutionContext context)
    {
        var services = new ServiceCollection().AddLogging().AddMetrics()
            .AddScoped<IExecutionContextAccessor>(_ => context)
            .AddSingleton<IPrivilegeSource>(new GrantSource(_grants))
            .AddSingleton<ISecurityEventRecorder>(new CapturingRecorder(_events));
        services.AddYafApplication(_ => { });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private sealed class GrantSource(HashSet<PermissionGrant> grants) : IPrivilegeSource
    {
        public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(grants.ToHashSet());
    }

    private sealed class CapturingRecorder(List<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Add(securityEvent);
    }

    [UserScoped]
    private sealed record CountCommand : ICommand<Result>;
}
