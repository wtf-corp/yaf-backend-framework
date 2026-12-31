using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Application.Idempotency;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Infrastructure.Idempotency;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Idempotency;

// 05 §2 and §4, 04 §6 and plan 0038 "Schema and migration plan": a context that implements IIdempotencyDbContext gets yaf_idempotency,
// tenant-owned; AddYafIdempotency registers the store and the options. Npgsql over a connection string that is never opened, and
// interceptors that stand in for the connection, the transaction and the save: no test reaches a database. The claim on PostgreSQL is T14's.
public sealed class IdempotencyModelTests : IDisposable
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private readonly FakeTransaction _transaction = new();
    private readonly ServiceProvider _provider;
    private readonly IdempotencyContext _context;

    public IdempotencyModelTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _tenant));
        services.AddSingleton(_clock.TimeProvider);
        services.AddYafDbContext<IdempotencyContext>(options => options.UseNpgsql("Host=localhost;Database=unused")
            .AddInterceptors(new NoConnection(), new NoTransaction(_transaction), new SuppressSave()));
        _provider = services.BuildServiceProvider();
        _context = new IdempotencyContext(
            _provider.GetRequiredService<DbContextOptions<IdempotencyContext>>(), _provider.GetRequiredService<IYafDbContextServices>());
    }

    private ITable Table => _context.Model.GetRelationalModel().FindTable("yaf_idempotency", schema: null)!;

    public void Dispose()
    {
        _context.Dispose();
        _provider.Dispose();
        _transaction.Dispose();
    }

    [Fact]
    public void Table_HasTheColumnsAndKeyOfTheSchema()
    {
        Table.Columns.Select(column => (column.Name, column.StoreType, column.IsNullable)).Should().BeEquivalentTo(
        [
            ("tenant_id", "uuid", false), ("key", "character varying(128)", false), ("request_name", "character varying(200)", false),
            ("payload_hash", "bytea", false), ("result", "bytea", true), ("classification", "character varying(40)", false),
            ("protected_key_id", "character varying(100)", true), ("created_at", "timestamp with time zone", false),
            ("expires_at", "timestamp with time zone", false),
        ]);
        Table.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("tenant_id", "key");
        var index = Table.Indexes.Should().ContainSingle().Subject;
        index.Columns.Select(column => column.Name).Should().Equal("expires_at");
        index.IsUnique.Should().BeFalse();
    }

    [Fact]
    public async Task Row_IsTenantOwned()
    {
        var row = new IdempotencyRow { Key = "k-1", RequestName = "CreateCourse", PayloadHash = new byte[] { 1 }, Classification = "Public" };

        _context.Add(row);
        await _context.SaveChangesAsync(_ct);
        var sql = _context.Set<IdempotencyRow>().ToQueryString();

        row.Should().BeAssignableTo<ITenantOwnedMemento>();
        row.TenantId.Should().Be(_tenant.Value);
        sql.Should().MatchRegex($@"@ef_filter__CurrentTenantId\w*='{_tenant.Value}'")
            .And.MatchRegex(@"WHERE .*\.tenant_id = @ef_filter__CurrentTenantId");
    }

    [Fact]
    public async Task Store_SetsTheExpiryFromTheRetention()
    {
        var store = new EfIdempotencyStore(
            _context, new FakeStatements(), _clock.TimeProvider, Options.Create(new IdempotencyOptions { Retention = TimeSpan.FromHours(2) }));
        _context.UnitOfWorkTransaction = await _context.Database.BeginTransactionAsync(_ct);

        await store.StoreAsync(_tenant, "k-1", "CreateCourse", new byte[] { 1, 2 }, new StoredIdempotencyResult(new byte[] { 3 }, "Public", null), _ct);

        var entry = _context.ChangeTracker.Entries<IdempotencyRow>().Should().ContainSingle().Subject;
        entry.State.Should().Be(EntityState.Added);
        entry.Entity.Should().BeEquivalentTo(new
        {
            TenantId = _tenant.Value, Key = "k-1", RequestName = "CreateCourse", Classification = "Public", ProtectedKeyId = (string?)null,
            CreatedAt = _clock.Now, ExpiresAt = _clock.Now.AddHours(2),
        });
        entry.Entity.PayloadHash.ToArray().Should().Equal(1, 2);
        entry.Entity.Result!.Value.ToArray().Should().Equal(3);
    }

    [Fact]
    public async Task Store_OfAResultWithoutAValue_StoresNull()
    {
        var store = new EfIdempotencyStore(_context, new FakeStatements(), _clock.TimeProvider, Options.Create(new IdempotencyOptions()));
        _context.UnitOfWorkTransaction = await _context.Database.BeginTransactionAsync(_ct);

        await store.StoreAsync(_tenant, "k-1", "CancelCourse", new byte[] { 1 }, new StoredIdempotencyResult(null, "Public", null), _ct);

        _context.ChangeTracker.Entries<IdempotencyRow>().Should().ContainSingle().Which.Entity.Result.Should().BeNull();
    }

    [Fact]
    public async Task ClaimAsync_OutsideAUnitOfWork_Throws()
    {
        var store = new EfIdempotencyStore(_context, new FakeStatements(), _clock.TimeProvider, Options.Create(new IdempotencyOptions()));

        var act = () => store.ClaimAsync(_tenant, "k-1", "CreateCourse", new byte[] { 1 }, _ct).AsTask();

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"No unit of work*{nameof(IdempotencyContext)}*");
    }

    [Fact]
    public async Task StoreAsync_OutsideAUnitOfWork_Throws()
    {
        var store = new EfIdempotencyStore(_context, new FakeStatements(), _clock.TimeProvider, Options.Create(new IdempotencyOptions()));

        var act = () => store.StoreAsync(
            _tenant, "k-1", "CreateCourse", new byte[] { 1 }, new StoredIdempotencyResult(null, "Public", null), _ct).AsTask();

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"No unit of work*{nameof(IdempotencyContext)}*");
    }

    [Fact]
    public void AddYafIdempotency_ThrowsForAContextWithoutTheInterface()
    {
        var act = () => Register<PlainContext>();

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(PlainContext)}*{nameof(IIdempotencyDbContext)}*");
    }

    [Fact]
    public void AddYafIdempotency_RegistersTheStoreAndTheOptions()
    {
        var services = Register<IdempotencyContext>();

        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IIdempotencyStore))
            .Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
        services.Select(descriptor => descriptor.ImplementationInstance).OfType<YafOptionsSection>().Should()
            .Contain(new YafOptionsSection(typeof(IdempotencyOptions), "Idempotency", Reloadable: false));
    }

    [Fact]
    public void AddYafIdempotency_IsIdempotent()
    {
        var services = Register<IdempotencyContext>();
        var count = services.Count;

        services.AddYafIdempotency<IdempotencyContext>();

        services.Should().HaveCount(count).And.ContainSingle(descriptor => descriptor.ServiceType == typeof(IIdempotencyStore));
    }

    [Fact]
    public void AddYafIdempotency_ContextThatIsNotTheUnitOfWorks_Throws()
    {
        var services = new ServiceCollection();
        services.AddYafDbContext<IdempotencyContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        services.AddYafDbContext<SecondContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));

        var act = () => services.AddYafIdempotency<SecondContext>();

        act.Should().Throw<InvalidOperationException>().WithMessage(
            $"*{typeof(SecondContext).FullName}*not the unit-of-work context*{typeof(IdempotencyContext).FullName}*");
    }

    [Fact]
    public void AddYafIdempotency_BeforeAnyContext_Throws()
    {
        var act = () => new ServiceCollection().AddYafIdempotency<IdempotencyContext>();

        act.Should().Throw<InvalidOperationException>().WithMessage($"*no unit-of-work context*{typeof(IdempotencyContext).FullName}*");
    }

    [Fact]
    public async Task IdempotencyStatementsCheck_WithoutStatements_Fails()
    {
        using var provider = Register<IdempotencyContext>().BuildServiceProvider();

        var result = await StatementsCheck(provider).RunAsync(_ct);

        result.IsSuccess.Should().BeFalse();
        result.Message.Should().Contain(nameof(IIdempotencyStatements)).And.Contain(typeof(IdempotencyContext).FullName);
    }

    [Fact]
    public async Task IdempotencyStatementsCheck_WithStatements_Passes()
    {
        var services = Register<IdempotencyContext>();
        services.AddScoped<IIdempotencyStatements, FakeStatements>();
        using var provider = services.BuildServiceProvider();

        var result = await StatementsCheck(provider).RunAsync(_ct);

        result.IsSuccess.Should().BeTrue();
    }

    private static IServiceCollection Register<TContext>()
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        services.AddYafDbContext<TContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        return services.AddYafIdempotency<TContext>();
    }

    private static IStartupCheck StatementsCheck(ServiceProvider provider)
        => provider.GetServices<IStartupCheck>().Single(check => check.Name == "idempotency-statements");

    private sealed class FakeStatements : IIdempotencyStatements
    {
        public Task<bool> TryLockAsync(TenantId tenant, string key, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class SuppressSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(0));
    }

    private sealed class NoConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(InterceptionResult.Suppress());
    }

    private sealed class NoTransaction(FakeTransaction transaction) : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            transaction.Owner = connection;
            return ValueTask.FromResult(InterceptionResult<DbTransaction>.SuppressWithResult(transaction));
        }
    }

    private sealed class FakeTransaction : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

        // EF Core refuses a transaction of another connection than the context's.
        public DbConnection? Owner { get; set; }

        protected override DbConnection? DbConnection => Owner;

        public override void Commit()
        {
        }

        public override void Rollback()
        {
        }
    }

    private sealed class IdempotencyContext(DbContextOptions<IdempotencyContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IIdempotencyDbContext
    {
        public DbSet<IdempotencyRow> IdempotencyKeys => Set<IdempotencyRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    // Only registered, never created.
    private abstract class SecondContext(DbContextOptions<SecondContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IIdempotencyDbContext
    {
        public DbSet<IdempotencyRow> IdempotencyKeys => Set<IdempotencyRow>();
    }

    // Only registered, never created.
    private abstract class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services) : YafDbContext(options, services);
}
