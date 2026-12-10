using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Infrastructure;
using YAF.Samples.Conference.Registrations.Infrastructure.Authorization;
using YAF.Samples.Conference.Registrations.Infrastructure.ReadModels;
using YAF.Samples.Conference.Registrations.Infrastructure.Repositories;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Persistence;

// What AddRegistrationsInfrastructure registers: the repository, the read model and, in Development only, the stand-in for the grants
// (ADR-0015; 09 §4: deny by default). What the read model returns is proved on PostgreSQL by the API's tests.
public sealed class InfrastructureModuleTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly UserId _user = UserId.New();
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public void Module_RegistersTheRepositoryAndTheReadModel()
    {
        var builder = Builder(Environments.Production);

        builder.AddRegistrationsInfrastructure();

        ImplementationOf<IAttendeeRepository>(builder).Should().Be<AttendeeRepository>();
        ImplementationOf<IAttendeeReadModel>(builder).Should().Be<AttendeeReadModel>();
    }

    [Fact]
    public void PrivilegeSource_OutsideDevelopment_IsNotRegistered()
    {
        var builder = Builder(Environments.Staging);

        builder.AddRegistrationsInfrastructure();

        builder.Services.Should().NotContain(service => service.ServiceType == typeof(IPrivilegeSource));
    }

    [Fact]
    public async Task PrivilegeSource_InDevelopment_GrantsWhatTheSectionSaysAsync()
    {
        var builder = Builder(Environments.Development, "attendees.view");

        builder.AddRegistrationsInfrastructure();
        using var provider = builder.Services.BuildServiceProvider();
        var source = provider.GetRequiredService<IPrivilegeSource>();

        source.Should().BeOfType<DevelopmentPrivilegeSource>();
        (await source.GetPermissionsAsync(Principal.User(_user), _tenant, _ct).ConfigureAwait(true))
            .Should().BeEquivalentTo([new PermissionGrant("attendees", "view")]);
        (await source.GetPermissionsAsync(Principal.User(_user), TenantId.New(), _ct).ConfigureAwait(true)).Should().BeEmpty();
    }

    [Fact]
    public void PrivilegeSource_MalformedGrant_FailsValidation()
    {
        var builder = Builder(Environments.Development, "attendees");

        builder.AddRegistrationsInfrastructure();
        using var provider = builder.Services.BuildServiceProvider();
        var resolve = () => provider.GetRequiredService<IOptions<DevelopmentPrivilegesOptions>>().Value;

        resolve.Should().Throw<OptionsValidationException>().Which.OptionsType.Should().Be<DevelopmentPrivilegesOptions>();
    }

    private static Type? ImplementationOf<TService>(HostApplicationBuilder builder) =>
        builder.Services.SingleOrDefault(service => service.ServiceType == typeof(TService))?.ImplementationType;

    private HostApplicationBuilder Builder(string environment, string? grant = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        if (grant is not null)
        {
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>($"DevelopmentPrivileges:{_user}:{_tenant}:0", grant)]);
        }

        return builder;
    }
}
