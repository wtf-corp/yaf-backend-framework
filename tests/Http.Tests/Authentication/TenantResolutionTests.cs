using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http;
using YAF.Http.Authentication;
using YAF.Http.Authorization;
using YAF.Testing;

namespace Http.Tests.Authentication;

// 08 §3 (tenant) and 09 §4 item 2, §5: the tenant comes from the header, a route value or the claim; a route or query tenant must equal it
// unless the endpoint is [CrossTenant]; an authenticated caller needs a grant in it; an anonymous caller's tenant grants nothing.
public sealed class TenantResolutionTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a01"));
    private static readonly TenantId s_other = TenantId.From(Guid.Parse("0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a02"));
    private static readonly Principal s_user = Principal.User(UserId.From(Guid.Parse("0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5b01")));

    private readonly List<SecurityEvent> _events = [];
    private readonly HashSet<TenantId> _granted = [s_tenant];

    [Fact]
    public async Task Header_GivesTheTenant()
    {
        var context = Request();
        context.Request.Headers["X-Tenant-Id"] = s_tenant.ToString();

        var result = await ResolveAsync(context, s_user);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(s_tenant);
    }

    [Fact]
    [Control("S2")]
    public async Task MalformedHeader_IsRefused()
    {
        var context = Request();
        context.Request.Headers["X-Tenant-Id"] = "tenant-1";

        var result = await ResolveAsync(context, s_user);

        result.FirstError.Code.Should().Be(HttpErrors.MalformedTenant.Code);
    }

    [Theory]
    [Control("S2")]
    [InlineData("Header")]
    [InlineData("RouteSegment")]
    [InlineData("Claim")]
    public async Task EmptyTenantId_IsRefused(string source)
    {
        var empty = TenantId.From(Guid.Empty).ToString();
        var context = Request();
        var caller = Principal.Anonymous;
        switch (source)
        {
            case "Header":
                context.Request.Headers["X-Tenant-Id"] = empty;
                break;
            case "RouteSegment":
                context.Request.RouteValues["tenantId"] = empty;
                break;
            default:
                // The claim is read only from an authenticated user, so this caller is not anonymous.
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant", empty)], "Bearer"));
                caller = s_user;
                break;
        }

        var result = await ResolveAsync(context, caller, ("TenantResolution:Source", source));

        result.FirstError.Code.Should().Be(HttpErrors.MalformedTenant.Code);
        _events.Should().BeEmpty();
    }

    [Theory]
    [Control("S2")]
    [InlineData("route")]
    [InlineData("query")]
    public async Task EmptyTenantIdComparedWithTheTenant_IsMalformed(string place)
    {
        var empty = TenantId.From(Guid.Empty).ToString();
        var context = Request();
        context.Request.Headers["X-Tenant-Id"] = s_tenant.ToString();
        if (place == "route")
        {
            context.Request.RouteValues["tenantId"] = empty;
        }
        else
        {
            context.Request.QueryString = new QueryString($"?tenantId={empty}");
        }

        var result = await ResolveAsync(context, s_user);

        result.FirstError.Code.Should().Be(HttpErrors.MalformedTenant.Code);
        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task Claim_GivesTheTenant()
    {
        var context = Request();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant", s_tenant.ToString())], "Bearer"));
        context.Request.Headers["X-Tenant-Id"] = s_other.ToString();

        var result = await ResolveAsync(context, s_user, ("TenantResolution:Source", "Claim"));

        result.Value.Should().Be(s_tenant);
    }

    [Fact]
    public async Task RouteSegment_GivesTheTenant()
    {
        var context = Request();
        context.Request.RouteValues["org"] = s_tenant.ToString();
        context.Request.Headers["X-Tenant-Id"] = s_other.ToString();

        var result = await ResolveAsync(context, s_user, ("TenantResolution:Source", "RouteSegment"), ("TenantResolution:RouteParameter", "org"));

        result.Value.Should().Be(s_tenant);
    }

    [Theory]
    [Control("S2")]
    [InlineData("route")]
    [InlineData("query")]
    public async Task RouteTenant_DiffersFromHeader_IsRefusedAndRecorded(string place)
    {
        var context = Request();
        context.Request.Headers["X-Tenant-Id"] = s_tenant.ToString();
        if (place == "route")
        {
            context.Request.RouteValues["tenantId"] = s_other.ToString();
        }
        else
        {
            context.Request.QueryString = new QueryString($"?tenantId={s_other}");
        }

        var result = await ResolveAsync(context, s_user);

        result.FirstError.Code.Should().Be(HttpErrors.TenantMismatch.Code);
        var recorded = _events.Should().ContainSingle().Subject;
        (recorded.Type, recorded.Outcome, recorded.Reason).Should().Be((SecurityEventTypes.TenantViolation, SecurityEventOutcome.Denied, place));
        recorded.Tenant.Should().BeNull();
    }

    [Fact]
    public async Task CrossTenantEndpoint_SkipsTheEqualityCheck()
    {
        var context = Request(new CrossTenantAttribute());
        context.Request.Headers["X-Tenant-Id"] = s_tenant.ToString();
        context.Request.RouteValues["tenantId"] = s_other.ToString();

        var result = await ResolveAsync(context, s_user);

        result.Value.Should().Be(s_tenant);
        _events.Should().BeEmpty();
    }

    [Fact]
    [Control("S2")]
    public async Task TenantWithoutGrants_IsForbidden()
    {
        var context = Request();
        context.Request.Headers["X-Tenant-Id"] = s_other.ToString();

        var result = await ResolveAsync(context, s_user);

        result.FirstError.Code.Should().Be(AuthorizationErrors.Forbidden.Code);
        var recorded = _events.Should().ContainSingle().Subject;
        (recorded.Type, recorded.Outcome, recorded.Actor).Should().Be((SecurityEventTypes.AuthzDenied, SecurityEventOutcome.Denied, s_user));
    }

    [Fact]
    public async Task AnonymousCaller_KeepsTheTenant()
    {
        var context = Request();
        context.Request.Headers["X-Tenant-Id"] = s_other.ToString();

        var result = await ResolveAsync(context, Principal.Anonymous);

        result.Value.Should().Be(s_other);
        _events.Should().BeEmpty();
    }

    private static DefaultHttpContext Request(params object[] metadata)
    {
        var context = new DefaultHttpContext();
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(metadata), "GET /tenants/{tenantId}/sessions"));
        return context;
    }

    private async Task<Result<TenantId?>> ResolveAsync(HttpContext context, Principal caller, params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
        TenantResolution.Register(builder);
        builder.Services
            .AddSingleton<IPermissionEvaluator>(new GrantedTenants(_granted))
            .AddSingleton<ISecurityEventRecorder>(new CapturingRecorder(_events));
        using var services = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<TenantResolution>()
            .ResolveAsync(context, caller, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private sealed class GrantedTenants(HashSet<TenantId> granted) : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct) =>
            ValueTask.FromResult(granted.Contains(tenant));

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(granted.Contains(tenant));
    }

    private sealed class CapturingRecorder(List<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Add(securityEvent);
    }
}
