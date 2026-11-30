using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Repositories;

// Adding needs no store: Npgsql over a connection string that is never opened, and nothing is queried. The reads and updates run on
// PostgreSQL (Persistence.EfCore.PostgreSql.Tests).
public sealed class AggregateRepositoryTests : IDisposable
{
    private readonly CountingSaves _saves = new();
    private readonly Note _note = Note.Create(NoteId.New(), "first");
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;
    private readonly NoteContext _context;
    private readonly IAggregateTracker _tracker;

    public AggregateRepositoryTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafApplication(_ => { });
        services.AddYafDbContext<NoteContext>(options => options.UseNpgsql("Host=localhost;Database=unused").AddInterceptors(_saves));
        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
        _context = new NoteContext(
            _scope.ServiceProvider.GetRequiredService<DbContextOptions<NoteContext>>(),
            _scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        _tracker = _scope.ServiceProvider.GetRequiredService<IAggregateTracker>();
    }

    [Fact]
    public async Task AddAsync_TracksTheAggregate()
    {
        await new NoteRepository(_context, _tracker).AddAsync(_note, TestContext.Current.CancellationToken);

        _tracker.Tracked.Should().ContainSingle().Which.Should().BeSameAs(_note);
    }

    [Fact]
    public async Task AddAsync_AttachesWithoutSaving()
    {
        await new NoteRepository(_context, _tracker).AddAsync(_note, TestContext.Current.CancellationToken);

        var snapshot = new NoteData();
        _note.Snapshot(snapshot);
        var entry = _context.ChangeTracker.Entries<NoteData>().Should().ContainSingle().Subject;
        entry.State.Should().Be(EntityState.Added);
        entry.Entity.Should().BeEquivalentTo(snapshot);
        _saves.Count.Should().Be(0);
    }

    public void Dispose()
    {
        _context.Dispose();
        _scope.Dispose();
        _provider.Dispose();
    }

    private sealed class NoteRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Note, NoteId, NoteData, Note.IMemento>(db, tracker)
    {
        protected override IQueryable<NoteData> WithChildren(IQueryable<NoteData> source) => source;
    }

    private sealed class NoteContext(DbContextOptions<NoteContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<NoteData>().Property(note => note.Body).HasMaxLength(200);
            modelBuilder.ApplyYafModel(this);
        }
    }

    // Counts the saves the context starts, synchronous or not.
    private sealed class CountingSaves : SaveChangesInterceptor
    {
        public int Count { get; private set; }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) => Counted(result);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(Counted(result));

        private InterceptionResult<int> Counted(InterceptionResult<int> result)
        {
            Count++;
            return result;
        }
    }
}
