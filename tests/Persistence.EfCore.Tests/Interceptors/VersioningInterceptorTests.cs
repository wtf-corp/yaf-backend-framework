using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Interceptors;

// Npgsql over a connection string that is never opened, and a last interceptor that suppresses the save: the YAF interceptors run, no
// command reaches a database, and the test reads the change tracker. One version per transaction needs a transaction: T52 proves it on
// PostgreSQL.
public sealed class VersioningInterceptorTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    private readonly TestClock _clock = new();

    [Fact]
    public async Task Add_WritesAVersion()
    {
        using var provider = Build();
        using var scope = provider.CreateScope();
        using var context = Context(scope);
        var note = new NoteData { Id = Guid.CreateVersion7(), Body = "first" };

        context.Add(note);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        note.Version.Should().NotBe(Guid.Empty);
        note.Version.Version.Should().Be(7);
    }

    [Fact]
    public async Task Update_WritesANewVersionAndKeepsTheOriginal()
    {
        var tenant = TenantId.New();
        using var provider = Build(tenant);
        using var scope = provider.CreateScope();
        using var context = Context(scope);
        var original = Guid.CreateVersion7();
        var note = new NoteData { Id = Guid.CreateVersion7(), TenantId = tenant.Value, Version = original, Body = "first" };
        context.Attach(note);

        note.Body = "second";
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var version = context.Entry(note).Property(data => data.Version);
        version.CurrentValue.Should().NotBe(original);
        version.CurrentValue.Version.Should().Be(7);
        version.OriginalValue.Should().Be(original);
    }

    [Fact]
    public void Version_IsAConcurrencyToken()
    {
        using var provider = Build();
        using var scope = provider.CreateScope();
        using var context = Context(scope);

        var version = context.Model.FindEntityType(typeof(NoteData))!.FindProperty(nameof(AggregateData.Version))!;

        version.IsConcurrencyToken.Should().BeTrue();
    }

    private static NoteContext Context(IServiceScope scope) => new(
        scope.ServiceProvider.GetRequiredService<DbContextOptions<NoteContext>>(),
        scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

    private ServiceProvider Build(TenantId? tenant = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), tenant ?? TenantId.New()));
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

    private sealed class NoteData : AggregateData
    {
        public string Body { get; set; } = string.Empty;
    }

    private sealed class NoteContext(DbContextOptions<NoteContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<NoteData>().Property(note => note.Body).HasMaxLength(200);
            modelBuilder.ApplyYafModel(this);
        }
    }
}
