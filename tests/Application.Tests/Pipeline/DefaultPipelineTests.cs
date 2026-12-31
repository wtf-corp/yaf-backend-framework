using Application.Tests.Dispatching;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Input;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Testing;

namespace Application.Tests.Pipeline;

public sealed class DefaultPipelineTests
{
    [Fact]
    public void UseDefaults_OrdersTheBuiltInSteps()
    {
        var builder = new PipelineBuilder();

        builder.UseDefaults();

        builder.Build().Steps.Should().Equal(
            new PipelineStep(typeof(TelemetryMiddleware<,>), PipelineScope.All),
            new PipelineStep(typeof(ExceptionBoundaryMiddleware<,>), PipelineScope.All),
            new PipelineStep(typeof(TimeoutMiddleware<,>), PipelineScope.All),
            new PipelineStep(typeof(AuthorizationMiddleware<,>), PipelineScope.All),
            new PipelineStep(typeof(InputGuardMiddleware<,>), PipelineScope.Commands),
            new PipelineStep(typeof(ValidationMiddleware<,>), PipelineScope.All),
            new PipelineStep(typeof(UnitOfWorkMiddleware<,>), PipelineScope.Commands),
            new PipelineStep(typeof(QueryTransactionMiddleware<,>), PipelineScope.Queries),
            new PipelineStep(typeof(IdempotencyMiddleware<,>), PipelineScope.Commands));
    }

    // An app names a step in InsertBefore and InsertAfter, which it can only do with a public type (04 §3).
    [Fact]
    public void UseDefaults_EveryStep_IsPublic()
    {
        var steps = new PipelineBuilder().UseDefaults().Build().Steps;

        steps.Select(step => step.Middleware).Should().OnlyContain(middleware => middleware.IsPublic);
    }

    [Fact]
    public void Defaults_TimeoutAfterTheBoundaryAndAuthorizationAfterTimeout()
    {
        var steps = new PipelineBuilder().UseDefaults().Build().Steps;

        steps.SkipWhile(step => step.Middleware != typeof(ExceptionBoundaryMiddleware<,>)).Skip(1).FirstOrDefault()
            .Should().Be(new PipelineStep(typeof(TimeoutMiddleware<,>), PipelineScope.All));
        steps.SkipWhile(step => step.Middleware != typeof(TimeoutMiddleware<,>)).Skip(1).FirstOrDefault()
            .Should().Be(new PipelineStep(typeof(AuthorizationMiddleware<,>), PipelineScope.All));
    }

    [Fact]
    public void Defaults_GuardCommandInputAfterAuthorization()
    {
        var steps = new PipelineBuilder().UseDefaults().Build().Steps;

        steps.SkipWhile(step => step.Middleware != typeof(AuthorizationMiddleware<,>)).Skip(1).FirstOrDefault()
            .Should().Be(new PipelineStep(typeof(InputGuardMiddleware<,>), PipelineScope.Commands));
    }

    // The guard is one step, scoped to commands, so no query passes through it (04 §3 step 5).
    [Fact]
    public void Defaults_QueryIsNotGuarded()
    {
        var steps = new PipelineBuilder().UseDefaults().Build().Steps;

        steps.Where(step => step.Middleware == typeof(InputGuardMiddleware<,>)).Should()
            .Equal(new PipelineStep(typeof(InputGuardMiddleware<,>), PipelineScope.Commands));
    }

    // PingCommand declares no marker. The caller is a user in a tenant, so only the missing marker can refuse it (04 §3, 09 §1 S1).
    [Fact]
    public async Task Defaults_RequestWithoutAMarker_IsRefused()
    {
        var services = new ServiceCollection().AddLogging().AddMetrics()
            .AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()))
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork());
        services.AddYafApplication(app => app.UsePipeline(pipeline => pipeline.UseDefaults()));
        var registry = new DispatchingRegistry();
        registry.Register(services);
        ((ApplicationRegistrations)services.Single(service => service.ServiceType == typeof(ApplicationRegistrations)).ImplementationInstance!)
            .Add(registry);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(new PingCommand(), TestContext.Current.CancellationToken);

        result.ShouldFailWith(AuthorizationErrors.Undeclared);
        scope.ServiceProvider.GetRequiredService<CallLog>().Entries.Should().BeEmpty();
    }

    [Fact]
    public void Render_Defaults_MatchesTheApprovedText()
    {
        var text = new PipelineBuilder().UseDefaults().Build().Render();

        Approvals.Verify(text, "pipeline");
    }
}
