using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Time.Testing;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;
using Instance = Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests.Instance<Persistence.EfCore.PostgreSql.Tests.Fixtures.CourseContext>;
using LearnerRepository = Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests.LearnerRepository;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// An aggregate whose data subject's key is destroyed loads erased through the repository base: its values under that key hold their
// defaults and IsErased is true (05 §6, Per-subject keys; 05 §11, protection 8; plan 0023, T28 and Q1). The instances of a test share the
// database, the ring keys and one FakeTimeProvider, as the instances of a service do; each has its own cache of unwrapped keys.
[Trait("Category", "Docker")]
public sealed class SubjectKeyErasureTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly TimeSpan s_window = TimeSpan.FromSeconds(60);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly KeyValuePair<string, string?>[] _ringKeys = Instance.NewRingKeys();

    [Fact]
    public async Task Find_AfterDestroy_AggregateIsErased()
    {
        using var instance = await StartAsync();
        var learner = RepositoryProtectionTests.NewLearner(1);
        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        await DestroyAsync(instance, learner);

        var found = await FindAsync(instance, learner);

        RepositoryProtectionTests.Clear(found!).Should().Be(((string?)null, "Learner-0001", (string?)null, "recovery-0001", true));
    }

    [Fact]
    public async Task OtherInstance_AfterCacheExpiry_AggregateIsErased()
    {
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        using var other = new Instance(connectionString, _tenant, _ringKeys, _time);
        using var destroying = new Instance(connectionString, _tenant, _ringKeys, _time);
        var learner = RepositoryProtectionTests.NewLearner(1);
        await other.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        var cached = await FindAsync(other, learner);
        await DestroyAsync(destroying, learner);
        _time.Advance(s_window);

        var found = await FindAsync(other, learner);

        cached!.IsErased.Should().BeFalse();
        RepositoryProtectionTests.Clear(found!).Should().Be(((string?)null, "Learner-0001", (string?)null, "recovery-0001", true));
    }

    private async Task<Instance> StartAsync()
        => new((await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString, _tenant, _ringKeys, _time);

    private Task<Learner?> FindAsync(Instance instance, Learner learner)
        => instance.ReadAsync((db, tracker) => new LearnerRepository(db, tracker).FindAsync(learner.Id, _ct).AsTask());

    // Destroys the learner's key through ISubjectKeys in a unit of work of the instance.
    private Task DestroyAsync(Instance instance, Learner learner)
        => instance.SaveAsync((db, _) => db.GetService<ISubjectKeys>().DestroyAsync(DataSubjectId.From(learner.Id.Value), _ct), _ct);
}
