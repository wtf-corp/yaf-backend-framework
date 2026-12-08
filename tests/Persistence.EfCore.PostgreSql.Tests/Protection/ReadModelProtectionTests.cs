using Microsoft.EntityFrameworkCore;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// A read model projects the stored text of protected members into a row type and the helpers return the clear values (05 §3, §6 Read
// models; plan 0023, T30). Each test runs as the runtime role, under row-level security, in a database of its own, through one instance
// whose scopes share the ring keys: the learners are added in one scope and read in another, as a command and a query are.
[Trait("Category", "Docker")]
public sealed class ReadModelProtectionTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task ToUnprotectedListAsync_PagedProjection_ReturnsClearValues()
    {
        var (instance, _, learners) = await SeedAsync(4);
        using var disposeInstance = instance;

        var rows = await instance.ReadAsync((db, _) => db.Learners.AsNoTracking()
            .OrderBy(l => l.FamilyName)
            .Skip(1)
            .Take(2)
            .Select(l => new LearnerRow(l.Id, l.FamilyName, l.EmailProtected))
            .ToUnprotectedListAsync(_ct));

        rows.Should().Equal(learners[1..3].Select(l => new LearnerRow(l.Id.Value, Clear(l).FamilyName, Clear(l).Email)));
    }

    [Fact]
    public async Task FirstOrDefaultUnprotectedAsync_ReturnsClearValue()
    {
        var (instance, _, learners) = await SeedAsync(2);
        using var disposeInstance = instance;
        var id = learners[1].Id.Value;

        var row = await instance.ReadAsync((db, _) => db.Learners.AsNoTracking()
            .Where(l => l.Id == id)
            .Select(l => new LearnerRow(l.Id, l.FamilyName, l.EmailProtected))
            .FirstOrDefaultUnprotectedAsync(_ct));

        row.Should().Be(new LearnerRow(id, Clear(learners[1]).FamilyName, Clear(learners[1]).Email));
    }

    [Fact]
    public async Task FirstOrDefaultUnprotectedAsync_NoRow_ReturnsNull()
    {
        var (instance, _, _) = await SeedAsync(1);
        using var disposeInstance = instance;
        var id = Guid.CreateVersion7();

        var row = await instance.ReadAsync((db, _) => db.Learners.AsNoTracking()
            .Where(l => l.Id == id)
            .Select(l => new LearnerRow(l.Id, l.FamilyName, l.EmailProtected))
            .FirstOrDefaultUnprotectedAsync(_ct));

        row.Should().BeNull();
    }

    [Fact]
    public async Task ConstructorAndInitializerProjections_Work()
    {
        var (instance, _, learners) = await SeedAsync(1);
        using var disposeInstance = instance;

        var cards = await instance.ReadAsync((db, _) => db.Learners.AsNoTracking()
            .Select(l => new LearnerCard(l.Id, l.EmailProtected) { Accommodation = l.AccommodationProtected, RecoveryCode = l.RecoveryCodeProtected })
            .ToUnprotectedListAsync(_ct));

        var clear = Clear(learners[0]);
        cards.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Id = learners[0].Id.Value, clear.Email, clear.Accommodation, clear.RecoveryCode });
    }

    [Fact]
    [Control("S2")]
    public async Task UnresolvableProjection_ThrowsNamingTheMember()
    {
        var (instance, _, _) = await SeedAsync(1);
        using var disposeInstance = instance;

        var read = () => instance.ReadAsync((db, _) => db.Learners.AsNoTracking()
            .Select(l => new LearnerRow(l.Id, l.FamilyName, l.EmailProtected ?? string.Empty))
            .ToUnprotectedListAsync(_ct));

        await read.Should().ThrowAsync<NotSupportedException>().WithMessage($"*{nameof(LearnerRow)}.{nameof(LearnerRow.Email)}*");
    }

    [Fact]
    public async Task ManyRows_OneSubjectKeyLookup()
    {
        var (instance, host, learners) = await SeedAsync(5);
        using var disposeInstance = instance;
        using var counter = host.CountCommands();

        var rows = await instance.ReadAsync((db, _) => db.Learners.AsNoTracking()
            .Select(l => new LearnerRow(l.Id, l.FamilyName, l.EmailProtected))
            .ToUnprotectedListAsync(_ct));

        rows.Select(r => r.Email).Should().BeEquivalentTo(learners.Select(l => Clear(l).Email));
        // The named keys are read in one query and unwrapped from one more, whatever the number of rows.
        counter.Commands.Where(c => c.Contains("yaf_subject_keys", StringComparison.Ordinal))
            .Should().NotBeEmpty().And.HaveCountLessThanOrEqualTo(2);
    }

    // An instance on a database of its own with the learners added through the repository in one unit of work, in the order of their
    // family names.
    private async Task<(Instance<CourseContext> Instance, IsolationHost Host, Learner[] Learners)> SeedAsync(int count)
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true);
        var instance = new Instance<CourseContext>(
            host.ConnectionString, _tenant, Instance<CourseContext>.NewRingKeys(), new TestClock().TimeProvider);
        Learner[] learners = [.. Enumerable.Range(1, count).Select(NewLearner)];
        await instance.SaveAsync(
            async (db, tracker) =>
            {
                var repository = new LearnerRepository(db, tracker);
                foreach (var learner in learners)
                {
                    await repository.AddAsync(learner, _ct).ConfigureAwait(true);
                }
            },
            _ct).ConfigureAwait(true);
        return (instance, host, learners);
    }

    // A read-model row filled through its constructor.
    private sealed record LearnerRow(Guid Id, string FamilyName, [property: Protected] string? Email);

    // A read-model row filled through its constructor and its initializer; its protected members have no setter or only an init one.
    private sealed class LearnerCard(Guid id, string? email)
    {
        public Guid Id { get; } = id;

        [Protected]
        public string? Email { get; } = email;

        [Protected]
        public string? Accommodation { get; init; }

        [Protected]
        public string? RecoveryCode { get; init; }
    }
}
