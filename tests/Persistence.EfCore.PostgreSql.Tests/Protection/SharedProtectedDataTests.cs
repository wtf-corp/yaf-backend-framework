using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// 05 §6 as amended on 2026-12-08 (plan 0024, Q7 (a), T30): a class marked [SharedAcrossTenants("…", ProtectedData = true)] is protected
// and read under the encryption ring with the empty tenant id as a fixed filler in the associated data, in the repository, the read-model
// helpers and re-encryption. Each test has a database of its own whose tables are created and written as the migrator: the shared table has
// no tenant and no row-level security. The instances of a test share the ring keys, as the instances of a service do.
[Trait("Category", "Docker")]
public sealed class SharedProtectedDataTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Token = "rate-token-0001 (synthetic)";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TimeProvider _time = new TestClock().TimeProvider;

    [Fact]
    public async Task SaveAndLoad_DeclaredSharedClass_RoundTrips()
    {
        var keys = Instance<SharedRatesContext>.NewRingKeys();
        var connectionString = await DatabaseAsync(keys);
        var source = RateSource.Create(RateSourceId.New(), Token);
        using var writer = new Instance<SharedRatesContext>(connectionString, _tenant, keys, _time);
        using var reader = new Instance<SharedRatesContext>(connectionString, TenantId.New(), keys, _time);

        await writer.SaveAsync((db, tracker) => new RateSourceRepository(db, tracker).AddAsync(source, _ct).AsTask(), _ct);
        var found = await reader.ReadAsync((db, tracker) => new RateSourceRepository(db, tracker).FindAsync(source.Id, _ct).AsTask());

        TokenOf(found!).Should().Be(Token);
        (await writer.ReadAsync((db, _) => StoredTokenAsync(db))).Should().StartWith("yaf1:test:").And.NotContain("rate-token");
    }

    [Fact]
    public async Task DecryptFailed_SharedRow_NamesNoTenant()
    {
        var keys = Instance<SharedRatesContext>.NewRingKeys();
        var connectionString = await DatabaseAsync(keys);
        var source = RateSource.Create(RateSourceId.New(), Token);
        using var instance = new Instance<SharedRatesContext>(connectionString, _tenant, keys, _time);
        await instance.SaveAsync((db, tracker) => new RateSourceRepository(db, tracker).AddAsync(source, _ct).AsTask(), _ct);
        var forged = $"yaf1:s.{Guid.CreateVersion7():N}:{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(40))}";
        await instance.SaveAsync((db, _) => db.Database.ExecuteSqlAsync($"UPDATE rate_sources SET api_token_protected = {forged}", _ct), _ct);

        var find = () => instance.ReadAsync((db, tracker) => new RateSourceRepository(db, tracker).FindAsync(source.Id, _ct).AsTask());

        await find.Should().ThrowExactlyAsync<CryptographicException>();
        instance.Events.Should().ContainSingle(recorded => recorded.Type == SecurityEventTypes.CryptoDecryptFailed)
            .Which.Tenant.Should().BeNull();
    }

    [Fact]
    public async Task StoredValue_CopiedToATenantRow_DoesNotOpen()
    {
        var keys = Instance<SharedRatesContext>.NewRingKeys();
        var connectionString = await DatabaseAsync(keys);
        var source = RateSource.Create(RateSourceId.New(), Token);
        var cohort = Cohort.Create(CohortId.New());
        cohort.AddMentor(MentorId.New(), EmailAddress.Create(SyntheticData.Email(1, "mentor")).Value);
        using var instance = new Instance<SharedRatesContext>(connectionString, _tenant, keys, _time);
        await instance.SaveAsync((db, tracker) => new RateSourceRepository(db, tracker).AddAsync(source, _ct).AsTask(), _ct);
        await instance.SaveAsync((db, tracker) => new SharedCohortRepository(db, tracker).AddAsync(cohort, _ct).AsTask(), _ct);
        await instance.SaveAsync(
            (db, _) => db.Database.ExecuteSqlAsync($"UPDATE mentors SET contact_protected = (SELECT api_token_protected FROM rate_sources)", _ct),
            _ct);

        var find = () => instance.ReadAsync((db, tracker) => new SharedCohortRepository(db, tracker).FindAsync(cohort.Id, _ct).AsTask());

        await find.Should().ThrowAsync<CryptographicException>();
    }

    [Fact]
    public async Task ReadModel_SharedRow_IsUnprotected()
    {
        var keys = Instance<SharedRatesContext>.NewRingKeys();
        var connectionString = await DatabaseAsync(keys);
        var source = RateSource.Create(RateSourceId.New(), Token);
        using var instance = new Instance<SharedRatesContext>(connectionString, _tenant, keys, _time);
        await instance.SaveAsync((db, tracker) => new RateSourceRepository(db, tracker).AddAsync(source, _ct).AsTask(), _ct);

        var rows = await instance.ReadAsync((db, _) => db.Sources.AsNoTracking()
            .Select(s => new RateSourceRow(s.Id, s.ApiTokenProtected))
            .ToUnprotectedListAsync(_ct));

        rows.Should().Equal(new RateSourceRow(source.Id.Value, Token));
    }

    [Fact]
    public async Task ReEncryption_SharedRow_IsRewritten()
    {
        var before = Instance<SharedRatesContext>.NewRingKeys();
        var connectionString = await DatabaseAsync(before);
        var source = RateSource.Create(RateSourceId.New(), Token);
        using (var service = new Instance<SharedRatesContext>(connectionString, _tenant, before, _time))
        {
            await service.SaveAsync((db, tracker) => new RateSourceRepository(db, tracker).AddAsync(source, _ct).AsTask(), _ct);
        }

        KeyValuePair<string, string?>[] rotated =
        [
            .. before.Where(pair => pair.Key != $"Encryption:Current:{KeyPurposes.Encryption}"),
            KeyValuePair.Create<string, string?>($"Encryption:Keys:{KeyPurposes.Encryption}:next", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>($"Encryption:Current:{KeyPurposes.Encryption}", "next"),
        ];
        long remaining;
        using (var background = new Instance<SharedRatesContext>(connectionString, _tenant, rotated, _time, AsBackground))
        {
            using var scope = background.CreateScope();
            remaining = await scope.ServiceProvider.GetRequiredService<IReEncryption>().RunAsync(_ct);
        }

        using var last = new Instance<SharedRatesContext>(
            connectionString, _tenant, [.. rotated.Where(pair => pair.Key != $"Encryption:Keys:{KeyPurposes.Encryption}:test")], _time);
        remaining.Should().Be(0);
        (await last.ReadAsync((db, _) => StoredTokenAsync(db))).Should().StartWith("yaf1:next:");
        TokenOf((await last.ReadAsync((db, tracker) => new RateSourceRepository(db, tracker).FindAsync(source.Id, _ct).AsTask()))!)
            .Should().Be(Token);
    }

    private static string TokenOf(RateSource source)
    {
        var data = new RateSourceData();
        source.Snapshot(data);
        return data.ApiToken;
    }

    // The background host has no request to set the context of a scope, so the accessor is the scope's own, which the entry point begins.
    private static void AsBackground(IServiceCollection services)
    {
        var scope = services.Single(descriptor => descriptor.ServiceType.FullName == "YAF.Application.Context.ExecutionContextScope").ServiceType;
        services.RemoveAll<IExecutionContextAccessor>();
        services.AddScoped(typeof(IExecutionContextAccessor), provider => provider.GetRequiredService(scope));
    }

    private Task<string> StoredTokenAsync(SharedRatesContext db)
        => db.Database.SqlQuery<string>($"SELECT api_token_protected AS \"Value\" FROM rate_sources").SingleAsync(_ct);

    // A database of its own with the tables of SharedRatesContext, created as the migrator; its migrator connection string, which the tests
    // write and read with.
    private async Task<string> DatabaseAsync(IEnumerable<KeyValuePair<string, string?>> keys)
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"shared_{Guid.CreateVersion7():N}").ConfigureAwait(true);
        using var migrator = new Instance<SharedRatesContext>(database.MigratorConnectionString, _tenant, keys, _time);
        using var scope = migrator.CreateScope();
        var context = new SharedRatesContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<SharedRatesContext>>(),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        await using (context.ConfigureAwait(true))
        {
            await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(_ct).ConfigureAwait(true);
        }

        return database.MigratorConnectionString;
    }

    private sealed record RateSourceRow(Guid Id, [property: Protected] string? ApiToken);

    private sealed class RateSourceRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<RateSource, RateSourceId, RateSourceData, RateSource.IMemento>(db, tracker)
    {
        protected override IQueryable<RateSourceData> WithChildren(IQueryable<RateSourceData> source) => source;
    }

    private sealed class SharedCohortRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Cohort, CohortId, CohortData, Cohort.IMemento>(db, tracker)
    {
        protected override IQueryable<CohortData> WithChildren(IQueryable<CohortData> source) => source.Include(data => data.MentorRows);
    }
}

[TypedId]
internal readonly partial record struct RateSourceId;

// The credentials of an exchange-rate service, cached for every tenant: an aggregate with no tenant and a secret under the key ring.
internal sealed class RateSource : AggregateRoot<RateSourceId, RateSource, RateSource.IMemento>, IOriginator<RateSource, RateSource.IMemento>
{
    private string _apiToken = string.Empty;

    private RateSource(RateSourceId id)
        : base(id)
    {
    }

    internal interface IMemento : IEntityMemento, IVersionedMemento
    {
        [SecretData]
        string ApiToken { get; set; }
    }

    public static RateSource Create(RateSourceId id, string apiToken) => new(id) { _apiToken = apiToken };

    public static RateSource Restore(IMemento memento)
    {
        var source = new RateSource(RateSourceId.From(memento.Id));
        source.RestoreFrom(memento);
        return source;
    }

    protected override void SnapshotCore(IMemento memento) => memento.ApiToken = _apiToken;

    protected override void RestoreCore(IMemento memento) => _apiToken = memento.ApiToken;
}

#region shared-protected-data
[SharedAcrossTenants("Exchange rates are cached from the rate service for every tenant.", ProtectedData = true)]
[MementoData]
internal sealed partial class RateSourceData : RateSource.IMemento;
#endregion

// The shared rate sources beside the tenant-owned cohorts, whose tables the test creates without a migration; keeping subject keys lets a
// value that names one be looked up.
internal sealed class SharedRatesContext(DbContextOptions<SharedRatesContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), ISubjectKeysDbContext
{
    public DbSet<RateSourceData> Sources => Set<RateSourceData>();

    public DbSet<CohortData> Cohorts => Set<CohortData>();

    public DbSet<SubjectKeyRow> SubjectKeys => Set<SubjectKeyRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RateSourceData>(source =>
        {
            source.ToTable("rate_sources");
            source.Property(data => data.Id).ValueGeneratedNever();
            source.Property(data => data.ApiTokenProtected).HasMaxLength(200);
        });
        modelBuilder.Entity<CohortData>(cohort =>
        {
            cohort.Property(data => data.Id).ValueGeneratedNever();
            cohort.HasMany(data => data.MentorRows).WithOne().HasForeignKey("CohortId").IsRequired();
        });
        modelBuilder.Entity<MentorData>(mentor =>
        {
            mentor.ToTable("mentors");
            mentor.Property(data => data.Id).ValueGeneratedNever();
        });
        modelBuilder.ApplyYafModel(this);
    }
}
