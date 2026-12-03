using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Registration;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Authorization;

public sealed class AuthorizationMiddlewareTests : IDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("5b1d0a3e-2c4f-4e6a-8b7c-9d0e1f2a3b04"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("6c2e1b4f-3d5a-4f7b-9c8d-0e1f2a3b4c05"));
    private static readonly FakeExecutionContext s_userContext = FakeExecutionContext.ForUser(s_user, s_tenant);
    private static readonly FakeExecutionContext s_systemContext = FakeExecutionContext.ForSystem("job:close-rooms", s_tenant);

    private readonly HashSet<PermissionGrant> _grants = [];
    private readonly List<SecurityEvent> _events = [];
    private readonly List<string?> _decisions = [];
    private readonly MeterListener _listener = new();
    private ServiceProvider? _provider;
    private IServiceScope? _scope;
    private int _handled;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NoMarker_IsRefusedAsUndeclared()
    {
        var result = await SendAsync(new UndeclaredQuery(), s_userContext);

        result.ShouldFailWith(AuthorizationErrors.Undeclared);
        _handled.Should().Be(0);
        _events.Select(securityEvent => securityEvent.Type).Should().Contain(SecurityEventTypes.AuthzUndeclaredRequest);
    }

    [Fact]
    public async Task TwoMarkers_AreRefused()
    {
        var result = await SendAsync(new TwoMarkersQuery(), s_userContext);

        result.ShouldFailWith(AuthorizationErrors.Undeclared);
        _handled.Should().Be(0);
    }

    [Fact]
    public async Task AllowAnonymous_Passes()
    {
        var result = await SendAsync(new PingQuery(), s_userContext.WithActor(Principal.Anonymous).WithoutTenant());

        result.ShouldSucceed();
        _handled.Should().Be(1);
    }

    [Fact]
    public async Task SystemOnly_UserActor_IsRefused()
    {
        (await SendAsync(new PurgeRoomsCommand(), s_userContext)).ShouldFailWith(AuthorizationErrors.SystemOnly);
        (await SendAsync(new PurgeRoomsCommand(), s_systemContext)).ShouldSucceed();
        _handled.Should().Be(1);
    }

    [Fact]
    public async Task SystemActor_OnAUserRequest_IsRefused()
    {
        (await SendAsync(new ProfileQuery(), s_systemContext)).ShouldFailWith(AuthorizationErrors.SystemActor);
        (await SendAsync(new BookRoomCommand(), s_systemContext)).ShouldFailWith(AuthorizationErrors.SystemActor);
        _handled.Should().Be(0);
    }

    [Fact]
    public async Task Anonymous_OnAProtectedRequest_IsUnauthenticated()
    {
        var anonymous = s_userContext.WithActor(Principal.Anonymous);

        (await SendAsync(new ProfileQuery(), anonymous)).ShouldFailWith(AuthorizationErrors.Unauthenticated);
        (await SendAsync(new BookRoomCommand(), anonymous)).ShouldFailWith(AuthorizationErrors.Unauthenticated);
        _handled.Should().Be(0);
    }

    [Fact]
    public async Task UserScoped_NeedsNoTenant()
    {
        var result = await SendAsync(new ProfileQuery(), s_userContext.WithoutTenant());

        result.ShouldSucceed();
        _handled.Should().Be(1);
    }

    [Fact]
    public async Task RequiresPermission_WithoutTenant_IsRefused()
    {
        _grants.Add(new PermissionGrant("rooms", "book"));

        var result = await SendAsync(new BookRoomCommand(), s_userContext.WithoutTenant());

        result.ShouldFailWith(AuthorizationErrors.TenantRequired);
        _handled.Should().Be(0);
    }

    [Fact]
    public async Task RequiresPermission_WithoutThePermission_IsForbidden()
    {
        _grants.Add(new PermissionGrant("rooms", "close"));

        (await SendAsync(new BookRoomCommand(), s_userContext)).ShouldFailWith(AuthorizationErrors.Forbidden);
        (await SendAsync(new CloseRoomCommand(), s_userContext)).ShouldSucceed();
        _handled.Should().Be(1);
    }

    [Fact]
    public async Task Refusal_RecordsAuthzDenied()
    {
        await SendAsync(new BookRoomCommand(), s_userContext);

        var denied = _events.Should().ContainSingle().Subject;
        denied.Type.Should().Be(SecurityEventTypes.AuthzDenied);
        denied.Outcome.Should().Be(SecurityEventOutcome.Denied);
        denied.Severity.Should().Be(SecurityEventSeverity.Warning);
        denied.Resource.Should().Be(nameof(BookRoomCommand));
        denied.Reason.Should().Be(AuthorizationErrors.Forbidden.Code);
    }

    [Fact]
    public async Task PrivilegedUse_IsRecorded()
    {
        _grants.UnionWith([new PermissionGrant("rooms", "book"), new PermissionGrant("rooms", "close")]);

        await SendAsync(new BookRoomCommand(), s_userContext);
        _events.Should().BeEmpty();
        (await SendAsync(new CloseRoomCommand(), s_userContext)).ShouldSucceed();

        var used = _events.Should().ContainSingle().Subject;
        used.Type.Should().Be(SecurityEventTypes.AuthzPrivilegedUsed);
        used.Outcome.Should().Be(SecurityEventOutcome.Success);
        used.Resource.Should().Be(nameof(CloseRoomCommand));
        used.Reason.Should().Be("rooms:close");
    }

    [Fact]
    public async Task Decisions_AreCounted()
    {
        await SendAsync(new PingQuery(), s_userContext);
        await SendAsync(new PurgeRoomsCommand(), s_userContext);
        await SendAsync(new UndeclaredQuery(), s_userContext);

        _decisions.Should().Equal("allowed", "system_only", "undeclared");
    }

    [Fact]
    public async Task StreamQuery_IsAuthorizedByItsOwnMarker()
    {
        var refused = await SendAsync(new StreamQueryRequest<RoomFeedQuery>(new RoomFeedQuery()), s_userContext);
        var passed = await SendAsync(new StreamQueryRequest<RoomFeedQuery>(new RoomFeedQuery()), s_systemContext);

        refused.ShouldFailWith(AuthorizationErrors.SystemOnly);
        passed.ShouldSucceed();
        var denied = _events.Should().ContainSingle().Subject;
        (denied.Type, denied.Resource).Should().Be((SecurityEventTypes.AuthzDenied, nameof(RoomFeedQuery)));
    }

    public void Dispose()
    {
        _listener.Dispose();
        _scope?.Dispose();
        _provider?.Dispose();
    }

    private async Task<Result> SendAsync<TRequest>(TRequest request, FakeExecutionContext context)
        where TRequest : IRequest<Result>
    {
        _provider ??= Build();
        _scope ??= _provider.CreateScope();
        var middleware = ActivatorUtilities.CreateInstance<AuthorizationMiddleware<TRequest, Result>>(_scope.ServiceProvider, context);
        return await middleware.InvokeAsync(request, _ =>
        {
            _handled++;
            return ValueTask.FromResult(Result.Success());
        }, Ct).ConfigureAwait(false);
    }

    private ServiceProvider Build()
    {
        var services = new ServiceCollection().AddLogging().AddMetrics()
            .AddSingleton<IPrivilegeSource>(new GrantSource(_grants))
            .AddSingleton<ISecurityEventRecorder>(new CapturingRecorder(_events));
        services.AddYafApplication(app => app.AddCapabilities<RoomCapabilities>());
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        var factory = provider.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Scope == factory && instrument.Meter.Name == "YAF.Application" && instrument.Name == "yaf.authz.decisions")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            _decisions.Add(tags.ToArray().Single(tag => tag.Key == "outcome").Value as string));
        _listener.Start();
        return provider;
    }

    private abstract class RoomCapabilities : ICapabilityCatalog
    {
        public static readonly Feature Rooms = Feature.Define("rooms", Permission.Define("book"), Permission.Define("close", privileged: true));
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

    private sealed record UndeclaredQuery : IQuery<Result>;

    [UserScoped]
    [AllowAnonymousRequest]
    private sealed record TwoMarkersQuery : IQuery<Result>;

    [AllowAnonymousRequest]
    private sealed record PingQuery : IQuery<Result>;

    [SystemOnly]
    private sealed record PurgeRoomsCommand : ICommand<Result>;

    [UserScoped]
    private sealed record ProfileQuery : IQuery<Result>;

    [RequiresPermission("rooms", "book")]
    private sealed record BookRoomCommand : ICommand<Result>;

    [RequiresPermission("rooms", "close")]
    private sealed record CloseRoomCommand : ICommand<Result>;

    [SystemOnly]
    private sealed record RoomFeedQuery : IStreamQuery<int>;
}
