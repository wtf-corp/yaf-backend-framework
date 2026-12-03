using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Design;

namespace Persistence.EfCore.Tests.Design;

// Npgsql over a connection string that is never opened, as a design-time factory has it: the model builds and ToQueryString translates a
// query, and no command reaches a database.
public sealed class DesignTimeTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    [Fact]
    public void AddYafDesignTimeContext_BuildsTheModelWithoutAContext()
    {
        using var provider = Build();
        using var scope = provider.CreateScope();

        using var context = Context(scope);

        context.Model.FindEntityType(typeof(NoteData)).Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<TimeProvider>().Should().BeSameAs(TimeProvider.System);
    }

    [Fact]
    public async Task Save_AtDesignTime_ThrowsMissingExecutionContext()
    {
        using var provider = Build();
        using var scope = provider.CreateScope();
        using var context = Context(scope);
        context.Add(new NoteData { Body = "note-0001" });

        var act = () => context.SaveChangesAsync(TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<MissingExecutionContextException>();
    }

    [Fact]
    public void Query_AtDesignTime_MatchesNoTenant()
    {
        using var provider = Build();
        using var scope = provider.CreateScope();
        using var context = Context(scope);

        var sql = context.Set<NoteData>().ToQueryString();

        sql.Should().MatchRegex(@"@ef_filter__IsCrossTenant\w*='False'")
            .And.MatchRegex(@"@ef_filter__AdditionalTenantIds\w*=\{\s*\}")
            .And.MatchRegex(@"WHERE .*n\.""TenantId"" = ANY")
            .And.NotContain("CurrentTenantId");
    }

    private static NoteContext Context(IServiceScope scope) => new(
        scope.ServiceProvider.GetRequiredService<DbContextOptions<NoteContext>>(),
        scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

    private static ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddYafDesignTimeContext();
        services.AddYafDbContext<NoteContext>(options => options.UseNpgsql(UnusedConnection));
        return services.BuildServiceProvider();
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
