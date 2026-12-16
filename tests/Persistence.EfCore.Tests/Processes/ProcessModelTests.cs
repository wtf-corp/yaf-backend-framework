using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Processes;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Processes;

// 05 §2, 04 §9 and plan 0032 "Schema and migration plan": a context that implements IProcessDbContext gets yaf_process_state, tenant-owned;
// one that does not, does not. Npgsql over a connection string that is never opened, and an interceptor that suppresses the save: no test
// reaches a database.
public sealed class ProcessModelTests : IDisposable
{
    private readonly TenantId _tenant = TenantId.New();

    private readonly ServiceProvider _provider;

    private readonly ProcessContext _context;

    public ProcessModelTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _tenant));
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafDbContext<ProcessContext>(Configure);
        services.AddYafDbContext<PlainContext>(Configure);
        _provider = services.BuildServiceProvider();
        _context = new ProcessContext(
            _provider.GetRequiredService<DbContextOptions<ProcessContext>>(), _provider.GetRequiredService<IYafDbContextServices>());
    }

    private ITable Table => _context.Model.GetRelationalModel().FindTable("yaf_process_state", schema: null)!;

    public void Dispose()
    {
        _context.Dispose();
        _provider.Dispose();
    }

    [Fact]
    public void ContextWithTheInterface_MapsTheTable()
    {
        Table.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "id", "tenant_id", "process_type", "correlation_key", "data", "status", "version", "created_at", "updated_at");
        Table.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("id");
        Table.Columns.Should().AllSatisfy(column => column.IsNullable.Should().BeFalse());
        Table.FindColumn("data")!.StoreType.Should().Be("jsonb");
    }

    [Fact]
    public void ContextWithoutIt_DoesNot()
    {
        using var context = new PlainContext(
            _provider.GetRequiredService<DbContextOptions<PlainContext>>(), _provider.GetRequiredService<IYafDbContextServices>());

        context.Model.FindEntityType(typeof(ProcessStateRow)).Should().BeNull();
    }

    [Fact]
    public void TypeAndKey_AreUniquePerTenant()
    {
        var index = Table.Indexes.Should().ContainSingle().Subject;

        index.IsUnique.Should().BeTrue();
        index.Filter.Should().BeNull();
        index.Columns.Select(column => column.Name).Should().Equal("tenant_id", "process_type", "correlation_key");
    }

    [Fact]
    public async Task Row_IsTenantOwned()
    {
        var row = new ProcessStateRow { Id = Guid.CreateVersion7(), ProcessType = "process:test", CorrelationKey = "1" };

        _context.Add(row);
        await _context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var sql = _context.Set<ProcessStateRow>().ToQueryString();

        row.Should().BeAssignableTo<ITenantOwnedMemento>();
        row.TenantId.Should().Be(_tenant.Value);
        sql.Should().MatchRegex($@"@ef_filter__CurrentTenantId\w*='{_tenant.Value}'")
            .And.MatchRegex(@"WHERE .*\.tenant_id = @ef_filter__CurrentTenantId");
    }

    [Fact]
    public void EveryString_HasALength()
    {
        var lengths = _context.Model.FindEntityType(typeof(ProcessStateRow))!.GetProperties()
            .Where(property => property.ClrType == typeof(string))
            .ToDictionary(property => property.Name, property => property.GetMaxLength());

        lengths.Should().BeEquivalentTo(new Dictionary<string, int?>
        {
            [nameof(ProcessStateRow.ProcessType)] = 200,
            [nameof(ProcessStateRow.CorrelationKey)] = 200,
            [nameof(ProcessStateRow.Data)] = 1_048_576,
            [nameof(ProcessStateRow.Status)] = 16,
        });
    }

    private static void Configure(DbContextOptionsBuilder options)
        => options.UseNpgsql("Host=localhost;Database=unused").AddInterceptors(new SuppressSave());

    private sealed class SuppressSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(0));
    }

    private sealed class ProcessContext(DbContextOptions<ProcessContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IProcessDbContext
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
