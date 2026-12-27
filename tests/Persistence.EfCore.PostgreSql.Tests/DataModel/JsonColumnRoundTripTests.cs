using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.DataModel;

// A [JsonColumn] member on PostgreSQL (05 §10): its value is camelCase JSON in a jsonb column, read back whole, and a change made inside the
// value is saved. Each test creates the table of NoteContext in a database of its own, with no migration.
[Trait("Category", "Docker")]
public sealed class JsonColumnRoundTripTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Value_RoundTripsCamelCase()
    {
        using var scope = await CreateAsync();
        var note = new NoteData { Id = Guid.CreateVersion7(), Settings = new Preferences { Compact = true, Tracks = ["cloud", "data"] } };
        await SaveAsync(scope, note);

        var stored = await scope.Context.Database
            .SqlQuery<string>($"SELECT settings::text AS \"Value\" FROM json_notes")
            .SingleAsync(_ct);
        var read = await scope.Context.Notes.AsNoTracking().SingleAsync(_ct);

        stored.Should().Be("""{"tracks": ["cloud", "data"], "compact": true}""");    // jsonb orders keys by length, then bytes
        read.Settings.Should().BeEquivalentTo(note.Settings);
    }

    [Fact]
    public async Task AnInPlaceChange_IsSaved()
    {
        using var scope = await CreateAsync();
        await SaveAsync(scope, new NoteData { Id = Guid.CreateVersion7(), Settings = new Preferences { Tracks = ["cloud"] } });
        var tracked = await scope.Context.Notes.SingleAsync(_ct);

        tracked.Settings.Tracks.Add("data");
        await scope.Context.SaveChangesAsync(_ct);
        scope.Context.ChangeTracker.Clear();

        (await scope.Context.Notes.SingleAsync(_ct)).Settings.Tracks.Should().Equal("cloud", "data");
    }

    private async Task<Scope> CreateAsync()
    {
        var scope = new Scope(await postgres.CreateDatabaseAsync($"json_column_{Guid.CreateVersion7():N}").ConfigureAwait(true));
        await scope.Context.Database.EnsureCreatedAsync(_ct).ConfigureAwait(true);
        return scope;
    }

    private async Task SaveAsync(Scope scope, NoteData note)
    {
        scope.Context.Add(note);
        await scope.Context.SaveChangesAsync(_ct).ConfigureAwait(true);
        scope.Context.ChangeTracker.Clear();
    }

    internal sealed class Preferences
    {
        public bool Compact { get; set; }

        public List<string> Tracks { get; set; } = [];
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class NoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Preferences Settings { get; set; } = new();
    }

    private sealed class NoteContext(DbContextOptions<NoteContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        public DbSet<NoteData> Notes => Set<NoteData>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<NoteData>().ToTable("json_notes");
            modelBuilder.ApplyYafModel(this);
        }
    }

    private sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;

        public Scope(string connectionString)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:notes", connectionString)]);
            builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
            builder.Services.AddSingleton(new TestClock().TimeProvider);
            builder.AddYafPostgres<NoteContext>("notes");
            _services = builder.Services.BuildServiceProvider();
            Context = new NoteContext(_services.GetRequiredService<DbContextOptions<NoteContext>>(), _services.GetRequiredService<IYafDbContextServices>());
        }

        public NoteContext Context { get; }

        public void Dispose()
        {
            Context.Dispose();
            _services.Dispose();
        }
    }
}
