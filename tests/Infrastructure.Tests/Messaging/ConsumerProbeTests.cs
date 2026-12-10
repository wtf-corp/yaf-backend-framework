using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 15 §5 (AsyncIdentity); 04 §7 (application code creates no context); the owner's answer to Q10; plan 0027, T64. The probe runs work where
// the consumer runtime runs a handler, for the test packages, through the method of T21.
public sealed class ConsumerProbeTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000064"));
    private static readonly PrincipalRef s_initiator = new(PrincipalKind.User, UserId.From(Guid.Parse("0192aa00-0000-7000-8000-000000000064")));

    [Fact]
    public async Task Run_GivesTheWorkTheContextAHandlerGets()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);
        IExecutionContext? seen = null;

        await new ConsumerProbe(host.Services).RunAsync(s_tenant, s_initiator, (scope, _) =>
        {
            seen = scope.GetRequiredService<IExecutionContextAccessor>().Current;
            return ValueTask.FromResult(Result.Success());
        }, Ct).ConfigureAwait(true);

        seen.Should().NotBeNull();
        (seen!.Actor.Kind, seen.Actor.Name, seen.Actor.UserId).Should().Be((PrincipalKind.System, "consumer:yaf.probe", (UserId?)null));
        (seen.TenantId, seen.Initiator, seen.Origin).Should().Be(((TenantId?)s_tenant, s_initiator, "integration-event"));
        (host.UnitOfWork.Commits, host.Runs.All.Count).Should().Be((1, 0));
    }

    [Fact]
    public async Task Run_ReturnsTheWorksResult()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var result = await new ConsumerProbe(host.Services).RunAsync(s_tenant, null,
            (_, _) => ValueTask.FromResult(Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError())), Ct).ConfigureAwait(true);

        result.Errors.Select(error => error.Code).Should().Equal(ApplicationErrors.ConcurrencyConflict.Code);
        (host.UnitOfWork.Commits, host.UnitOfWork.Rollbacks).Should().Be((0, 1));
    }

    [Fact]
    public async Task Run_WritesNoInboxRow()
    {
        var inbox = new RecordingInbox();
        await using var services = new ServiceCollection().AddLogging().AddMetrics().AddYafApplication(_ => { })
            .AddSingleton<FakeUnitOfWork>().AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<FakeUnitOfWork>())
            .AddSingleton<IInboxStore>(inbox).BuildServiceProvider();

        var result = await new ConsumerProbe(services).RunAsync(s_tenant, s_initiator, (_, _) => ValueTask.FromResult(Result.Success()), Ct)
            .ConfigureAwait(true);

        (result.IsSuccess, inbox.Calls, services.GetRequiredService<FakeUnitOfWork>().Commits).Should().Be((true, 0, 1));
    }

    [Fact]
    public async Task Run_WithoutATenant_Throws()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);
        var ran = false;

        var run = () => new ConsumerProbe(host.Services).RunAsync(default, null, (_, _) =>
        {
            ran = true;
            return ValueTask.FromResult(Result.Success());
        }, Ct).AsTask();

        await run.Should().ThrowAsync<ArgumentException>().ConfigureAwait(true);
        (ran, host.UnitOfWork.Commits).Should().Be((false, 0));
    }

    [Fact]
    public async Task Probe_IsInternalAndNotARegisteredService()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        (typeof(ConsumerProbe).IsPublic, typeof(ConsumerProbe).IsVisible).Should().Be((false, false));
        host.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ConsumerProbe)).Should().BeFalse();
        host.Services.GetService<ConsumerProbe>().Should().BeNull();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingInbox : IInboxStore
    {
        public int Calls { get; private set; }

        public ValueTask<bool> TryRecordAsync(string consumer, MessageId messageId, CancellationToken ct)
        {
            Calls++;
            return ValueTask.FromResult(true);
        }
    }
}
