using System.Linq.Expressions;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Domain.Specifications;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Paging;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// An equality on a [Searchable] member finds the row through its hash column, under every key of the lookup ring (05 §3, §6; plan 0023,
// T29). Each test runs as the runtime role, under row-level security, in a database of its own.
[Trait("Category", "Docker")]
public sealed class SearchableTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task ListAsync_EqualityOnSearchableEmail_FindsTheRow()
    {
        using var instance = await StartAsync(Instance<CourseContext>.NewRingKeys());
        Learner[] learners = [NewLearner(1), NewLearner(2), NewLearner(3)];
        await instance.SaveAsync((db, tracker) => AddAllAsync(new SearchingRepository(db, tracker), learners), _ct);
        var email = Email(2);

        var found = await instance.ReadAsync((db, tracker) => new SearchingRepository(db, tracker).MatchingAsync(l => l.Email == email, _ct).AsTask());

        found.Should().ContainSingle().Which.Id.Should().Be(learners[1].Id);
    }

    [Fact]
    public async Task AnyAsync_EqualityOnSearchable_FindsTheRow()
    {
        using var instance = await StartAsync(Instance<CourseContext>.NewRingKeys());
        await instance.SaveAsync((db, tracker) => new SearchingRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct);
        var stored = Email(1);
        var other = Email(2);

        var found = await instance.ReadAsync((db, tracker) => new SearchingRepository(db, tracker).ExistsAsync(l => l.Email == stored, _ct).AsTask());
        var notFound = await instance.ReadAsync((db, tracker) => new SearchingRepository(db, tracker).ExistsAsync(l => l.Email == other, _ct).AsTask());

        found.Should().BeTrue();
        notFound.Should().BeFalse();
    }

    [Fact]
    public async Task AfterLookupRotation_FindsRowsHashedUnderTheOldKey()
    {
        var before = Instance<CourseContext>.NewRingKeys();
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        var learner = NewLearner(1);
        using (var old = NewInstance(connectionString, before))
        {
            await old.SaveAsync((db, tracker) => new SearchingRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        }

        // The lookup ring gets a new current key; the old one stays in the ring until re-encryption has rehashed every row.
        KeyValuePair<string, string?>[] rotated =
        [
            .. before.Where(pair => pair.Key != "Encryption:Current:lookup"),
            KeyValuePair.Create<string, string?>("Encryption:Keys:lookup:next", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>("Encryption:Current:lookup", "next"),
        ];
        using var instance = NewInstance(connectionString, rotated);
        var email = Email(1);

        var found = await instance.ReadAsync((db, tracker) => new SearchingRepository(db, tracker).MatchingAsync(l => l.Email == email, _ct).AsTask());

        found.Should().ContainSingle().Which.Id.Should().Be(learner.Id);
        (await instance.ReadAsync((db, _) => db.Database.SqlQuery<string>($"SELECT email_hash AS \"Value\" FROM learners").SingleAsync(_ct)))
            .Should().StartWith("test:");
    }

    private static EmailAddress Email(int index) => EmailAddress.Create(SyntheticData.Email(index, "learner")).Value;

    private async Task AddAllAsync(SearchingRepository repository, IEnumerable<Learner> learners)
    {
        foreach (var learner in learners)
        {
            await repository.AddAsync(learner, _ct).ConfigureAwait(true);
        }
    }

    private async Task<Instance<CourseContext>> StartAsync(IEnumerable<KeyValuePair<string, string?>> ringKeys)
        => NewInstance((await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString, ringKeys);

    private Instance<CourseContext> NewInstance(string connectionString, IEnumerable<KeyValuePair<string, string?>> ringKeys)
        => new(connectionString, _tenant, ringKeys, new TestClock().TimeProvider);

    // The repository of the protected aggregate, with a list and an existence query as an app writes them (05 §3).
    private sealed class SearchingRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Learner, LearnerId, LearnerData, Learner.IMemento>(db, tracker)
    {
        public ValueTask<IReadOnlyList<Learner>> MatchingAsync(Expression<Func<Learner.IMemento, bool>> condition, CancellationToken ct)
            => ListAsync(new Where(condition), new Page(0, 10), ct);

        public ValueTask<bool> ExistsAsync(Expression<Func<Learner.IMemento, bool>> condition, CancellationToken ct)
            => AnyAsync(new Where(condition), ct);

        protected override IQueryable<LearnerData> WithChildren(IQueryable<LearnerData> source) => source;

        private sealed class Where(Expression<Func<Learner.IMemento, bool>> expression) : Specification<Learner.IMemento>
        {
            public override Expression<Func<Learner.IMemento, bool>> ToExpression() => expression;
        }
    }
}
