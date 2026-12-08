using IntegrationTestApp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The cross-tenant request suite's check of yaf_security_events (15 §5; 09 §8; plan 0023, T68): rows present before its requests stay
// unchanged and none is deleted, rows its user adds name no tenant or one of its two, and rows another actor adds name neither. The test
// app has no security events table, so each test builds its own database with the table of EventContext, as RowLevelSecurityAssertTests
// builds its own, and runs the check on what it reads before and after changing the table.
[Trait("Category", "Docker")]
public sealed class SecurityEventRowsCheckTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _own = TenantId.New();
    private readonly TenantId _other = TenantId.New();
    private readonly string _actor = SecurityEventRows.Actor(UserId.New());

    [Fact]
    public async Task UpdatedEarlierRow_Fails()
    {
        using var scope = await DatabaseAsync().ConfigureAwait(true);
        var earlier = await AddAsync(scope, Row(_actor, _own)).ConfigureAwait(true);
        var before = await SecurityEventRows.ReadAsync(scope.Context, _ct).ConfigureAwait(true);

        earlier.Reason = "changed";
        await scope.Context.SaveChangesAsync(_ct).ConfigureAwait(true);

        (await CheckAsync(scope, before).ConfigureAwait(true)).Should().Equal($"Security event {earlier.Id} changed.");
    }

    [Fact]
    public async Task DeletedEarlierRow_Fails()
    {
        using var scope = await DatabaseAsync().ConfigureAwait(true);
        var earlier = await AddAsync(scope, Row("system:security-events", null)).ConfigureAwait(true);
        var before = await SecurityEventRows.ReadAsync(scope.Context, _ct).ConfigureAwait(true);

        scope.Context.SecurityEvents.Remove(earlier);
        await scope.Context.SaveChangesAsync(_ct).ConfigureAwait(true);

        (await CheckAsync(scope, before).ConfigureAwait(true)).Should().Equal($"Security event {earlier.Id} was deleted.");
    }

    [Fact]
    public async Task AppendedRowNamingAnotherTenant_Fails()
    {
        using var scope = await DatabaseAsync().ConfigureAwait(true);
        var before = await SecurityEventRows.ReadAsync(scope.Context, _ct).ConfigureAwait(true);
        var foreign = TenantId.New();

        var added = await AddAsync(scope, Row(_actor, foreign)).ConfigureAwait(true);

        (await CheckAsync(scope, before).ConfigureAwait(true)).Should()
            .Equal($"Security event {added.Id} of the suite's user names tenant {foreign.Value}, which is not one of the suite's.");
    }

    [Fact]
    public async Task RowOfAnotherActorNamingASuiteTenant_Fails()
    {
        using var scope = await DatabaseAsync().ConfigureAwait(true);
        var before = await SecurityEventRows.ReadAsync(scope.Context, _ct).ConfigureAwait(true);

        var added = await AddAsync(scope, Row(SecurityEventRows.Actor(UserId.New()), _other)).ConfigureAwait(true);

        (await CheckAsync(scope, before).ConfigureAwait(true)).Should()
            .Equal($"Security event {added.Id} of another actor names tenant {_other.Value}, one of the suite's.");
    }

    // A known tenant named inside data counts as one in tenant_id (#1302).
    [Fact]
    public async Task NewRowOfTheUser_TenantInsideData_Fails()
    {
        using var scope = await DatabaseAsync().ConfigureAwait(true);
        var before = await SecurityEventRows.ReadAsync(scope.Context, _ct).ConfigureAwait(true);
        var foreign = TenantId.New();
        var row = Row(_actor, null);
        row.Data = $$"""{"target": "{{foreign.Value}}"}""";

        var added = await AddAsync(scope, row).ConfigureAwait(true);

        (await CheckAsync(scope, before, foreign).ConfigureAwait(true)).Should()
            .Equal($"Security event {added.Id} of the suite's user names tenant {foreign.Value}, which is not one of the suite's.");
    }

    // A tenant the factory handed out to another test is known, so inside data it names that tenant.
    [Fact]
    public async Task NewRowOfTheUser_IssuedTenantInsideData_Fails()
    {
        using var scope = await DatabaseAsync().ConfigureAwait(true);
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        var issued = factory.NewTenant();
        var before = await SecurityEventRows.ReadAsync(scope.Context, _ct).ConfigureAwait(true);
        var row = Row(_actor, null);
        row.Data = $$"""{"target": "{{issued.Value}}"}""";

        var added = await AddAsync(scope, row).ConfigureAwait(true);

        (await CheckAsync(scope, before, [.. factory.IssuedTenants]).ConfigureAwait(true)).Should()
            .Equal($"Security event {added.Id} of the suite's user names tenant {issued.Value}, which is not one of the suite's.");
    }

    // A UUID inside data that is no tenant the suite knows, such as a message id, names no tenant (#1354 F1).
    [Fact]
    public async Task NewRowOfTheUser_UnknownUuidInsideData_Passes()
    {
        using var scope = await DatabaseAsync().ConfigureAwait(true);
        var before = await SecurityEventRows.ReadAsync(scope.Context, _ct).ConfigureAwait(true);
        var row = Row(_actor, null);
        row.Data = $$"""{"messageId": "{{Guid.CreateVersion7()}}"}""";

        await AddAsync(scope, row).ConfigureAwait(true);

        (await CheckAsync(scope, before).ConfigureAwait(true)).Should().BeEmpty();
    }

    // The suite's user adds rows in each of its tenants and in none; another actor adds rows in another tenant and in none.
    [Fact]
    public async Task AppendedRowsOfTheSuitesTenants_Pass()
    {
        using var scope = await DatabaseAsync().ConfigureAwait(true);
        await AddAsync(scope, Row(_actor, _own), Row("system:audit-sealer", null)).ConfigureAwait(true);
        var before = await SecurityEventRows.ReadAsync(scope.Context, _ct).ConfigureAwait(true);

        await AddAsync(scope, Row(_actor, _own), Row(_actor, _other), Row(_actor, null)).ConfigureAwait(true);
        await AddAsync(scope, Row("system:audit-sealer", null), Row(SecurityEventRows.Actor(UserId.New()), TenantId.New())).ConfigureAwait(true);

        (await CheckAsync(scope, before).ConfigureAwait(true)).Should().BeEmpty();
    }

    private static SecurityEventRow Row(string actor, TenantId? tenant) => new()
    {
        Id = Guid.CreateVersion7(),
        OccurredAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
        Type = "authz.denied",
        Severity = "Warning",
        Tenant = tenant?.Value,
        Actor = actor,
        Outcome = "Denied",
    };

    // Stores the rows and returns the first.
    private async Task<SecurityEventRow> AddAsync(Scope scope, params SecurityEventRow[] rows)
    {
        scope.Context.SecurityEvents.AddRange(rows);
        await scope.Context.SaveChangesAsync(_ct).ConfigureAwait(true);
        return rows[0];
    }

    // issued stands for the tenants the factory handed out, besides the suite's two.
    private async Task<IReadOnlyList<string>> CheckAsync(Scope scope, IReadOnlyList<SecurityEventRow> before, params TenantId[] issued)
    {
        var after = await SecurityEventRows.ReadAsync(scope.Context, _ct).ConfigureAwait(true);
        return SecurityEventRows.Check(before, after, _actor, _own, _other, issued);
    }

    private async Task<Scope> DatabaseAsync()
    {
        var scope = new Scope(await postgres.CreateDatabaseAsync($"security_events_{Guid.CreateVersion7():N}").ConfigureAwait(true));
        await scope.Context.Database.EnsureCreatedAsync(_ct).ConfigureAwait(true);
        return scope;
    }

    private sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;

        public Scope(string connectionString)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:events", connectionString)]);
            builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
            builder.Services.AddSingleton(new TestClock().TimeProvider);
            builder.AddYafPostgres<EventContext>("events");
            _services = builder.Services.BuildServiceProvider();
            Context = new EventContext(
                _services.GetRequiredService<DbContextOptions<EventContext>>(), _services.GetRequiredService<IYafDbContextServices>());
        }

        public EventContext Context { get; }

        public void Dispose()
        {
            Context.Dispose();
            _services.Dispose();
        }
    }

    // A context that opts in to the security events table and has no other.
    private sealed class EventContext(DbContextOptions<EventContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), ISecurityEventsDbContext
    {
        public DbSet<SecurityEventRow> SecurityEvents => Set<SecurityEventRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
