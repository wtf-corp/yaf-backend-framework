using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// 05 §6 and §7, 11 §2 (plan 0025, T5): an audited context whose personal members are all stored in clear, with no protected field and no
// subject keys, saves; the audit row's changes hold the member sealed with the encryption ring, not in clear.
[Trait("Category", "Docker")]
public sealed class AuditStoredInClearTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task Save_OnlyStoredInClearMembers_SealsThemInTheAudit()
    {
        using var instance = await StartAsync();
        var pledge = Pledge.Create(PledgeId.New(), SyntheticData.Email(1, "pledge"));
        var data = new PledgeData();
        pledge.Snapshot(data);

        await instance.SaveAsync((db, tracker) => new PledgeRepository(db, tracker).AddAsync(pledge, _ct).AsTask(), _ct);

        var row = (await instance.ReadAsync((db, _) => db.AuditRows.AsNoTracking().ToListAsync(_ct))).Should().ContainSingle().Subject;
        JsonElement.Parse(row.Changes).GetProperty(nameof(PledgeData.Email)).GetProperty("new").GetString().Should().StartWith("yaf1:test:");
        row.Changes.Should().NotContain(data.Email);
    }

    // A database of its own with the tables of PledgeContext, created as the migrator: the test is about the audit's changes.
    private async Task<Instance<PledgeContext>> StartAsync()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"audit_{Guid.CreateVersion7():N}").ConfigureAwait(true);
        var instance = new Instance<PledgeContext>(database.MigratorConnectionString, _tenant, Instance<PledgeContext>.NewRingKeys(), new TestClock().TimeProvider);
        using var scope = instance.CreateScope();
        var context = new PledgeContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<PledgeContext>>(),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        await using (context.ConfigureAwait(true))
        {
            await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(_ct).ConfigureAwait(true);
        }

        return instance;
    }

    private sealed class PledgeRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Pledge, PledgeId, PledgeData, Pledge.IMemento>(db, tracker)
    {
        protected override IQueryable<PledgeData> WithChildren(IQueryable<PledgeData> source) => source;
    }
}

[TypedId]
internal readonly partial record struct PledgeId;

// An aggregate whose one personal member is stored in clear: its data class has no protected field.
internal sealed class Pledge : AggregateRoot<PledgeId, Pledge, Pledge.IMemento>, IOriginator<Pledge, Pledge.IMemento>
{
    private string _email = string.Empty;

    private Pledge(PledgeId id)
        : base(id)
    {
    }

    [NoDataSubject("a pledge is a test fixture's synthetic contact, not one person's data")]
    internal interface IMemento : IAggregateMemento
    {
        [PersonalData(PersonalDataCategory.Contact)]
        [StoredInClear("the test model keeps its one personal member in clear")]
        string Email { get; set; }
    }

    public static Pledge Create(PledgeId id, string email) => new(id) { _email = email };

    public static Pledge Restore(IMemento memento)
    {
        var pledge = new Pledge(PledgeId.From(memento.Id));
        pledge.RestoreFrom(memento);
        return pledge;
    }

    protected override void SnapshotCore(IMemento memento) => memento.Email = _email;

    protected override void RestoreCore(IMemento memento) => _email = memento.Email;
}

[MementoData]
internal sealed partial class PledgeData : Pledge.IMemento;

// An audited context with no protected field and no subject keys, whose tables the test creates without a migration.
internal sealed class PledgeContext(DbContextOptions<PledgeContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), IAuditDbContext
{
    public DbSet<PledgeData> Pledges => Set<PledgeData>();

    public DbSet<AuditRow> AuditRows => Set<AuditRow>();

    public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

    public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

    public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PledgeData>(pledge =>
        {
            pledge.Property(data => data.Id).ValueGeneratedNever();
            pledge.Property(data => data.Email).HasMaxLength(200);
        });
        modelBuilder.ApplyYafModel(this);
    }
}
