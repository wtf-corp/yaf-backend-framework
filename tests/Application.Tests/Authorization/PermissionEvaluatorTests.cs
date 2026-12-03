using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Testing;

namespace Application.Tests.Authorization;

public sealed class PermissionEvaluatorTests : IDisposable
{
    private const string MaxEntriesKey = "Authorization:PrivilegeCache:MaxEntries";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("8f0c2f51-7b0e-4d43-9a43-2d7f6b8f0a01"));
    private static readonly TenantId s_otherTenant = TenantId.From(Guid.Parse("8f0c2f51-7b0e-4d43-9a43-2d7f6b8f0a09"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("3a3e9c7d-1f6b-4c55-8d0e-6a2b9f4e1c02"));
    private static readonly Principal s_principal = Principal.User(s_user);

    private readonly TestClock _clock = new();
    private readonly FakePrivilegeSource _source = new();
    private ServiceProvider? _provider;
    private IServiceScope? _scope;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IServiceProvider Services => _scope!.ServiceProvider;

    [Fact]
    public async Task Privileged_AsksTheSourceEveryTime()
    {
        var evaluator = Evaluator();
        _source.Grant(s_tenant, "publish");

        var first = await HoldsAsync(evaluator, "publish");
        var second = await HoldsAsync(evaluator, "publish");

        (first, second, _source.Lookups).Should().Be((true, true, 2));
    }

    [Fact]
    public async Task Ordinary_IsAnsweredFromTheCacheWithinItsLifetime()
    {
        var evaluator = await WarmAsync();
        _source.RevokeAll();
        _clock.Advance(TimeSpan.FromSeconds(59));

        var holds = await HoldsAsync(evaluator, "view");

        (holds, _source.Lookups).Should().Be((true, 1));
    }

    [Fact]
    public async Task Evict_DropsTheUsersEntries()
    {
        var evaluator = await WarmAsync();
        _source.Grant(s_otherTenant, "view");
        await HoldsAsync(evaluator, "view", s_otherTenant);
        _source.RevokeAll();

        Services.GetRequiredService<IPrivilegeCacheInvalidator>().Evict(s_user);

        (await HoldsAsync(evaluator, "view"), await HoldsAsync(evaluator, "view", s_otherTenant), _source.Lookups).Should().Be((false, false, 4));
    }

    [Fact]
    [Control("S2")]
    public async Task FailedLookup_WithinTheStaleWindow_UsesTheEntry()
    {
        var evaluator = await WarmAsync();
        _source.Failing = true;
        _clock.Advance(TimeSpan.FromSeconds(90));

        var holds = await HoldsAsync(evaluator, "view");

        (holds, _source.Lookups).Should().Be((true, 2));
    }

    [Fact]
    [Control("S2")]
    public async Task FailedLookup_BeyondIt_Denies()
    {
        var evaluator = await WarmAsync();
        _source.Failing = true;
        _clock.Advance(TimeSpan.FromSeconds(91));

        var holds = await HoldsAsync(evaluator, "view");

        (holds, _source.Lookups).Should().Be((false, 2));
    }

    [Fact]
    [Control("S2")]
    public async Task FailedLookup_Privileged_DeniesAtOnce()
    {
        _source.Grant(s_tenant, "publish");
        var evaluator = await WarmAsync();
        _source.Failing = true;

        var holds = await HoldsAsync(evaluator, "publish");

        (holds, _source.Lookups).Should().Be((false, 2));
    }

    [Fact]
    public async Task SystemActor_HoldsEverything()
    {
        var evaluator = Evaluator();
        var system = Principal.System("cron:purge-retention");

        var holds = await evaluator.HoldsAsync(system, s_tenant, "sessions", "publish", Ct);
        var hasAny = await evaluator.HasAnyAsync(system, s_tenant, Ct);

        (holds, hasAny, _source.Lookups).Should().Be((true, true, 0));
    }

    [Fact]
    public async Task Anonymous_HoldsNothing()
    {
        var evaluator = Evaluator();
        _source.Grant(s_tenant, "view");

        var holds = await evaluator.HoldsAsync(Principal.Anonymous, s_tenant, "sessions", "view", Ct);
        var hasAny = await evaluator.HasAnyAsync(Principal.Anonymous, s_tenant, Ct);

        (holds, hasAny, _source.Lookups).Should().Be((false, false, 0));
    }

    [Fact]
    public async Task NoSource_Denies()
    {
        var evaluator = Evaluator(withSource: false);

        var holds = await HoldsAsync(evaluator, "view");
        var hasAny = await evaluator.HasAnyAsync(s_principal, s_tenant, Ct);

        (holds, hasAny).Should().Be((false, false));
    }

    [Fact]
    public async Task MaxEntries_DropsTheOldest()
    {
        var evaluator = await WarmAsync(new() { [MaxEntriesKey] = "2" });
        await HoldsAsync(evaluator, "view", s_otherTenant);
        await HoldsAsync(evaluator, "view", s_otherTenant, Principal.Service("billing"));

        await HoldsAsync(evaluator, "view", s_otherTenant, Principal.Service("billing"));
        await HoldsAsync(evaluator, "view");

        _source.Lookups.Should().Be(4);
    }

    public void Dispose()
    {
        _scope?.Dispose();
        _provider?.Dispose();
    }

    private static ValueTask<bool> HoldsAsync(IPermissionEvaluator evaluator, string permission, TenantId? tenant = null, Principal? principal = null) =>
        evaluator.HoldsAsync(principal ?? s_principal, tenant ?? s_tenant, "sessions", permission, Ct);

    // An evaluator whose cache holds the user's grants in the tenant, with "view", after one lookup.
    private async Task<IPermissionEvaluator> WarmAsync(Dictionary<string, string?>? configuration = null)
    {
        var evaluator = Evaluator(configuration);
        _source.Grant(s_tenant, "view");
        await HoldsAsync(evaluator, "view").ConfigureAwait(false);
        return evaluator;
    }

    private IPermissionEvaluator Evaluator(Dictionary<string, string?>? configuration = null, bool withSource = true)
    {
        var services = new ServiceCollection().AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider);
        if (withSource)
        {
            services.AddSingleton<IPrivilegeSource>(_source);
        }

        if (configuration is not null)
        {
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build());
        }

        services.AddYafApplication(app => app.AddCapabilities<EvaluatorCatalog>());
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        _scope = _provider.CreateScope();
        return Services.GetRequiredService<IPermissionEvaluator>();
    }

    private abstract class EvaluatorCatalog : ICapabilityCatalog
    {
        public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("view"), Permission.Define("publish", privileged: true));
    }

    // Grants every principal the "sessions" permissions of a tenant; counts the lookups and throws while failing.
    private sealed class FakePrivilegeSource : IPrivilegeSource
    {
        private readonly HashSet<(TenantId Tenant, PermissionGrant Grant)> _grants = [];

        public int Lookups { get; private set; }

        public bool Failing { get; set; }

        public void Grant(TenantId tenant, string permission) => _grants.Add((tenant, new PermissionGrant("sessions", permission)));

        public void RevokeAll() => _grants.Clear();

        public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct)
        {
            Lookups++;
            return Failing
                ? throw new InvalidOperationException("The privilege store is unavailable.")
                : ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(_grants.Where(held => held.Tenant == tenant).Select(held => held.Grant).ToHashSet());
        }
    }
}
