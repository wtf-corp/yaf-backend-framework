using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Context;

// EF Core builds the model of its migration history table with the context's conventions, YAF's model check among them
// (specs/0013-thin-slice/research.md §13). Npgsql over a connection string that is never opened builds the models: no test reaches a database.
public sealed class MigrationHistoryModelTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    private readonly TestClock _clock = new();

    private readonly FakeExecutionContext _accessor = FakeExecutionContext.ForUser(UserId.New(), TenantId.New());

    [Fact]
    public void GetCreateIfNotExistsScript_ContextWithYafModel_NamesTheHistoryTable()
    {
        using var provider = Build<WithYafModelContext>();
        using var context = new WithYafModelContext(Options<WithYafModelContext>(provider), Services(provider));

        var script = context.GetService<IHistoryRepository>().GetCreateIfNotExistsScript();

        script.Should().Contain("__EFMigrationsHistory");
    }

    [Fact]
    public void Model_NoEntityTypeWithoutApplyYafModel_Throws()
    {
        using var provider = Build<NoEntityTypeContext>();
        using var context = new NoEntityTypeContext(Options<NoEntityTypeContext>(provider), Services(provider));

        var act = () => context.Model;

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(YafModelBuilderExtensions.ApplyYafModel)}*");
    }

    [Fact]
    public void Model_HistoryRowBesideAnEntityWithoutApplyYafModel_Throws()
    {
        using var provider = Build<HistoryRowBesideAnEntityContext>();
        using var context = new HistoryRowBesideAnEntityContext(Options<HistoryRowBesideAnEntityContext>(provider), Services(provider));

        var act = () => context.Add(new NoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(YafModelBuilderExtensions.ApplyYafModel)}*");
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

    private sealed class NoteData
    {
        public Guid Id { get; set; }

        public string Body { get; set; } = string.Empty;
    }

    private sealed class WithYafModelContext(DbContextOptions<WithYafModelContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class NoEntityTypeContext(DbContextOptions<NoEntityTypeContext> options, IYafDbContextServices services)
        : YafDbContext(options, services);

    private sealed class HistoryRowBesideAnEntityContext(DbContextOptions<HistoryRowBesideAnEntityContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<HistoryRow>().HasKey(row => row.MigrationId);
            modelBuilder.Entity<HistoryRow>().Property(row => row.ProductVersion);
            modelBuilder.Entity<NoteData>().Property(note => note.Body).HasMaxLength(200);
        }
    }
}
