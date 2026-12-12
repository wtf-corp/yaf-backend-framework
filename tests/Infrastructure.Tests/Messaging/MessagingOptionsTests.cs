using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Core.Messaging;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Infrastructure.Messaging.Transports;

namespace Infrastructure.Tests.Messaging;

// 10 §1 rules 2, 3 and 7, §2; 06 §3.1, §4, §6, §7; plan 0027, T11, deviations 9 and 18, decision log of 2026-12-09 on #1422.
public sealed class MessagingOptionsTests
{
    [Fact]
    public void Defaults_AreThoseOf06()
    {
        var messaging = new MessagingOptions();
        var outbox = new OutboxOptions();
        var inbox = new InboxOptions();

        (messaging.App, messaging.Service, messaging.Transport).Should().Be((null, null, null));
        (messaging.ShutdownGrace, messaging.MaxConcurrency, messaging.InMemory.MaxDeliveries).Should().Be((TimeSpan.FromSeconds(20), 8, 5));
        (outbox.PollInterval, outbox.BatchSize, outbox.MaxAttempts).Should().Be((TimeSpan.FromSeconds(2), 100, 20));
        (outbox.ClaimDuration, outbox.LagThreshold, outbox.Retention).Should().Be((TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), TimeSpan.FromDays(7)));
        outbox.OnParked.Should().BeEmpty();
        (inbox.Retention, inbox.MaxDeliveries).Should().Be((TimeSpan.FromDays(14), 10));
    }

    [Fact]
    public void Topology_DefaultsToProvision() => new MessagingOptions().Topology.Should().Be(TopologyMode.Provision);

    [Theory]
    [InlineData(" ", "catalog", "Messaging:App")]
    [InlineData("conference", null, "Messaging:Service")]
    public void App_OrService_Missing_FailsNamingTheKey(string? app, string? service, string key)
    {
        var options = new MessagingOptions { App = app, Service = service, Transport = "InMemory" };

        var result = new MessagingOptionsValidation(isMigrator: false).Validate(Options.DefaultName, options);

        result.Failures.Should().ContainSingle().Which.Should().StartWith(key).And.NotContainAny("conference", "catalog");
    }

    [Fact]
    public void Transport_Missing_FailsNamingTheKey()
    {
        var options = new MessagingOptions { App = "conference", Service = "catalog" };

        var result = new MessagingOptionsValidation(isMigrator: false).Validate(Options.DefaultName, options);

        result.Failures.Should().ContainSingle().Which.Should().StartWith("Messaging:Transport");
    }

    [Fact]
    public void RequiredKeys_InAMigratorHost_AreNotChecked()
    {
        var result = new MessagingOptionsValidation(isMigrator: true).Validate(Options.DefaultName, new MessagingOptions());

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void MaxAttempts_BelowOne_Fails()
    {
        var result = new OutboxOptionsValidator().Validate(Options.DefaultName, new OutboxOptions { MaxAttempts = 0 });

        result.Failures.Should().ContainSingle().Which.Should().Contain(nameof(OutboxOptions.MaxAttempts));
    }

    [Fact]
    public void PollInterval_NotPositive_Fails()
    {
        var result = new OutboxOptionsValidator().Validate(Options.DefaultName, new OutboxOptions { PollInterval = TimeSpan.Zero });

        result.Failures.Should().ContainSingle().Which.Should().Contain(nameof(OutboxOptions.PollInterval));
    }

    [Fact]
    public void OnParked_UnknownValue_Fails()
    {
        var options = new OutboxOptions { OnParked = { ["catalog.session-published.v1"] = (OnParked)7 } };

        var result = new OutboxOptionsValidator().Validate(Options.DefaultName, options);

        result.Failures.Should().ContainSingle().Which.Should().Contain("Outbox:OnParked");
    }

    [Fact]
    public void InboxRetention_NotPositive_Fails()
    {
        var result = new InboxOptionsValidator().Validate(Options.DefaultName, new InboxOptions { Retention = TimeSpan.FromDays(-1) });

        result.Failures.Should().ContainSingle().Which.Should().Contain(nameof(InboxOptions.Retention));
    }

    [Fact]
    public void GeneratedValidators_AcceptTheDefaults()
    {
        var messaging = new MessagingOptionsValidator().Validate(Options.DefaultName, new MessagingOptions());
        var outbox = new OutboxOptionsValidator().Validate(Options.DefaultName, new OutboxOptions());
        var inbox = new InboxOptionsValidator().Validate(Options.DefaultName, new InboxOptions());

        (messaging.Succeeded, outbox.Succeeded, inbox.Succeeded).Should().Be((true, true, true));
    }

    [Fact]
    public void NoMemberOfTheThreeClasses_IsRequiredByAnnotation()
    {
        Type[] types = [typeof(MessagingOptions), typeof(InMemoryTransportOptions), typeof(OutboxOptions), typeof(InboxOptions)];

        var required = types.SelectMany(type => type.GetProperties()).Where(property => property.IsDefined(typeof(RequiredAttribute), inherit: true));

        required.Should().BeEmpty("a migrator host needs no messaging settings");
    }

    [Fact]
    public void MigratorHost_IsRecognisedByAHostedServiceNamedMigratorWorker()
    {
        IServiceCollection services = new ServiceCollection();
        services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorkerStandIn()));

        MigratorHost.IsMigrator(services).Should().BeTrue();
        MigratorHost.IsMigrator(new ServiceCollection()).Should().BeFalse();
    }

    [Fact]
    public void MigratorHost_WorkerRegisteredAfterTheCheckWasCreated_IsSeen()
    {
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton<IValidateOptions<MessagingOptions>>(_ => new MessagingOptionsValidation(MigratorHost.IsMigrator(services)));
        services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorkerStandIn()));
        using var provider = services.BuildServiceProvider();

        var result = provider.GetRequiredService<IValidateOptions<MessagingOptions>>().Validate(Options.DefaultName, new MessagingOptions());

        result.Succeeded.Should().BeTrue();
    }

    // YAF.Infrastructure cannot see YAF.Persistence.EfCore, so the migrator worker is known by its full name; this stands in for it.
    private static Type MigratorWorkerStandIn()
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("MigratorStandIn"), AssemblyBuilderAccess.Run).DefineDynamicModule("MigratorStandIn");
        var worker = module.DefineType("YAF.Persistence.EfCore.Migrator.MigratorWorker`1", TypeAttributes.Public | TypeAttributes.Sealed);
        worker.DefineGenericParameters("TDbContext");
        return worker.CreateType().MakeGenericType(typeof(object));
    }
}
