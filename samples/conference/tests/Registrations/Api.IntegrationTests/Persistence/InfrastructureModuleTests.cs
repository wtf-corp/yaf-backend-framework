using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Infrastructure;
using YAF.Samples.Conference.Registrations.Infrastructure.Authorization;
using YAF.Samples.Conference.Registrations.Infrastructure.ReadModels;
using YAF.Samples.Conference.Registrations.Infrastructure.Repositories;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Persistence;

// What AddRegistrationsInfrastructure registers: the repository, the read model, in Development only the stand-in for the grants
// (ADR-0015; 09 §4: deny by default), and both transports, chosen by configuration (06 §8 item 6; ADR-0019 decision 4). What the read model
// returns is proved on PostgreSQL by the API's tests. The host's transport is read through MessagingOperations: naming one is YAF6001.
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

    [Fact]
    public void RabbitMqByConfiguration_RegistersTheRabbitMqTransport()
    {
        var builder = MessagingBuilder(Environments.Production, ("Messaging:Transport", "RabbitMq"), ("ConnectionStrings:rabbit", "amqps://broker.example.test/"));

        builder.AddRegistrationsInfrastructure();
        using var host = builder.Build();
        var resolve = () => MessagingOperations.For(host.Services);

        builder.Services.Should().Contain(service => service.IsKeyedService && Equals(service.ServiceKey, "RabbitMq"));
        resolve.Should().Throw<InvalidOperationException>().WithMessage("The host's transport is rabbitmq;*");
    }

    // The API's committed appsettings.json and appsettings.Development.json, which the build copies next to the tests.
    [Fact]
    public void InMemoryByDefault_InDevelopment()
    {
        var builder = MessagingBuilder(Environments.Development);
        builder.Configuration.SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json");

        builder.AddRegistrationsInfrastructure();
        using var host = builder.Build();

        MessagingOperations.For(host.Services).Should().NotBeNull("the host's transport is the in-memory one");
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

    // A host of the service with the application layer, built and never started, so no broker or database is needed.
    private static HostApplicationBuilder MessagingBuilder(string environment, params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"registrations"),
            .. settings.Select(setting => KeyValuePair.Create(setting.Key, (string?)setting.Value)),
        ]);
        builder.Services.AddYafApplication(_ => { });
        return builder;
    }
}
