using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Messaging.RabbitMq;

namespace Messaging.RabbitMq.Tests;

// 10 §2 (deviation 9); 06 §4 (deviation 8), §5; plan 0028, T10. The URIs name an example.test host and no credential.
public sealed class RabbitMqOptionsTests
{
    private const string PlainUri = "amqp://broker.example.test:5672/";
    private const string TlsUri = "amqps://broker.example.test:5671/";

    [Fact]
    public void Defaults_AreTheDocumentedOnes()
    {
        var options = new RabbitMqTransportOptions();

        options.ConnectionName.Should().Be("rabbit");
        options.MaxDeliveries.Should().Be(10);
        options.RetryDelay.Should().Be(TimeSpan.FromSeconds(5));
        options.MaxMessageBytes.Should().Be(16_777_216);
    }

    [Fact]
    public async Task PlainAmqpOutsideDevelopment_FailsTheStart()
    {
        using var host = Host(Environments.Production, ("ConnectionStrings:rabbit", PlainUri));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Failures.Should().ContainSingle().Which.Should().Contain("ConnectionStrings:rabbit").And.Contain("amqps").And.NotContain(PlainUri);
    }

    [Fact]
    public async Task AmqpsOutsideDevelopment_Passes()
    {
        using var host = Host(Environments.Production, ("ConnectionStrings:rabbit", TlsUri));

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PlainAmqpInDevelopment_Passes()
    {
        using var host = Host(Environments.Development, ("ConnectionStrings:rabbit", PlainUri));

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MissingConnectionString_FailsTheStart()
    {
        using var host = Host(Environments.Development, ("Messaging:RabbitMq:ConnectionName", "broker"), ("ConnectionStrings:rabbit", PlainUri));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Failures.Should().ContainSingle().Which.Should().Contain("ConnectionStrings:broker");
    }

    [Fact]
    public async Task ConnectionStringNotAnAmqpUri_FailsTheStart()
    {
        using var host = Host(Environments.Development, ("ConnectionStrings:rabbit", "Host=broker.example.test"));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Failures.Should().ContainSingle().Which.Should().Contain("ConnectionStrings:rabbit").And.NotContain("broker.example.test");
    }

    [Fact]
    public async Task InboxRetentionNotAboveTheRetrySpan_FailsTheStart()
    {
        using var host = Host(Environments.Production, ("ConnectionStrings:rabbit", TlsUri), ("Inbox:Retention", "00:00:50"));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Failures.Should().ContainSingle().Which.Should().Contain("Inbox:Retention")
            .And.Contain("Messaging:RabbitMq:MaxDeliveries").And.Contain("Messaging:RabbitMq:RetryDelay");
    }

    [Fact]
    public async Task MaxDeliveriesBelowOne_FailsTheStartNamingTheKey()
    {
        using var host = Host(Environments.Production, ("ConnectionStrings:rabbit", TlsUri), ("Messaging:RabbitMq:MaxDeliveries", "0"));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Failures.Should().ContainSingle().Which.Should().StartWith("Messaging:RabbitMq:").And.Contain("MaxDeliveries");
    }

    // The binder's message quotes the value; only the Messaging section's validation reports it, by key (item 35 of plan 0030).
    [Fact]
    public async Task UnconvertibleMessagingValue_IsReportedByKeyOnly()
    {
        using var host = Host(Environments.Production, ("ConnectionStrings:rabbit", TlsUri), ("Messaging:MaxConcurrency", "eight"));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        var failures = (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures;
        failures.Should().ContainSingle(failure => failure.Contains("Messaging:MaxConcurrency", StringComparison.Ordinal));
        failures.Should().NotContain(failure => failure.Contains("eight", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MigratorHost_ChecksNothing()
    {
        using var host = Host(Environments.Production, migrator: true, ("ConnectionStrings:rabbit", PlainUri), ("Inbox:Retention", "00:00:01"));

        var result = await host.Services.GetRequiredService<RabbitMqStartupCheck>().RunAsync(TestContext.Current.CancellationToken);

        result.IsSuccess.Should().BeTrue();
    }

    // A host on another transport, such as a sample service on InMemory that also registers the RabbitMQ transport, needs no broker.
    [Fact]
    public async Task NotSelected_ChecksNothing()
    {
        using var host = Host(Environments.Production, ("Messaging:Transport", "InMemory"), ("Inbox:Retention", "00:00:01"));

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static IHost Host(string environment, params (string Key, string Value)[] settings) =>
        Host(environment, migrator: false, settings);

    // The Messaging and Inbox sections AddYafMessaging binds, with Messaging:Transport RabbitMq unless a setting says otherwise.
    private static IHost Host(string environment, bool migrator, params (string Key, string Value)[] settings)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create("Messaging:Transport", (string?)"RabbitMq")]);
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => KeyValuePair.Create(setting.Key, (string?)setting.Value)));
        builder.Services.AddYafOptions<MessagingOptions>("Messaging");
        builder.Services.AddYafOptions<InboxOptions>("Inbox");
        RabbitMqStartupCheck.Register(builder.Services);
        if (migrator)
        {
            // The adapter knows the migrator worker of YAF.Persistence.EfCore by its full name only; this stands in for it. The host is
            // never started, so the stand-in is never created.
            var worker = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("MigratorStandIn"), AssemblyBuilderAccess.Run)
                .DefineDynamicModule("MigratorStandIn").DefineType("YAF.Persistence.EfCore.Migrator.MigratorWorker`1", TypeAttributes.Public | TypeAttributes.Sealed);
            worker.DefineGenericParameters("TDbContext");
            builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), worker.CreateType().MakeGenericType(typeof(object))));
        }

        return builder.Build();
    }
}
