using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Infrastructure.Workers;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.PostgreSql.Workers;
using YAF.Persistence.EfCore.Workers;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// An audited host seals its audit rows under a lock (07 §4, amendment of 2026-12-17; 05 §10; 10 §1, fail at startup): the lease lock of a
// context with ILeasesDbContext, the advisory lock of ConnectionStrings:<name>-direct, or a lock of the app. The pledges' context is audited
// and has no table of leases. Only the start validation runs, so no host here connects.
public sealed class AuditSealerLockTests
{
    private const string Main = "Host=main.invalid;Database=courses";
    private const string Direct = "Host=direct.invalid;Database=courses";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AuditedHostWithoutALock_FailsItsStartNamingTheContextAndBothRemedies()
    {
        await using var host = Build<PledgeContext>(direct: null);

        var start = () => ValidateAsync(host);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain(typeof(PledgeContext).FullName).And.Contain(nameof(ILeasesDbContext)).And.Contain("ConnectionStrings:<name>-direct");
    }

    [Fact]
    public async Task AuditedContextWithLeases_GetsTheLeaseLockByItself()
    {
        await using var host = Build<CourseContext>(direct: null);

        await ValidateAsync(host);

        host.GetServices<IDistributedLock>().Should().ContainSingle().Which.Should().BeOfType<LeaseDistributedLock<CourseContext>>();
    }

    [Fact]
    public async Task AuditedHostWithTheDirectConnection_GetsTheAdvisoryLock()
    {
        await using var host = Build<PledgeContext>(Direct);

        await ValidateAsync(host);

        host.GetServices<IDistributedLock>().Should().ContainSingle().Which.Should().BeOfType<AdvisoryDistributedLock>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LockTheAppRegistered_Stays(bool appFirst)
    {
        await using var host = Build<CourseContext>(Direct, services => services.AddSingleton<IDistributedLock>(new AppLock()), appFirst);

        await ValidateAsync(host);

        host.GetRequiredService<IDistributedLock>().Should().BeOfType<AppLock>();
    }

    // Deny by default (the owner's decision of 2026-12-18 on #1968): without the execution context services the sealer cannot take its lease
    // lock nor open its scope, so the start fails instead of the sealer logging that it does not seal.
    [Fact]
    public async Task AuditedHostWithoutAddYafApplication_FailsItsStartNamingTheContextAndTheRemedy()
    {
        await using var host = Build<CourseContext>(direct: null, application: false);

        var start = () => ValidateAsync(host);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain("audit-sealer-lock").And.Contain(typeof(CourseContext).FullName).And.Contain("AddYafApplication");
    }

    [Fact]
    public async Task MigratorHost_IsNotChecked()
    {
        await using var host = Build<PledgeContext>(direct: null, services => services.AddHostedService<MigratorWorker<PledgeContext>>());

        var start = () => ValidateAsync(host);

        await start.Should().NotThrowAsync();
    }

    // Runs every validator a host runs at start, before any hosted service.
    private static async Task ValidateAsync(IServiceProvider host)
    {
        foreach (var validator in host.GetServices<IAsyncStartupValidator>())
        {
            await validator.ValidateAsync(Ct).ConfigureAwait(true);
        }
    }

    // A host of an audited context, with the app's registrations before or after AddYafPostgres, and with AddYafApplication unless told not.
    private static ServiceProvider Build<TContext>(
        string? direct, Action<IServiceCollection>? configure = null, bool configureFirst = false, bool application = true)
        where TContext : YafDbContext
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", Main),
            KeyValuePair.Create("ConnectionStrings:courses-direct", direct),
        ]);
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        if (application)
        {
            builder.Services.AddYafApplication(_ => { });
        }

        TestKeys.AddTo(builder);
        if (configureFirst)
        {
            configure?.Invoke(builder.Services);
        }

        builder.AddYafPostgres<TContext>("courses");
        if (!configureFirst)
        {
            configure?.Invoke(builder.Services);
        }

        return builder.Services.BuildServiceProvider();
    }

    private sealed class AppLock : IDistributedLock
    {
        public ValueTask<IDistributedLockHandle?> TryAcquireAsync(string name, CancellationToken ct) => ValueTask.FromResult<IDistributedLockHandle?>(null);
    }
}
