using System.Reflection;
using System.Reflection.Emit;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Infrastructure;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §1, §1.1 (wake-up); 10 §2 (rows Jobs, Cron); plan 0032, T19: AddYafJobs, the registry of job types and the local signal.
public sealed class JobsBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A handler the host registered itself is kept: AddHandlersFrom adds no second registration (created here, it is seen as used: CA1812).
    [Fact]
    public void AddYafJobs_Twice_RegistersOnce()
    {
        var builder = Builder();
        builder.Services.AddScoped(_ => new CloseSessionHandler());
        builder.AddYafJobs(jobs => jobs.AddHandlersFrom<JobsBuilderTests>());
        var once = builder.Services.Count;

        builder.AddYafJobs(jobs => jobs.AddHandlersFrom<JobsBuilderTests>());

        builder.Services.Count.Should().Be(once);
        builder.Services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(CloseSessionHandler));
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

    // The seam for a package that brings a job of its own (T56): a JobHandlerRegistration service, listed beside the job the generated
    // registry of this assembly lists (CloseSessionHandler, its one concrete job handler).
    [Fact]
    public async Task HandlerRegistrationInTheContainer_IsListedBesideTheAssemblys()
    {
        var builder = Builder();
        builder.Services.AddSingleton<IJobStore>(new InMemoryJobStore(TimeProvider.System))
            .AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(TimeProvider.System));
        builder.Services.AddSingleton(SampleJobs.Listed(new SendReminder(SessionId.From(Guid.Parse("0193c000-0000-7000-8000-000000000003")), "Hall A")));

        // What the runners the host starts need beside the store (T23).
        builder.Services.AddYafApplication(_ => { }).AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(TimeProvider.System));
        builder.AddYafJobs(jobs => jobs.AddHandlersFrom<JobsBuilderTests>());
        using var host = builder.Build();
        await host.StartAsync(Ct).ConfigureAwait(true);

        var registry = host.Services.GetRequiredService<JobRegistry>();

        registry.Jobs.ToDictionary(job => job.Type, job => job.Handler.HandlerType).Should().Equal(new Dictionary<Type, Type>
        {
            [typeof(CloseSession)] = typeof(CloseSessionHandler),
            [typeof(SendReminder)] = typeof(ListedHandler<SendReminder>),
        });
        builder.Services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(CloseSessionHandler))
            .Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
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
