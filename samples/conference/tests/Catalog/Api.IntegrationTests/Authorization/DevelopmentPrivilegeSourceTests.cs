using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Infrastructure;
using YAF.Samples.Conference.Catalog.Infrastructure.Authorization;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Authorization;

// The Development stand-in for the catalog's grants (ADR-0015): what the configuration grants a user in a tenant, and nothing elsewhere.
public sealed class DevelopmentPrivilegeSourceTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly UserId _user = UserId.New();
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task GetPermissions_GrantedInTheTenant_ReturnsThemAsync()
    {
        var source = Source(("0", "sessions.view"), ("1", "sessions.manage"));

        var granted = await source.GetPermissionsAsync(Principal.User(_user), _tenant, _ct).ConfigureAwait(true);

        granted.Should().BeEquivalentTo([new PermissionGrant("sessions", "view"), new PermissionGrant("sessions", "manage")]);
    }

    [Fact]
    public async Task GetPermissions_InAnotherTenant_ReturnsNothingAsync()
    {
        var source = Source(("0", "sessions.view"));

        var granted = await source.GetPermissionsAsync(Principal.User(_user), TenantId.New(), _ct).ConfigureAwait(true);

        granted.Should().BeEmpty();
    }

    [Fact]
    public async Task GetPermissions_MalformedGrant_ThrowsAsync()
    {
        var source = Source(("0", "sessions"));

        var lookup = async () => await source.GetPermissionsAsync(Principal.User(_user), _tenant, _ct).ConfigureAwait(true);

        await lookup.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true);
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Staging", false)]
    public void AddCatalogInfrastructure_RegistersTheSourceInDevelopmentOnly(string environment, bool registered)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });

        builder.AddCatalogInfrastructure();

        builder.Services.Any(service => service.ServiceType == typeof(IPrivilegeSource)).Should().Be(registered);
    }

    private DevelopmentPrivilegeSource Source(params (string Index, string Grant)[] grants)
    {
        var options = new DevelopmentPrivilegesOptions();
        options[_user.ToString()] = new() { [_tenant.ToString()] = [.. grants.Select(grant => grant.Grant)] };
        return new(Options.Create(options));
    }
}

// The grants are bound from the section DevelopmentPrivileges, as before, and a malformed one stops the start (10 §1 rules 1, 2).
public sealed class DevelopmentPrivilegesOptionsTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly UserId _user = UserId.New();
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task AddCatalogInfrastructure_GrantsInTheSection_SourceReturnsThemAsync()
    {
        using var provider = Services("sessions.view");

        var granted = await provider.GetRequiredService<IPrivilegeSource>().GetPermissionsAsync(Principal.User(_user), _tenant, _ct).ConfigureAwait(true);

        granted.Should().BeEquivalentTo([new PermissionGrant("sessions", "view")]);
    }

    [Fact]
    public void AddCatalogInfrastructure_MalformedGrant_FailsValidation()
    {
        using var provider = Services("sessions");

        var resolve = () => provider.GetRequiredService<IOptions<DevelopmentPrivilegesOptions>>().Value;

        resolve.Should().Throw<OptionsValidationException>().Which.OptionsType.Should().Be<DevelopmentPrivilegesOptions>();
    }

    [Fact]
    public void Validate_WellFormedGrants_Succeeds()
    {
        var options = new DevelopmentPrivilegesOptions { [_user.ToString()] = new() { [_tenant.ToString()] = ["sessions.view", "sessions.manage"] } };

        var result = new DevelopmentPrivilegesOptionsValidator().Validate(name: null, options);

        result.Succeeded.Should().BeTrue();
    }

    private ServiceProvider Services(string grant)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>($"DevelopmentPrivileges:{_user}:{_tenant}:0", grant)]);
        builder.AddCatalogInfrastructure();
        return builder.Services.BuildServiceProvider();
    }
}
