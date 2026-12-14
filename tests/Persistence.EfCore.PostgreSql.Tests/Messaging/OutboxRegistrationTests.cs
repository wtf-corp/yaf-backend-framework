using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging;

// A host has one outbox context (plan 0030, T6). The hosts are never built: the tests read the registrations.
public sealed class OutboxRegistrationTests
{
    private const string Unopened = "Host=localhost;Database=unused";

    [Fact]
    public void SecondOutboxContext_IsRefused()
    {
        var builder = Builder();
        Register<FirstOutboxContext>(builder, "first", (options, services) => new FirstOutboxContext(options, services));
        var registered = builder.Services.ToList();

        var act = () => Register<SecondOutboxContext>(builder, "second", (options, services) => new SecondOutboxContext(options, services));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{nameof(SecondOutboxContext)}*{nameof(FirstOutboxContext)}*UseOutbox*");
        builder.Services.Should().Equal(registered);
    }

    [Fact]
    public void OneOutboxContextBesideAnother_Registers()
    {
        var builder = Builder();
        Register<FirstOutboxContext>(builder, "first", (options, services) => new FirstOutboxContext(options, services));

        var act = () => Register<PlainContext>(builder, "plain", (options, services) => new PlainContext(options, services));

        act.Should().NotThrow();
        builder.Services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(PlainContext));
    }

    [Fact]
    public void SameOutboxContextTwice_RegistersOnce()
    {
        var builder = Builder();
        Register<FirstOutboxContext>(builder, "first", (options, services) => new FirstOutboxContext(options, services));
        var registered = builder.Services.ToList();

        var act = () => Register<FirstOutboxContext>(builder, "first", (options, services) => new FirstOutboxContext(options, services));

        act.Should().NotThrow();
        builder.Services.Should().Equal(registered);
    }

    // The factory is never called; it shows the analyzer that the context is created (CA1812), which only the container does.
    private static IHostApplicationBuilder Register<TContext>(
        HostApplicationBuilder builder, string connectionName, Func<DbContextOptions<TContext>, IYafDbContextServices, TContext> create)
        where TContext : YafDbContext
    {
        ArgumentNullException.ThrowIfNull(create);
        return builder.AddYafPostgres<TContext>(connectionName);
    }

    private static HostApplicationBuilder Builder()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        // The direct connection strings make each outbox context register its notifier as well as its claims and listener.
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:first", Unopened),
            KeyValuePair.Create<string, string?>("ConnectionStrings:first-direct", Unopened),
            KeyValuePair.Create<string, string?>("ConnectionStrings:second", Unopened),
            KeyValuePair.Create<string, string?>("ConnectionStrings:second-direct", Unopened),
            KeyValuePair.Create<string, string?>("ConnectionStrings:plain", Unopened),
            KeyValuePair.Create<string, string?>("Redaction:Hmac:KeyId", "1"),
            KeyValuePair.Create<string, string?>("Redaction:Hmac:Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
        ]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        return builder;
    }

    private sealed class FirstOutboxContext(DbContextOptions<FirstOutboxContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IOutboxDbContext
    {
        public DbSet<OutboxRow> Outbox => Set<OutboxRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class SecondOutboxContext(DbContextOptions<SecondOutboxContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IOutboxDbContext
    {
        public DbSet<OutboxRow> Outbox => Set<OutboxRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
