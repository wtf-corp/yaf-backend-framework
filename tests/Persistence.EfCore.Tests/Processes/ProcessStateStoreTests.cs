using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Processes;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Processes;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Processes;

// 04 §9 and plan 0032, T50: the store asks the provider's IProcessStateLocks, here a fake, for the insert and the locked read, and saves
// through the change tracker. Interceptors stand in for the connection and the transaction: no test reaches a database. What the statements
// do on PostgreSQL is T51's.
public sealed class ProcessStateStoreTests : IDisposable
{
    private const string Type = "process:tests.order";
    private const string Key = "order-0001";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private readonly FakeLocks _locks = new();
    private readonly FakeTransaction _transaction = new();
    private readonly ServiceProvider _provider;
    private readonly ProcessContext _context;
    private readonly EfProcessStateStore _store;

    public ProcessStateStoreTests()
    {
        _provider = Services(FakeExecutionContext.ForUser(UserId.New(), _tenant)).BuildServiceProvider();
        _context = Context(_provider);
        _store = new EfProcessStateStore(_context, _locks, _clock.TimeProvider);
    }

    public void Dispose()
    {
        _context.Dispose();
        _provider.Dispose();
        _transaction.Dispose();
    }

    [Fact]
    public async Task OutsideAUnitOfWork_EveryCallThrows()
    {
        // A transaction that is not the unit of work's, such as a query's.
        await _context.Database.BeginTransactionAsync(_ct);

        var load = () => _store.LoadForUpdateAsync(Type, Key, _ct).AsTask();
        var create = () => _store.CreateForUpdateAsync(Type, Key, _ct).AsTask();
        var save = () => _store.Save(new StoredProcess(Type, Key, "{}", StoredProcess.Active, 0));

        (await load.Should().ThrowAsync<InvalidOperationException>()).WithMessage("No unit of work is active*");
        (await create.Should().ThrowAsync<InvalidOperationException>()).WithMessage("No unit of work is active*");
        save.Should().Throw<InvalidOperationException>().WithMessage("No unit of work is active*");
        _locks.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Load_AsksTheProvidersLockForTheRow()
    {
        _locks.Add(Row(version: 3));
        await BeginAsync();

        var process = await _store.LoadForUpdateAsync(Type, Key, _ct);

        process.Should().Be(new StoredProcess(Type, Key, """{"Step": "new"}""", StoredProcess.Active, 3));
        _locks.Calls.Should().Equal($"lock {_tenant.Value} {Type} {Key}");
        _context.ChangeTracker.Entries<ProcessStateRow>().Should().ContainSingle().Which.State.Should().Be(EntityState.Unchanged);
    }

    [Fact]
    public async Task Load_WithoutARow_ReturnsNull()
    {
        await BeginAsync();

        (await _store.LoadForUpdateAsync(Type, Key, _ct)).Should().BeNull();
    }

    [Fact]
    public async Task Load_InALaterUnitOfWork_ReadsWhatAnotherCommitted()
    {
        var row = Row(version: 3);
        _locks.Add(row);
        var first = await BeginAsync();
        await _store.LoadForUpdateAsync(Type, Key, _ct);
        await first.CommitAsync(_ct);
        row.Version = 4; // another unit of work saved the same row
        await BeginAsync();

        (await _store.LoadForUpdateAsync(Type, Key, _ct))!.Version.Should().Be(4);
    }

    [Fact]
    public async Task Load_AfterASaveInTheUnitOfWork_ReadsTheSavedState()
    {
        _locks.Add(Row(version: 3));
        await BeginAsync();
        var process = await _store.LoadForUpdateAsync(Type, Key, _ct);
        _store.Save(process! with { Data = """{"Step":"paid"}""" });

        var again = await _store.LoadForUpdateAsync(Type, Key, _ct);

        again.Should().Be(new StoredProcess(Type, Key, """{"Step":"paid"}""", StoredProcess.Active, 4));
    }

    [Fact]
    public async Task Create_AsksTheProviderToInsertWithoutConflictThenLock()
    {
        await BeginAsync();

        var (process, created) = await _store.CreateForUpdateAsync(Type, Key, _ct);

        created.Should().BeTrue();
        process.Should().Be(new StoredProcess(Type, Key, "{}", StoredProcess.Active, 0));
        _locks.Calls.Should().Equal($"insert {_tenant.Value} {Type} {Key}", $"lock {_tenant.Value} {Type} {Key}");
        _locks.Stored.Should().BeEquivalentTo(new { CreatedAt = _clock.Now, UpdatedAt = _clock.Now }).And.Match<ProcessStateRow>(row => row.Id != Guid.Empty);
    }

    [Fact]
    public async Task Create_WhenTheRowExists_ReturnsItAsNotCreated()
    {
        _locks.Add(Row(version: 3, StoredProcess.Completed));
        await BeginAsync();

        var (process, created) = await _store.CreateForUpdateAsync(Type, Key, _ct);

        created.Should().BeFalse();
        process.Should().Be(new StoredProcess(Type, Key, """{"Step": "new"}""", StoredProcess.Completed, 3));
    }

    [Fact]
    public async Task Create_WithAKeyOfTheColumnsLength_IsInserted()
    {
        await BeginAsync();

        (await _store.CreateForUpdateAsync(Type, new string('k', 200), _ct)).Created.Should().BeTrue();
    }

    [Fact]
    public async Task Create_WithALongerKey_ThrowsNamingTheLengthsAndNotTheKey()
    {
        await BeginAsync();
        var key = new string('k', 201);

        var act = () => _store.CreateForUpdateAsync(Type, key, _ct).AsTask();

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("201").And.Contain("200").And.NotContain(key);
        _locks.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutATenant_LoadReadsNothingAndCreateThrows()
    {
        using var provider = Services(FakeExecutionContext.ForUser(UserId.New(), _tenant).WithoutTenant()).BuildServiceProvider();
        using var context = Context(provider);
        context.UnitOfWorkTransaction = await context.Database.BeginTransactionAsync(_ct);
        var store = new EfProcessStateStore(context, _locks, _clock.TimeProvider);

        var loaded = await store.LoadForUpdateAsync(Type, Key, _ct);
        var create = () => store.CreateForUpdateAsync(Type, Key, _ct).AsTask();

        loaded.Should().BeNull();
        (await create.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*no tenant*");
        _locks.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Save_RaisesTheVersion()
    {
        _locks.Add(Row(version: 3));
        await BeginAsync();
        var process = await _store.LoadForUpdateAsync(Type, Key, _ct);
        _clock.Advance(TimeSpan.FromMinutes(1));

        _store.Save(process! with { Data = """{"Step":"paid"}""", Status = StoredProcess.Completed });

        var entry = _context.ChangeTracker.Entries<ProcessStateRow>().Should().ContainSingle().Subject;
        entry.State.Should().Be(EntityState.Modified);
        entry.Entity.Should().BeEquivalentTo(new
        {
            TenantId = _tenant.Value, Data = """{"Step":"paid"}""", Status = StoredProcess.Completed, Version = 4, UpdatedAt = _clock.Now,
        });
    }

    [Fact]
    public async Task Save_OfAProcessThisUnitOfWorkDidNotLoad_Throws()
    {
        _locks.Add(Row(version: 3));
        var first = await BeginAsync();
        var process = await _store.LoadForUpdateAsync(Type, Key, _ct);
        await first.CommitAsync(_ct);
        await BeginAsync();

        var act = () => _store.Save(process!);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{Type}*").Which.Message.Should().NotContain(Key);
    }

    [Fact]
    public void UseProcessState_OnAContextWithoutTheInterface_Throws()
    {
        var act = () => Register<PlainContext, PlainContext>();

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(PlainContext)}*{nameof(IProcessDbContext)}*");
    }

    [Fact]
    public void UseProcessState_OnAContextThatIsNotTheUnitOfWorks_Throws()
    {
        var act = () => Register<PlainContext, ProcessContext>();

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(ProcessContext)}*not the unit-of-work context*{nameof(PlainContext)}*");
    }

    [Fact]
    public void UseProcessState_CalledTwice_RegistersTheStoreOnce()
    {
        var services = Register<ProcessContext, ProcessContext>();

        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IProcessStateStore))
            .Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
    }

    [Fact]
    public async Task UseProcessState_WithoutTheProvidersLocks_FailsTheStartNamingThem()
    {
        using var provider = Register<ProcessContext, ProcessContext>().BuildServiceProvider();
        var check = provider.GetServices<IStartupCheck>().Single(check => check.Name == "process-state-locks");

        var result = await check.RunAsync(_ct);

        result.IsSuccess.Should().BeFalse();
        result.Message.Should().Contain(nameof(IProcessStateLocks));
    }

    private static IServiceCollection Register<TUnitOfWork, TContext>()
        where TUnitOfWork : YafDbContext
        where TContext : YafDbContext
    {
        var builder = new ServicesOnlyBuilder();
        builder.Services.AddYafDbContext<TUnitOfWork>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        builder.AddYafJobs(jobs => jobs.UseProcessState<TContext>().UseProcessState<TContext>());
        return builder.Services;
    }

    private static ProcessContext Context(ServiceProvider provider) => new(
        provider.GetRequiredService<DbContextOptions<ProcessContext>>(), provider.GetRequiredService<IYafDbContextServices>());

    private ServiceCollection Services(FakeExecutionContext context)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(context);
        services.AddSingleton(_clock.TimeProvider);
        services.AddYafDbContext<ProcessContext>(options =>
            options.UseNpgsql("Host=localhost;Database=unused").AddInterceptors(new NoConnection(), new NoTransaction(_transaction)));
        return services;
    }

    // Opens the transaction as EfUnitOfWork does.
    private async Task<IDbContextTransaction> BeginAsync()
        => _context.UnitOfWorkTransaction = await _context.Database.BeginTransactionAsync(_ct).ConfigureAwait(false);

    private ProcessStateRow Row(int version, string status = StoredProcess.Active) => new()
    {
        Id = Guid.CreateVersion7(), TenantId = _tenant.Value, ProcessType = Type, CorrelationKey = Key, Data = """{"Step": "new"}""",
        Status = status, Version = version, CreatedAt = _clock.Now, UpdatedAt = _clock.Now,
    };

    // One stored row; a read gives a copy, as a database does.
    private sealed class FakeLocks : IProcessStateLocks
    {
        public List<string> Calls { get; } = [];

        public ProcessStateRow? Stored { get; private set; }

        public void Add(ProcessStateRow row) => Stored = row;

        public Task<bool> TryInsertAsync(ProcessStateRow row, CancellationToken ct)
        {
            Calls.Add($"insert {row.TenantId} {row.ProcessType} {row.CorrelationKey}");
            var inserted = Stored is null;
            Stored ??= row;
            return Task.FromResult(inserted);
        }

        public Task<ProcessStateRow?> LockAsync(TenantId tenant, string type, string key, CancellationToken ct)
        {
            Calls.Add($"lock {tenant.Value} {type} {key}");
            return Task.FromResult(Stored is not { } row ? null : new ProcessStateRow
            {
                Id = row.Id, TenantId = row.TenantId, ProcessType = row.ProcessType, CorrelationKey = row.CorrelationKey, Data = row.Data,
                Status = row.Status, Version = row.Version, CreatedAt = row.CreatedAt, UpdatedAt = row.UpdatedAt,
            });
        }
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
            DbConnection connection,
            TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result,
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

    private sealed class ProcessContext(DbContextOptions<ProcessContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IProcessDbContext
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    // Only registered, never created.
    private abstract class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services) : YafDbContext(options, services);

    // AddYafJobs uses the services only.
    private sealed class ServicesOnlyBuilder : IHostApplicationBuilder
    {
        public IServiceCollection Services { get; } = new ServiceCollection();

        public IDictionary<object, object> Properties => throw new NotSupportedException();

        public IConfigurationManager Configuration => throw new NotSupportedException();

        public IHostEnvironment Environment => throw new NotSupportedException();

        public ILoggingBuilder Logging => throw new NotSupportedException();

        public IMetricsBuilder Metrics => throw new NotSupportedException();

        public void ConfigureContainer<TContainerBuilder>(
            IServiceProviderFactory<TContainerBuilder> factory, Action<TContainerBuilder>? configure = null)
            where TContainerBuilder : notnull => throw new NotSupportedException();
    }
}
