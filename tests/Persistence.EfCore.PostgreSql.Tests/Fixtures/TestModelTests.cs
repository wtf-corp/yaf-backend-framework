using Microsoft.EntityFrameworkCore;
using YAF.Application.Security.Protection;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.Messaging;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The migration of the test model creates its tables, as the migrator login, in a database the fixture creates; no test creates a schema
// otherwise (05 §9).
[Trait("Category", "Docker")]
public sealed class TestModelTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    [Fact]
    public async Task Migrate_CreatesTheFixtureTables()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var database = await postgres.CreateDatabaseWithRolesAsync("test_model").ConfigureAwait(true);
        using var factory = new CourseContextFactory(database.MigratorConnectionString);
        await using var context = factory.CreateDbContext([]);

        await context.Database.MigrateAsync(cancellation).ConfigureAwait(true);

        var tables = await context.Database
            .SqlQuery<string>($"SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'")
            .ToListAsync(cancellation).ConfigureAwait(true);
        tables.Should().Contain(["courses", "lessons"]);
    }

    [Fact]
    public void Model_Learner_HasProtectedAndHashColumns()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);

        var learner = context.Model.FindEntityType(typeof(LearnerData));

        learner.Should().NotBeNull();
        learner!.GetTableName().Should().Be("learners");
        learner.GetProperties().Select(property => property.GetColumnName()).Should()
            .Contain(["email_protected", "email_hash", "family_name", "accommodation_protected", "recovery_code_protected", "data_subject_id"])
            .And.NotContain(["email", "accommodation", "recovery_code", "is_erased"]);
        learner.FindProperty(nameof(LearnerData.EmailHash))!.GetMaxLength().Should().Be(80);
        learner.FindProperty(nameof(LearnerData.EmailProtected))!.GetMaxLength().Should().Be(1094);
    }

    [Fact]
    public void LearnerData_ProtectedFields_PersonalUnderTheSubjectKeyAndSecretUnderTheRing()
    {
        IProtectedData data = new LearnerData();

        var fields = data.ProtectedFields;

        fields.Should().BeEquivalentTo(
        [
            new ProtectedField("Learner.IMemento.Email", FieldProtection.SubjectKey, Searchable: true),
            new ProtectedField("Learner.IMemento.Accommodation", FieldProtection.SubjectKey, Searchable: false),
            new ProtectedField("Learner.IMemento.RecoveryCode", FieldProtection.KeyRing, Searchable: false),
        ]);
    }

    [Fact]
    public async Task Migrate_CreatesLearnersAndSubjectKeysUnderRowLevelSecurity()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var database = await postgres.CreateDatabaseWithRolesAsync("test_model_protection").ConfigureAwait(true);
        using var factory = new CourseContextFactory(database.MigratorConnectionString);
        await using var context = factory.CreateDbContext([]);

        await context.Database.MigrateAsync(cancellation).ConfigureAwait(true);

        var forced = await context.Database
            .SqlQuery<string>(
                $"SELECT relname AS \"Value\" FROM pg_class WHERE relname IN ('learners', 'yaf_subject_keys') AND relrowsecurity AND relforcerowsecurity")
            .ToListAsync(cancellation).ConfigureAwait(true);
        forced.Should().BeEquivalentTo(["learners", "yaf_subject_keys"]);
    }

    [Fact]
    public void Model_HasTheAuditTables()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);

        var tables = context.Model.GetEntityTypes().Select(entity => entity.GetTableName());

        context.Should().BeAssignableTo<IAuditDbContext>();
        tables.Should().Contain(["yaf_audit", "yaf_audit_seals", "yaf_audit_checkpoints", "yaf_audit_anchor"]);
    }

    [Fact]
    public void Model_HasTheEventTables()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);

        var tables = context.Model.GetEntityTypes().Select(entity => entity.GetTableName());

        context.Should().BeAssignableTo<IBusinessEventsDbContext>().And.BeAssignableTo<ISecurityEventsDbContext>();
        tables.Should().Contain(["yaf_business_events", "yaf_security_events"]);
    }

    [Fact]
    public void Model_HasTheMessagingTables()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);

        var tables = context.Model.GetEntityTypes().Select(entity => entity.GetTableName());

        context.Should().BeAssignableTo<IOutboxDbContext>().And.BeAssignableTo<IInboxDbContext>();
        tables.Should().Contain(["yaf_outbox", "yaf_inbox", "yaf_inbox_dead"]);
    }

    [Fact]
    public async Task Migrate_PartitionsTheAuditRowsAndSealsByMonth()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var database = await postgres.CreateDatabaseWithRolesAsync("test_model_audit").ConfigureAwait(true);
        using var factory = new CourseContextFactory(database.MigratorConnectionString);
        await using var context = factory.CreateDbContext([]);

        await context.Database.MigrateAsync(cancellation).ConfigureAwait(true);

        var partitioned = await context.Database
            .SqlQuery<string>($"SELECT relname::text AS \"Value\" FROM pg_class WHERE relname LIKE 'yaf_audit%' AND relkind = 'p'")
            .ToListAsync(cancellation).ConfigureAwait(true);
        partitioned.Should().BeEquivalentTo(["yaf_audit", "yaf_audit_seals"]);
    }

    [Fact]
    public async Task Migrate_PartitionsTheEventTablesByMonth()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var database = await postgres.CreateDatabaseWithRolesAsync("test_model_events").ConfigureAwait(true);
        using var factory = new CourseContextFactory(database.MigratorConnectionString);
        await using var context = factory.CreateDbContext([]);

        await context.Database.MigrateAsync(cancellation).ConfigureAwait(true);

        var partitioned = await context.Database
            .SqlQuery<string>($"SELECT relname::text AS \"Value\" FROM pg_class WHERE relname LIKE 'yaf_%_events' AND relkind = 'p'")
            .ToListAsync(cancellation).ConfigureAwait(true);
        partitioned.Should().BeEquivalentTo(["yaf_business_events", "yaf_security_events"]);
    }
}
