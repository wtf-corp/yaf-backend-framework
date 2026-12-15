using System.Reflection;
using System.Reflection.Emit;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Infrastructure;
using YAF.Infrastructure.Jobs;

namespace Infrastructure.Tests.Jobs;

// 07 §1, §1.1 (wake-up); 10 §2 (rows Jobs, Cron); plan 0032, T19: AddYafJobs, the registry of job types and the local signal.
public sealed class JobsBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void AddYafJobs_Twice_RegistersOnce()
    {
        var builder = Builder();
        builder.AddYafJobs(jobs => jobs.AddHandlersFrom<JobsBuilderTests>());
        var once = builder.Services.Count;

        builder.AddYafJobs(jobs => jobs.AddHandlersFrom<JobsBuilderTests>());

        builder.Services.Count.Should().Be(once);
    }

    [Fact]
    public void HostWithoutAddYafJobs_HasNoRunner()
    {
        var services = new ServiceCollection().AddYafInfrastructure();

        services.Select(descriptor => $"{descriptor.ServiceType} {descriptor.ImplementationType}")
            .Should().NotContain(registration => registration.Contains("YAF.Infrastructure.Jobs", StringComparison.Ordinal));
    }

    // A migrator adds its worker after the module that calls AddYafJobs; no key of Jobs or Cron is set.
    [Fact]
    public async Task MigratorHost_NeedsNoJobsSettings()
    {
        var builder = Builder();
        builder.AddYafJobs(jobs => jobs.AddHandlersFrom<JobsBuilderTests>());
        builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorkerStandIn()));
        using var host = builder.Build();

        await host.StartAsync(Ct).ConfigureAwait(true);
        await host.StopAsync(Ct).ConfigureAwait(true);
    }

    [Fact]
    public void LocalSignal_IsRegisteredUnderItsKey()
    {
        var builder = Builder();
        builder.AddYafJobs(_ => { });
        using var provider = builder.Services.BuildServiceProvider();

        var local = provider.GetRequiredKeyedService<IJobSignal>(JobServiceKeys.LocalSignal);

        local.Should().BeOfType<JobSignal>().And.BeSameAs(provider.GetRequiredService<IJobSignal>());
    }

    // A provider's notifier replaces the default signal; the listener still wakes the local one by its key.
    [Fact]
    public void SignalOfAProvider_ReplacesTheDefaultAndKeepsTheLocalOne()
    {
        var builder = Builder();
        builder.AddYafJobs(_ => { });
        var notifier = new JobSignal();
        builder.Services.AddSingleton<IJobSignal>(notifier);
        using var provider = builder.Services.BuildServiceProvider();

        var local = provider.GetRequiredKeyedService<IJobSignal>(JobServiceKeys.LocalSignal);

        (provider.GetRequiredService<IJobSignal>(), local).Should().Be((notifier, provider.GetRequiredService<JobSignal>()));
    }

    // The seam for a package that brings a job of its own (T56): a JobHandlerRegistration service, listed with the jobs of the assemblies.
    [Fact]
    public async Task HandlerRegistrationInTheContainer_IsListedBesideTheAssemblys()
    {
        var builder = Builder();
        builder.Services.AddSingleton<IJobStore>(new InMemoryJobStore(TimeProvider.System));
        builder.Services.AddSingleton(JobHandlerRegistration.Create<CloseSession, CloseSessionHandler>());
        builder.Services.AddScoped(_ => new CloseSessionHandler());
        builder.AddYafJobs(jobs => jobs.AddHandlersFrom<JobsBuilderTests>());
        using var host = builder.Build();
        await host.StartAsync(Ct).ConfigureAwait(true);

        var registry = host.Services.GetRequiredService<JobRegistry>();

        registry.Jobs.Select(job => job.Handler.HandlerType).Should().BeEquivalentTo(
            AssemblysJobHandlers().Append(typeof(CloseSessionHandler)).Distinct());
        registry.TryFind("tests.close-session", out var found).Should().BeTrue();
        found!.Handler.HandlerType.Should().Be<CloseSessionHandler>();
        await host.StopAsync(Ct).ConfigureAwait(true);
    }

    [Fact]
    public async Task HandlerRegistrationInTheContainerThatIsRefused_FailsTheStart()
    {
        var builder = Builder();
        builder.Services.AddSingleton(SampleJobs.Listed(new OpenDoor("0000")));
        builder.AddYafJobs(_ => { });
        using var host = builder.Build();

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(true))
            .Which.Message.Should().Contain("jobs-registry").And.Contain(nameof(OpenDoor)).And.Contain("[SecretData]");
    }

    [Fact]
    public void AddHandlersFrom_AssemblyWithoutRegistry_Throws()
    {
        var add = () => Builder().AddYafJobs(jobs => jobs.AddHandlersFrom<object>());

        add.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("YafHandlers");
    }

    private static IEnumerable<Type> AssemblysJobHandlers()
    {
        var registry = typeof(JobsBuilderTests).Assembly.GetCustomAttribute<YafHandlersAttribute>()!.Registry;
        return ((IHandlerRegistry)Activator.CreateInstance(registry)!).JobHandlers.Select(handler => handler.HandlerType);
    }

    private static HostApplicationBuilder Builder() =>
        Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });

    // YAF.Infrastructure cannot see YAF.Persistence.EfCore, so the migrator worker is known by its full name; this hosted service stands in.
    private static Type MigratorWorkerStandIn()
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("JobsMigratorStandIn"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("JobsMigratorStandIn");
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
