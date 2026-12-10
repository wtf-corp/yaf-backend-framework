using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Core.Results;
using YAF.Domain.Events;

namespace Application.Tests.Registration;

public sealed class RegistrationTests
{
    [Fact]
    public void AddHandlersFrom_ReadsTheAssemblysRegistry()
    {
        var services = new ServiceCollection();

        services.AddYafApplication(app => app.AddHandlersFrom<RegistrationTests>());

        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IRequestHandler<Dispatching.PingCommand, Result>)
            && descriptor.ImplementationType == typeof(Dispatching.PingCommandHandler) && descriptor.Lifetime == ServiceLifetime.Scoped);
    }

    [Fact]
    public void AddHandlers_HandBuiltRegistry_RegistersItsServices()
    {
        var services = new ServiceCollection();

        services.AddYafApplication(app => app.AddHandlers(ThisAssembly, new HandBuiltRegistry()));

        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(PingHandlerStandIn));
    }

    [Fact]
    public void AddHandlers_SameAssemblyTwice_RegistersOnce()
    {
        var services = new ServiceCollection();

        services.AddYafApplication(app => app
            .AddHandlers(ThisAssembly, new HandBuiltRegistry())
            .AddHandlers(ThisAssembly, new HandBuiltRegistry()));

        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(PingHandlerStandIn));
        ((ApplicationRegistrations)Instance(services, typeof(ApplicationRegistrations))).Registries.Should().ContainSingle();
    }

    [Fact]
    public void AddHandlersFrom_AssemblyWithoutRegistry_ThrowsNamingIt()
    {
        var services = new ServiceCollection();

        var act = () => services.AddYafApplication(app => app.AddHandlersFrom<Result>());

        act.Should().Throw<InvalidOperationException>().WithMessage("*YAF.Core*YafHandlers*");
    }

    [Fact]
    public void CreateRegistry_NoParameterlessConstructor_ThrowsInvalidOperationException()
    {
        var services = new ServiceCollection();

        var act = () => services.AddYafApplication(app => app.AddHandlers(ThisAssembly, typeof(RegistryWithoutParameterlessConstructor)));

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{typeof(RegistryWithoutParameterlessConstructor)}*parameterless*");
    }

    [Fact]
    public void AddHandlersFrom_SameAssemblyTwice_CreatesTheRegistryOnce()
    {
        var services = new ServiceCollection();

        var act = () => services.AddYafApplication(app => app
            .AddHandlers(ThisAssembly, new HandBuiltRegistry())
            .AddHandlers(ThisAssembly, CreatableRegistry<RegistryThatMustNotBeCreated>()));

        act.Should().NotThrow();
    }

    [Fact]
    public void AddYafApplication_CalledTwice_RegistersOnce()
    {
        var once = new ServiceCollection();
        once.AddYafApplication(app => app.AddHandlers(ThisAssembly, new HandBuiltRegistry()));
        var twice = new ServiceCollection();

        twice.AddYafApplication(app => app.AddHandlers(ThisAssembly, new HandBuiltRegistry()));
        twice.AddYafApplication(app => app.AddHandlers(ThisAssembly, new HandBuiltRegistry()));

        twice.Select(descriptor => descriptor.ServiceType).Should().Equal(once.Select(descriptor => descriptor.ServiceType));
    }

    [Fact]
    public void UsePipeline_RegistersTheConfiguredOrder()
    {
        var services = new ServiceCollection();
        var middleware = new PingMiddleware().GetType();

        services.AddYafApplication(app => app.UsePipeline(pipeline => pipeline.Use(middleware)));

        Descriptor(services).Steps.Should().Equal(new PipelineStep(middleware, PipelineScope.All));
    }

    [Fact]
    public async Task Startup_RequestHandledTwice_FailsNamingIt()
    {
        var services = Services(new HandBuiltRegistry([], [typeof(PingQuery)]), new HandBuiltRegistry([], [typeof(PingQuery)]));

        var act = () => StartingAsync(services);

        (await act.Should().ThrowAsync<OptionsValidationException>()).WithMessage($"*{typeof(PingQuery).FullName}*more than one*");
    }

    [Fact]
    public async Task Startup_DeclaredRequestWithoutHandler_FailsNamingIt()
    {
        var services = Services(new HandBuiltRegistry([typeof(PingQuery), typeof(PongQuery)], [typeof(PingQuery)]));

        var act = () => StartingAsync(services);

        (await act.Should().ThrowAsync<OptionsValidationException>()).WithMessage($"*{typeof(PongQuery).FullName}*no handler*");
    }

    [Fact]
    public async Task Startup_EachRequestHandledOnce_Starts()
    {
        var services = Services(new HandBuiltRegistry([typeof(PingQuery)], []), new HandBuiltRegistry([], [typeof(PingQuery)]));

        var act = () => StartingAsync(services);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Startup_StartAsyncAlone_DoesNotCheck()
    {
        var services = Services(new HandBuiltRegistry([], [typeof(PingQuery)]), new HandBuiltRegistry([], [typeof(PingQuery)]));

        var starting = () => StartingAsync(services);

        services.Should().ContainSingle(descriptor => descriptor.ImplementationInstance is HandlerStartupCheck)
            .Which.ServiceType.Should().Be<IStartupCheck>();
        await starting.Should().ThrowAsync<OptionsValidationException>();
    }

    private static Assembly ThisAssembly => typeof(RegistrationTests).Assembly;

    /// <summary>The services <c>AddYafApplication</c> registers, over the given registries (one assembly has only one registry).</summary>
    private static IServiceCollection Services(params IHandlerRegistry[] registries)
    {
        var services = new ServiceCollection().AddLogging().AddMetrics().AddYafApplication(_ => { });
        Array.ForEach(registries, ((ApplicationRegistrations)Instance(services, typeof(ApplicationRegistrations))).Add);
        return services;
    }

    /// <summary>Runs every startup validator, as a host does before it starts any hosted service.</summary>
    private static async Task StartingAsync(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        foreach (var validator in provider.GetServices<IAsyncStartupValidator>())
        {
            await validator.ValidateAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A registry type that has a public parameterless constructor, as the constraint shows.</summary>
    private static Type CreatableRegistry<TRegistry>()
        where TRegistry : IHandlerRegistry, new() => typeof(TRegistry);

    private static object Instance(IServiceCollection services, Type serviceType) =>
        services.Single(descriptor => descriptor.ServiceType == serviceType).ImplementationInstance!;

    private static IPipelineDescriptor Descriptor(ServiceCollection services)
    {
        var descriptor = services.Single(service => service.ServiceType == typeof(IPipelineDescriptor));
        return (IPipelineDescriptor)descriptor.ImplementationFactory!(null!);
    }

    private sealed class PingMiddleware : IRequestMiddleware<PingQuery, Result>
    {
        public ValueTask<Result> InvokeAsync(PingQuery request, RequestDelegate<Result> next, CancellationToken ct) => next(ct);
    }

    /// <summary>A registry the reader cannot create: its only constructor takes an argument.</summary>
    private class RegistryWithoutParameterlessConstructor(IHandlerRegistry inner) : IHandlerRegistry
    {
        public IReadOnlyCollection<Type> DeclaredRequests => inner.DeclaredRequests;

        public IReadOnlyCollection<Type> HandledRequests => inner.HandledRequests;

        public IReadOnlyCollection<IntegrationEventHandlerRegistration> IntegrationEventHandlers => inner.IntegrationEventHandlers;

        public void Register(IServiceCollection services) => inner.Register(services);

        public bool TrySend<TResult>(IRequest<TResult> request, IRequestRunner runner, CancellationToken ct, out ValueTask<TResult> result) =>
            inner.TrySend(request, runner, ct, out result);

        public bool TryStream<TItem>(IStreamQuery<TItem> query, IRequestRunner runner, CancellationToken ct, out IAsyncEnumerable<TItem> items) =>
            inner.TryStream(query, runner, ct, out items);

        public bool TryPublish(IDomainEvent domainEvent, IRequestRunner runner, CancellationToken ct, out ValueTask<Result> result) =>
            inner.TryPublish(domainEvent, runner, ct, out result);
    }

    /// <summary>A registry whose creation fails the test: the reader may create it only for an assembly not yet added.</summary>
    private sealed class RegistryThatMustNotBeCreated() : RegistryWithoutParameterlessConstructor(Fail())
    {
        private static IHandlerRegistry Fail() => throw new InvalidOperationException("The registry of an assembly already added was created.");
    }
}
