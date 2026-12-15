using Microsoft.Extensions.DependencyInjection;
using YAF.Analyzers.Handlers;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Core.Ids;

namespace Analyzers.Tests.Handlers;

public sealed class JobRegistryGeneratorTests
{
    private const string Usings = """
        using System.Threading;
        using System.Threading.Tasks;
        using YAF.Application;
        using YAF.Application.Jobs;
        using YAF.Application.Scheduling;
        using YAF.Core.Results;

        """;

    [Fact]
    public async Task JobHandler_IsListedWithItsJobType()
    {
        const string source = Usings + """
            namespace Probe;
            [Job("catalog.send-reminder")]
            public sealed record SendReminder(string SessionId) : IJob;
            internal sealed class SendReminderHandler : IJobHandler<SendReminder>
            {
                public ValueTask<Result> HandleAsync(SendReminder job, JobContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        var registration = registry.JobHandlers.Should().ContainSingle().Subject;
        registration.JobType.Should().Be(Type(result, "Probe.SendReminder"));
        registration.HandlerType.Should().Be(Type(result, "Probe.SendReminderHandler"));
        registry.CronJobs.Should().BeEmpty();
        registry.DeclaredRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task TwoHandlersOfOneJob_AreBothListed()
    {
        const string source = Usings + """
            namespace Probe;
            [Job("catalog.send-reminder")]
            public sealed record SendReminder(string SessionId) : IJob;
            internal sealed class MailReminder : IJobHandler<SendReminder>
            {
                public ValueTask<Result> HandleAsync(SendReminder job, JobContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            internal sealed class PushReminder : IJobHandler<SendReminder>
            {
                public ValueTask<Result> HandleAsync(SendReminder job, JobContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var job = Type(result, "Probe.SendReminder");
        Registry(result).JobHandlers.Select(registration => (registration.JobType, registration.HandlerType)).Should().BeEquivalentTo(
            [(job, Type(result, "Probe.MailReminder")), (job, Type(result, "Probe.PushReminder"))]);
    }

    [Fact]
    public async Task CronJob_IsListedWithNameAndDefaultSchedule()
    {
        const string source = Usings + """
            namespace Probe;
            [CronJob("catalog.close-finished-sessions", DefaultSchedule = "0 */15 * * * *")]
            internal sealed class CloseFinishedSessions : ICronJob
            {
                public ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            [CronJob("catalog.rebuild-agenda")]
            internal sealed class RebuildAgenda : ICronJob
            {
                public ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.CronJobs.Select(registration => (registration.CronJobType, registration.Name, registration.DefaultSchedule)).Should().BeEquivalentTo(
            [
                (Type(result, "Probe.CloseFinishedSessions"), "catalog.close-finished-sessions", (string?)"0 */15 * * * *"),
                (Type(result, "Probe.RebuildAgenda"), "catalog.rebuild-agenda", (string?)null),
            ]);
        registry.JobHandlers.Should().BeEmpty();
    }

    [Fact]
    public async Task Handlers_AreRegisteredAsScopedServices()
    {
        const string source = Usings + """
            namespace Probe;
            [Job("catalog.send-reminder")]
            public sealed record SendReminder(string SessionId) : IJob;
            internal sealed class SendReminderHandler : IJobHandler<SendReminder>
            {
                public ValueTask<Result> HandleAsync(SendReminder job, JobContext context, CancellationToken ct) =>
                    ValueTask.FromResult(job.SessionId == "s-1" && context.Attempt == 1 ? Result.Success() : Result.Failure(JobErrors.Retry(System.TimeSpan.FromMinutes(1))));
            }
            [CronJob("catalog.close-finished-sessions", DefaultSchedule = "0 */15 * * * *")]
            internal sealed class CloseFinishedSessions : ICronJob
            {
                public ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        var services = new ServiceCollection();
        registry.Register(services);
        var handler = Type(result, "Probe.SendReminderHandler");
        var cronJob = Type(result, "Probe.CloseFinishedSessions");
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == handler && descriptor.ImplementationType == handler
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == cronJob && descriptor.ImplementationType == cronJob
            && descriptor.Lifetime == ServiceLifetime.Scoped);

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var job = (IJob)Activator.CreateInstance(Type(result, "Probe.SendReminder"), "s-1")!;
        var outcome = await registry.JobHandlers.Single()
            .InvokeAsync(scope.ServiceProvider, job, new JobContext(JobId.New(), "catalog.send-reminder", "default", 1), TestContext.Current.CancellationToken)
            .ConfigureAwait(true);
        outcome.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task AssemblyWithoutJobs_GeneratesTheRegistryAsBefore()
    {
        const string source = Usings + """
            namespace Probe;
            public sealed record Open : ICommand<Result>;
            internal sealed class OpenHandler : IRequestHandler<Open, Result>
            {
                public ValueTask<Result> HandleAsync(Open request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        var services = new ServiceCollection();
        registry.Register(services);
        registry.HandledRequests.Should().Equal(Type(result, "Probe.Open"));
        registry.JobHandlers.Should().BeEmpty();
        registry.CronJobs.Should().BeEmpty();
        services.Should().ContainSingle().Which.ImplementationType.Should().Be(Type(result, "Probe.OpenHandler"));
    }

    [Fact]
    public async Task CronJobWithoutAttributeOrStructJobHandler_FailsTheRegistration()
    {
        const string source = Usings + """
            namespace Probe;
            [Job("catalog.send-reminder")]
            public sealed record SendReminder(string SessionId) : IJob;
            internal struct SendReminderHandler : IJobHandler<SendReminder>
            {
                public ValueTask<Result> HandleAsync(SendReminder job, JobContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            internal sealed class RebuildAgenda : ICronJob
            {
                public ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.JobHandlers.Should().BeEmpty();
        registry.CronJobs.Should().BeEmpty();
        registry.Invoking(r => r.Register(new ServiceCollection())).Should().Throw<InvalidOperationException>()
            .WithMessage("*Probe.SendReminderHandler*Probe.RebuildAgenda*");
    }

    [Fact]
    public async Task JobHandlerAndCronJobTheRegistryCannotName_FailTheRegistrationNamingThem()
    {
        const string source = Usings + """
            namespace Probe;
            [Job("catalog.send-reminder")]
            public sealed record SendReminder(string SessionId) : IJob;
            public static class Hidden
            {
                private sealed class SendReminderHandler : IJobHandler<SendReminder>
                {
                    public ValueTask<Result> HandleAsync(SendReminder job, JobContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                }
                [CronJob("catalog.rebuild-agenda", DefaultSchedule = "0 0 * * *")]
                private sealed class RebuildAgenda : ICronJob
                {
                    public ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct) => ValueTask.FromResult(Result.Success());
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var registry = Registry(result);
        registry.JobHandlers.Should().BeEmpty();
        registry.CronJobs.Should().BeEmpty();
        registry.Invoking(r => r.Register(new ServiceCollection())).Should().Throw<InvalidOperationException>()
            .WithMessage("*Probe.Hidden.SendReminderHandler*Probe.Hidden.RebuildAgenda*");
    }

    [Fact]
    public async Task CronJobWithABlankName_FailsTheRegistrationNamingIt()
    {
        const string source = Usings + """
            namespace Probe;
            [CronJob(" ")]
            internal sealed class RebuildAgenda : ICronJob
            {
                public ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct) => ValueTask.FromResult(Result.Success());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Registry(result).Invoking(r => r.Register(new ServiceCollection())).Should().Throw<InvalidOperationException>()
            .WithMessage("*Probe.RebuildAgenda*");
    }

    private static Task<HarnessResult> RunAsync(string source) => GeneratorHarness.RunAsync(source, [new HandlerRegistryGenerator()]);

    private static Type Type(HarnessResult result, string name) => result.Assembly!.GetType(name, throwOnError: true)!;

    private static IHandlerRegistry Registry(HarnessResult result)
    {
        var attribute = result.Assembly!.GetCustomAttributes(typeof(YafHandlersAttribute), inherit: false).OfType<YafHandlersAttribute>().SingleOrDefault();
        attribute.Should().NotBeNull("the generator emits [assembly: YafHandlers(...)]");
        return (IHandlerRegistry)Activator.CreateInstance(attribute!.Registry)!;
    }
}
