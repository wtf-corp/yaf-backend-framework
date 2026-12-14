using System.Reflection;
using System.Reflection.Emit;
using Infrastructure.Tests.Messaging.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Infrastructure;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;

namespace Infrastructure.Tests.Messaging;

// 06 §6 (AddYafMessaging, keyed transports); 10 §1 rules 2 and 7; plan 0027, T13, deviation 18, decision log of 2026-12-09 on #1422.
public sealed class MessagingBuilderTests
{
    [Fact]
    public async Task UseTransportFromConfiguration_UnregisteredKey_FailsNamingThePackage()
    {
        var builder = Builder(("Messaging:App", "conference"), ("Messaging:Service", "catalog"), ("Messaging:Transport", "RabbitMq"));
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(true))
            .Which.Message.Should().Contain("Messaging:Transport").And.Contain("YAF.Messaging.RabbitMq");
    }

    [Fact]
    public void AddYafMessaging_Twice_RegistersOnce()
    {
        var builder = Builder();
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        var once = builder.Services.Count;

        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());

        builder.Services.Count.Should().Be(once);
    }

    [Fact]
    public void HostWithoutAddYafMessaging_HasNoMessagingService()
    {
        var services = new ServiceCollection().AddYafInfrastructure();

        services.Select(descriptor => $"{descriptor.ServiceType} {descriptor.ImplementationType}")
            .Should().NotContain(registration => registration.Contains("YAF.Infrastructure.Messaging", StringComparison.Ordinal));
    }

    // A migrator adds its worker after the module that calls AddYafMessaging; no key of Messaging, Outbox or Inbox is set.
    [Fact]
    public async Task MigratorHost_NeedsNoMessagingSettingsAndResolvesNoTransport()
    {
        var builder = Builder();
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorkerStandIn()));
        using var host = builder.Build();

        await host.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        await host.StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    // The transport check of a migrator host looks for no transport, also when Messaging:Transport names one no package registers.
    [Fact]
    public async Task MigratorHost_WithAnUnregisteredTransport_Starts()
    {
        var builder = Builder(("Messaging:App", "conference"), ("Messaging:Service", "catalog"), ("Messaging:Transport", "RabbitMq"));
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorkerStandIn()));
        using var host = builder.Build();

        await host.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        await host.StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    [Fact]
    public async Task ApiHost_WithoutMessagingApp_FailsTheStartNamingTheKey()
    {
        var builder = Builder(("Messaging:Service", "catalog"), ("Messaging:Transport", "InMemory"));
        builder.AddYafMessaging(_ => { });
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(true))
            .Which.Failures.Should().ContainSingle().Which.Should().StartWith("Messaging:App");
    }

    // The binder's message quotes the value; only the section's own validation reports it, by key (item 35 of plan 0030).
    [Fact]
    public async Task UnconvertibleMessagingValue_FailsTheStartNamingTheKeyOnly()
    {
        var builder = Builder(
            ("Messaging:App", "conference"), ("Messaging:Service", "catalog"), ("Messaging:Transport", "InMemory"), ("Messaging:MaxConcurrency", "eight"));
        builder.Services.AddSingleton<IOutboxStore>(new InMemoryOutboxStore(TimeProvider.System));
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        var failures = (await start.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(true)).Which.Failures;
        failures.Should().ContainSingle(failure => failure.Contains("Messaging:MaxConcurrency", StringComparison.Ordinal));
        failures.Should().NotContain(failure => failure.Contains("eight", StringComparison.Ordinal));
    }

    [Fact]
    public void AddHandlersFrom_AssemblyWithoutRegistry_Throws()
    {
        var add = () => Builder().AddYafMessaging(messaging => messaging.AddHandlersFrom<object>());

        add.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("YafHandlers");
    }

    private static HostApplicationBuilder Builder(params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => KeyValuePair.Create(setting.Key, (string?)setting.Value)));
        return builder;
    }

    // YAF.Infrastructure cannot see YAF.Persistence.EfCore, so the migrator worker is known by its full name; this hosted service stands in.
    private static Type MigratorWorkerStandIn()
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("MigratorStandIn"), AssemblyBuilderAccess.Run).DefineDynamicModule("MigratorStandIn");
        var worker = module.DefineType(
            "YAF.Persistence.EfCore.Migrator.MigratorWorker`1", TypeAttributes.Public | TypeAttributes.Sealed, typeof(object), [typeof(IHostedService)]);
        worker.DefineGenericParameters("TDbContext");
        worker.DefineDefaultConstructor(MethodAttributes.Public);
        foreach (var method in typeof(IHostedService).GetMethods())
        {
            var body = worker.DefineMethod(
                method.Name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
                typeof(Task), [typeof(CancellationToken)]);
            var il = body.GetILGenerator();
            il.Emit(OpCodes.Call, typeof(Task).GetProperty(nameof(Task.CompletedTask))!.GetMethod!);
            il.Emit(OpCodes.Ret);
            worker.DefineMethodOverride(body, method);
        }

        return worker.CreateType().MakeGenericType(typeof(object));
    }
}
