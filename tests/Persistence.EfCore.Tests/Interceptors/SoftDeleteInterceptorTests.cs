using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Interceptors;

// Npgsql over a connection string that is never opened, and a last interceptor that suppresses the save: the YAF interceptors run, no
// command reaches a database, and the test reads the tracked entry.
public sealed class SoftDeleteInterceptorTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    private readonly TestClock _clock = new();

    [Fact]
    public async Task Remove_SoftDeletable_BecomesAnUpdateWithDeletedAtAndBy()
    {
        var user = UserId.New();
        var tenant = TenantId.New();
        using var provider = Build(FakeExecutionContext.ForUser(user, tenant));
        using var scope = provider.CreateScope();
        using var context = Context(scope);
        var note = new NoteData { Id = Guid.NewGuid(), TenantId = tenant.Value, Body = "first" };
        context.Attach(note);

        context.Remove(note);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var entry = context.Entry(note);
        entry.State.Should().Be(EntityState.Modified);
        entry.Property(item => item.Body).IsModified.Should().BeFalse();
        note.DeletedAt.Should().Be(_clock.Now);
        note.DeletedBy.Should().Be(user.Value);
    }

    [Fact]
    public void Remove_OtherRow_StaysADelete()
    {
        var tenant = TenantId.New();
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), tenant));
        using var scope = provider.CreateScope();
        using var context = Context(scope);
        var tag = new TagData { Id = Guid.NewGuid(), TenantId = tenant.Value, Name = "first" };
        context.Attach(tag);

        context.Remove(tag);
        context.SaveChanges();

        context.Entry(tag).State.Should().Be(EntityState.Deleted);
    }

    [Fact]
    public async Task DeletedBy_IsTheInitiatorWhenThereIsOne()
    {
        var initiator = UserId.New();
        var tenant = TenantId.New();
        using var provider = Build(FakeExecutionContext.ForSystem("job:purge-notes", tenant, initiator));
        using var scope = provider.CreateScope();
        using var context = Context(scope);
        var note = new NoteData { Id = Guid.NewGuid(), TenantId = tenant.Value, Body = "first" };
        context.Attach(note);

        context.Remove(note);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        note.DeletedBy.Should().Be(initiator.Value);
    }

    private static NoteContext Context(IServiceScope scope) => new(
        scope.ServiceProvider.GetRequiredService<DbContextOptions<NoteContext>>(),
        scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

    private ServiceProvider Build(IExecutionContextAccessor accessor)
    {
        var services = new ServiceCollection();
        services.AddSingleton(accessor);
        services.AddSingleton(_clock.TimeProvider);
        services.AddYafDbContext<NoteContext>(options => options.UseNpgsql(UnusedConnection).AddInterceptors(new SuppressSave()));
        return services.BuildServiceProvider();
    }

    private sealed class SuppressSave : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
            => InterceptionResult<int>.SuppressWithResult(0);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(0));
    }

    private sealed class NoteData : AggregateData, ISoftDeletableMemento
    {
        public string Body { get; set; } = string.Empty;

        public DateTimeOffset? DeletedAt { get; set; }

        public Guid? DeletedBy { get; set; }
    }

    private sealed class TagData : AggregateData
    {
        public string Name { get; set; } = string.Empty;
    }

    private sealed class NoteContext(DbContextOptions<NoteContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<NoteData>().Property(note => note.Body).HasMaxLength(200);
            modelBuilder.Entity<TagData>().Property(tag => tag.Name).HasMaxLength(200);
            modelBuilder.ApplyYafModel(this);
        }
    }
}
