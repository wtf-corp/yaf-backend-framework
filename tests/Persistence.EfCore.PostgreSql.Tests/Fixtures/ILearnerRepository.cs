namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The repository of the test model's protected aggregate, as an application declares one (05 §3).
internal interface ILearnerRepository
{
    ValueTask<Learner?> FindAsync(LearnerId id, CancellationToken ct);

    ValueTask AddAsync(Learner learner, CancellationToken ct);

    ValueTask UpdateAsync(Learner learner, CancellationToken ct);
}
