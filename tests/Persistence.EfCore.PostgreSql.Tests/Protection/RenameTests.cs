using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// A protected value is bound to its field id, its row id and its tenant, never to its table or column, so renaming both leaves it readable
// (05 §11, protection 3; row M6 exit; plan 0023, T28). The learner is stored through the test model, the table and its columns are renamed
// in SQL as the migrator, and a second model with the new names reads it; both instances share the ring keys, as the instances of a service
// do.
[Trait("Category", "Docker")]
public sealed class RenameTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task TableAndColumnRenamed_ValuesStayReadable()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"rename_{Guid.CreateVersion7():N}", _ct);
        var ringKeys = RepositoryProtectionTests.Instance<CourseContext>.NewRingKeys();
        using var before = new RepositoryProtectionTests.Instance<CourseContext>(database.RuntimeConnectionString, _tenant, ringKeys, new TestClock().TimeProvider);
        using var after = new RepositoryProtectionTests.Instance<RenamedContext>(database.RuntimeConnectionString, _tenant, ringKeys, new TestClock().TimeProvider);
        var learner = RepositoryProtectionTests.NewLearner(1);
        await before.SaveAsync((db, tracker) => new RepositoryProtectionTests.LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        await RenameAsync(database.MigratorConnectionString);

        var found = await FindAsync(after, learner.Id);

        RepositoryProtectionTests.Clear(found!).Should().Be(RepositoryProtectionTests.Clear(learner));
    }

    // Finds the learner in a new scope of the instance through a context with the new names, created as the instance's factory would.
    private async Task<Learner?> FindAsync(RepositoryProtectionTests.Instance<RenamedContext> instance, LearnerId id)
    {
        using var scope = instance.CreateScope();
        var context = new RenamedContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<RenamedContext>>(),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        await using (context.ConfigureAwait(true))
        {
            var repository = new RepositoryProtectionTests.LearnerRepository(context, scope.ServiceProvider.GetRequiredService<IAggregateTracker>());
            return await repository.FindAsync(id, _ct).ConfigureAwait(true);
        }
    }

    private async Task RenameAsync(string migratorConnectionString)
    {
        var connection = new NpgsqlConnection(migratorConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var command = new NpgsqlCommand(
                """
                ALTER TABLE learners RENAME TO pupils;
                ALTER TABLE pupils RENAME COLUMN email_protected TO contact_protected;
                ALTER TABLE pupils RENAME COLUMN email_hash TO contact_hash;
                ALTER TABLE pupils RENAME COLUMN accommodation_protected TO needs_protected;
                ALTER TABLE pupils RENAME COLUMN recovery_code_protected TO reset_code_protected;
                """,
                connection);
            await using (command.ConfigureAwait(true))
            {
                await command.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
            }
        }
    }

    // The test model's learners under the new names of the table and of each protected column.
    private sealed class RenamedContext(DbContextOptions<RenamedContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), ISubjectKeysDbContext
    {
        public DbSet<LearnerData> Pupils => Set<LearnerData>();

        public DbSet<SubjectKeyRow> SubjectKeys => Set<SubjectKeyRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<LearnerData>(learner =>
            {
                learner.ToTable("pupils");
                learner.Property(data => data.Id).ValueGeneratedNever();
                learner.Property(data => data.FamilyName).HasMaxLength(100);
                learner.Property(data => data.EmailProtected).HasColumnName("contact_protected");
                learner.Property(data => data.EmailHash).HasColumnName("contact_hash");
                learner.Property(data => data.AccommodationProtected).HasColumnName("needs_protected").HasMaxLength(500);
                learner.Property(data => data.RecoveryCodeProtected).HasColumnName("reset_code_protected").HasMaxLength(64);
            });
            modelBuilder.ApplyYafModel(this);
        }
    }
}
