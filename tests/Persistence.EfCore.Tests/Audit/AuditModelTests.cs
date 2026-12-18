using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Workers;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Audit;

// 05 §2 and §7, Q7, Q9: a context that implements IAuditDbContext gets the four audit tables from ApplyYafModel and the Audit options; one that
// does not gets neither. Npgsql over a connection string that is never opened builds the models: no test reaches a database.
public sealed class AuditModelTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    private readonly TestClock _clock = new();

    private readonly FakeExecutionContext _accessor = FakeExecutionContext.ForUser(UserId.New(), TenantId.New());

    [Fact]
    public void ContextWithAudit_MapsTheFourTablesOf05()
    {
        using var provider = Build<WithAuditContext>();
        using var context = new WithAuditContext(Options<WithAuditContext>(provider), Services(provider));

        var model = context.Model.GetRelationalModel();

        var audit = model.FindTable("yaf_audit", schema: null)!;
        audit.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "id", "tenant_id", "occurred_at", "actor", "initiator", "origin", "correlation_id", "trace_id", "entity", "entity_id", "operation",
            "changes", "xact_id");
        audit.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("id", "occurred_at");
        audit.FindColumn("changes")!.StoreType.Should().Be("jsonb");
        audit.FindColumn("xact_id")!.StoreType.Should().Be("bigint");
        var seals = model.FindTable("yaf_audit_seals", schema: null)!;
        seals.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "audit_id", "occurred_at", "tenant_id", "sequence", "prev_hash", "hash");
        seals.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("audit_id", "occurred_at");
        var checkpoints = model.FindTable("yaf_audit_checkpoints", schema: null)!;
        checkpoints.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "id", "tenant_id", "month", "last_sequence", "last_hash", "row_count", "key_id", "signature", "created_at");
        checkpoints.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("id");
        var anchor = model.FindTable("yaf_audit_anchor", schema: null)!;
        anchor.Columns.Select(column => column.Name).Should().BeEquivalentTo("id", "tenant_id", "sequence", "hash", "anchored_at");
        anchor.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("id");
    }

    [Fact]
    public void ContextWithAudit_TheFourRowTypesAreTenantOwned()
    {
        using var provider = Build<WithAuditContext>();
        using var context = new WithAuditContext(Options<WithAuditContext>(provider), Services(provider));

        var filters = new[] { typeof(AuditRow), typeof(AuditSealRow), typeof(AuditCheckpointRow), typeof(AuditAnchorRow) }
            .SelectMany(type => context.Model.FindEntityType(type)!.GetDeclaredQueryFilters().Select(filter => filter.Key));

        filters.Should().Equal("tenant", "tenant", "tenant", "tenant");
    }

    [Fact]
    public void ContextWithoutIt_MapsNoTable()
    {
        using var provider = Build<WithoutAuditContext>();
        using var context = new WithoutAuditContext(Options<WithoutAuditContext>(provider), Services(provider));

        var mapped = new[] { typeof(AuditRow), typeof(AuditSealRow), typeof(AuditCheckpointRow), typeof(AuditAnchorRow) }
            .Select(type => context.Model.FindEntityType(type));

        mapped.Should().AllSatisfy(entityType => entityType.Should().BeNull());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NotAudited_BlankReason_Throws(string reason)
    {
        var create = () => new NotAuditedAttribute(reason);

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void NotAudited_KeepsTheReason()
    {
        var attribute = new NotAuditedAttribute("A cache of the catalogue, rebuilt from audited rows.");

        attribute.Reason.Should().Be("A cache of the catalogue, rebuilt from audited rows.");
    }

    [Fact]
    public void AuditOptions_Defaults_AreOneMinuteAndFiveSeconds()
    {
        using var host = BuildHost([]);

        var options = host.GetRequiredService<IOptions<AuditOptions>>().Value;

        options.SealLagThreshold.Should().Be(TimeSpan.FromMinutes(1));
        options.SealInterval.Should().Be(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AuditOptions_Defaults_AreValid()
    {
        // An audit context requires the audit ring (plan 0023, T46), so the host gets a generated key of it.
        var start = () => StartAsync(
        [
            KeyValuePair.Create<string, string?>("Encryption:Keys:audit:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>("Encryption:Current:audit", "test"),
        ]);

        await start.Should().NotThrowAsync();
    }

    [Fact]
    public void AuditOptions_AreReadFromTheSectionAudit()
    {
        using var host = BuildHost(
            [KeyValuePair.Create<string, string?>("Audit:SealLagThreshold", "00:02:00"), KeyValuePair.Create<string, string?>("Audit:SealInterval", "00:00:01")]);

        var options = host.GetRequiredService<IOptions<AuditOptions>>().Value;

        options.SealLagThreshold.Should().Be(TimeSpan.FromMinutes(2));
        options.SealInterval.Should().Be(TimeSpan.FromSeconds(1));
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:01:00")]
    public async Task SealLagThreshold_NotPositive_FailsNamingTheKey(string value)
    {
        var start = () => StartAsync([KeyValuePair.Create<string, string?>("Audit:SealLagThreshold", value)]);

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*Audit:SealLagThreshold*");
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:00:05")]
    public async Task SealInterval_NotPositive_FailsNamingTheKey(string value)
    {
        var start = () => StartAsync([KeyValuePair.Create<string, string?>("Audit:SealInterval", value)]);

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*Audit:SealInterval*");
    }

    [Fact]
    public void ContextWithoutIt_RegistersNoAuditOptions()
    {
        using var provider = Build<WithoutAuditContext>();

        var sections = provider.GetServices<YAF.Application.Configuration.YafOptionsSection>().Select(section => section.Section);

        sections.Should().NotContain("Audit");
    }

    private static DbContextOptions<TContext> Options<TContext>(ServiceProvider provider)
        where TContext : DbContext
        => provider.GetRequiredService<DbContextOptions<TContext>>();

    private static IYafDbContextServices Services(ServiceProvider provider) => provider.GetRequiredService<IYafDbContextServices>();

    private ServiceProvider Build<TContext>()
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(_accessor);
        services.AddSingleton(_clock.TimeProvider);
        services.AddYafDbContext<TContext>(options => options.UseNpgsql(UnusedConnection));
        return services.BuildServiceProvider();
    }

    // A host without the hosting package: the configuration and the context's registrations, validated as a host's start validates them.
    private ServiceProvider BuildHost(KeyValuePair<string, string?>[] configuration)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build());
        services.AddSingleton<IExecutionContextAccessor>(_accessor);
        services.AddSingleton(_clock.TimeProvider);
        services.AddSingleton<IMeterFactory>(_ => new MeterFactory());
        services.AddYafApplication(_ => { });
        services.AddYafDbContext<WithAuditContext>(options => options.UseNpgsql(UnusedConnection));
        return services.BuildServiceProvider();
    }

    private async Task StartAsync(KeyValuePair<string, string?>[] configuration)
    {
        var host = BuildHost(configuration);
        await using var disposal = host.ConfigureAwait(false);
        foreach (var validator in host.GetServices<IAsyncStartupValidator>())
        {
            await validator.ValidateAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }

    // The project has no Microsoft.Extensions.Diagnostics, so no AddMetrics: the host's recorders get their meters from this factory.
    private sealed class MeterFactory : IMeterFactory
    {
        private readonly List<Meter> _meters = [];

        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options);
            _meters.Add(meter);
            return meter;
        }

        public void Dispose() => _meters.ForEach(meter => meter.Dispose());
    }

    // It keeps the leases too, so that its host has the sealer's lock (07 §4).
    private sealed class WithAuditContext(DbContextOptions<WithAuditContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IAuditDbContext, ILeasesDbContext
    {
        public DbSet<AuditRow> AuditRows => Set<AuditRow>();

        public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

        public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

        public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class WithoutAuditContext(DbContextOptions<WithoutAuditContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
