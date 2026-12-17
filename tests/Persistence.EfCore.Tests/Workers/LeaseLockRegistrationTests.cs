using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.Workers;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Workers;

// 10 §1 and #1744: AddYafLeaseLock<TContext> fails the start of a host that does not register TContext, instead of the lock's first
// TryAcquireAsync; a migrator host takes no lock and is not checked. The start runs every startup check the host registers, as the runner of
// AddYafApplication does. Npgsql over a connection string that is never opened: no test reaches a database.
public sealed class LeaseLockRegistrationTests
{
    [Fact]
    public async Task LeaseLockOnAContextThatIsNotRegistered_FailsTheStart()
    {
        var failures = await StartAsync(services => services.AddYafLeaseLock<LeasesContext>());

        failures.Should().ContainSingle().Which.Should().Match(
            $"lease-lock-context: AddYafLeaseLock<{nameof(LeasesContext)}>*{typeof(LeasesContext).FullName}*not registered*AddYafDbContext*");
    }

    [Fact]
    public async Task LeaseLockOnARegisteredContext_Starts()
    {
        var mapsLeases = false;
        var failures = await StartAsync(
            services => services
                .AddYafDbContext<LeasesContext>(options => options.UseNpgsql("Host=localhost;Database=unused"))
                .AddYafLeaseLock<LeasesContext>(),
            scope =>
            {
                using var context = new LeasesContext(
                    scope.GetRequiredService<DbContextOptions<LeasesContext>>(), scope.GetRequiredService<IYafDbContextServices>());
                mapsLeases = context.Model.FindEntityType(typeof(LeaseRow)) is not null;
            });

        failures.Should().BeEmpty();
        mapsLeases.Should().BeTrue();
    }

    [Fact]
    public async Task LeaseLockOnAContextThatIsNotRegistered_InAMigratorHost_Starts()
    {
        var failures = await StartAsync(services => services
            .AddYafLeaseLock<LeasesContext>()
            .AddHostedService<MigratorWorker<LeasesContext>>());

        failures.Should().BeEmpty();
    }

    [Fact]
    public void AddYafLeaseLock_CalledTwice_RegistersOneCheck()
    {
        var services = new ServiceCollection().AddYafLeaseLock<LeasesContext>().AddYafLeaseLock<LeasesContext>();

        services.Count(descriptor => descriptor.ServiceType == typeof(IStartupCheck)).Should().Be(1);
    }

    private static async Task<List<string>> StartAsync(Action<IServiceCollection> configure, Action<IServiceProvider>? inspect = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        services.AddSingleton(new TestClock().TimeProvider);
        configure(services);
        var host = services.BuildServiceProvider();
        await using var disposal = host.ConfigureAwait(false);
        var failures = new List<string>();
        foreach (var check in host.GetServices<IStartupCheck>())
        {
            var result = await check.RunAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                failures.Add($"{check.Name}: {result.Message}");
            }
        }

        using var scope = host.CreateScope();
        inspect?.Invoke(scope.ServiceProvider);
        return failures;
    }

    private sealed class LeasesContext(DbContextOptions<LeasesContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), ILeasesDbContext
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
