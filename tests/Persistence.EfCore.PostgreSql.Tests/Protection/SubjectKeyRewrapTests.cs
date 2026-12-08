using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Context;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// Re-encryption re-wraps the subject keys that are not under the current encryption key, keeping their bytes, and leaves a destroyed key
// destroyed (05 §6, Rotation, Per-subject keys; plan 0023, T33). The data is written by an instance of the service as a user of its tenant;
// re-encryption runs in an instance of its own, whose scopes get their execution context only from the entry point, as a background host's
// do. Each deployment is a new instance with the ring keys it is given.
[Trait("Category", "Docker")]
public sealed class SubjectKeyRewrapTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TimeProvider _time = new TestClock().TimeProvider;
    private readonly KeyValuePair<string, string?>[] _before = Instance<CourseContext>.NewRingKeys();

    [Fact]
    public async Task RunAsync_KeyWrappedUnderOldKey_IsRewrapped()
    {
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        using var service = Service(connectionString, _before);
        await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct);
        var rotated = Rotated();

        var pending = await PassAsync(connectionString, rotated, (reEncryption, ct) => reEncryption.CountRemainingAsync(ct));
        var remaining = await PassAsync(connectionString, rotated, (reEncryption, ct) => reEncryption.RunAsync(ct));

        pending.Should().BeGreaterThan(0);
        remaining.Should().Be(0);
        (await service.ReadAsync((db, _) => WrappedKeysAsync(db))).Should().ContainSingle().Which.Should().StartWith("yaf1:next:");
    }

    [Fact]
    public async Task RunAsync_DestroyedKey_IsLeftDestroyed()
    {
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        using var service = Service(connectionString, _before);
        var erased = NewLearner(1);
        var kept = NewLearner(2);
        await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(erased, _ct).AsTask(), _ct);
        await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(kept, _ct).AsTask(), _ct);
        await service.SaveAsync((db, _) => db.GetService<ISubjectKeys>().DestroyAsync(DataSubjectId.From(erased.Id.Value), _ct), _ct);

        var rotated = Rotated();
        var remaining = await PassAsync(connectionString, rotated, (reEncryption, ct) => reEncryption.RunAsync(ct));
        using var last = Service(connectionString, rotated);

        remaining.Should().Be(0);
        (await last.ReadAsync((db, _) => db.SubjectKeys.AsNoTracking()
                .Where(row => row.SubjectId == erased.Id.Value).ToListAsync(_ct)))
            .Should().ContainSingle().Which.Should().Match<SubjectKeyRow>(row => row.WrappedKey.Length == 0 && row.DestroyedAt != null);
        (await last.ReadAsync((db, tracker) => new LearnerRepository(db, tracker).FindAsync(erased.Id, _ct).AsTask()))!
            .IsErased.Should().BeTrue();
        (await last.ReadAsync((db, _) => db.SubjectKeys.AsNoTracking()
                .Where(row => row.SubjectId == kept.Id.Value).Select(row => row.WrappedKey).ToListAsync(_ct)))
            .Should().ContainSingle().Which.Should().StartWith("yaf1:next:");
    }

    [Fact]
    public async Task RunAsync_ValuesUnderRewrappedKey_StayReadable()
    {
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        var learner = NewLearner(1);
        using (var service = Service(connectionString, _before))
        {
            await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        }

        var rotated = Rotated();
        var remaining = await PassAsync(connectionString, rotated, (reEncryption, ct) => reEncryption.RunAsync(ct));
        using var last = Service(connectionString, [.. rotated.Where(pair => pair.Key != $"Encryption:Keys:{KeyPurposes.Encryption}:test")]);

        remaining.Should().Be(0);
        (await last.ReadAsync((db, _) => db.Database
                .SqlQuery<string>($"SELECT accommodation_protected AS \"Value\" FROM learners").SingleAsync(_ct)))
            .Should().StartWith("yaf1:s.");
        Clear((await last.ReadAsync((db, tracker) => new LearnerRepository(db, tracker).FindAsync(learner.Id, _ct).AsTask()))!)
            .Should().Be(Clear(learner));
    }

    // The ring keys with a new encryption key "next" added and made current.
    private KeyValuePair<string, string?>[] Rotated() =>
    [
        .. _before.Where(pair => pair.Key != $"Encryption:Current:{KeyPurposes.Encryption}"),
        KeyValuePair.Create<string, string?>($"Encryption:Keys:{KeyPurposes.Encryption}:next", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
        KeyValuePair.Create<string, string?>($"Encryption:Current:{KeyPurposes.Encryption}", "next"),
    ];

    private Task<List<string>> WrappedKeysAsync(CourseContext db)
        => db.Database.SqlQuery<string>($"SELECT wrapped_key AS \"Value\" FROM yaf_subject_keys").ToListAsync(_ct);

    private Instance<CourseContext> Service(string connectionString, IEnumerable<KeyValuePair<string, string?>> keys)
        => new(connectionString, _tenant, keys, _time);

    // Runs the pass in a background instance with the keys, whose scopes take the execution context the entry point begins.
    private async Task<long> PassAsync(
        string connectionString, IEnumerable<KeyValuePair<string, string?>> keys, Func<IReEncryption, CancellationToken, Task<long>> pass)
    {
        using var background = new Instance<CourseContext>(connectionString, _tenant, keys, _time, services =>
        {
            var scope = services.Single(descriptor => descriptor.ServiceType.FullName == "YAF.Application.Context.ExecutionContextScope").ServiceType;
            services.RemoveAll<IExecutionContextAccessor>();
            services.AddScoped(typeof(IExecutionContextAccessor), provider => provider.GetRequiredService(scope));
        });
        using var scope = background.CreateScope();
        return await pass(scope.ServiceProvider.GetRequiredService<IReEncryption>(), _ct).ConfigureAwait(true);
    }
}
