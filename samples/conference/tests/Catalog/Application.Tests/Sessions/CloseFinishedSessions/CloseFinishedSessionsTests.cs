using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Application.Sessions.CloseFinishedSessions;
using YAF.Samples.Conference.Catalog.Application.Tests.GetSession;
using YAF.Testing;
// The cron job's name is also the name of its folder's namespace, and that of these tests.
using CloseFinishedSessionsJob = YAF.Samples.Conference.Catalog.Application.Sessions.CloseFinishedSessions.CloseFinishedSessions;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.CloseFinishedSessions;

// The read model returns the tenants only while the elevation is open, as row-level security does for a cron job, which has no tenant.
public sealed class CloseFinishedSessionsTests
{
    private readonly InMemorySessionReadModel _sessions = new();
    private readonly RecordingElevation _elevation = new();
    private readonly RecordingCronContext _context = new();
    private readonly TestClock _clock = new();

    public CloseFinishedSessionsTests() => _sessions.CrossTenant = () => _elevation.IsOpen;

    [Fact]
    public async Task Execute_SchedulesTheTenantJobInEachTenantWithFinishedSessionsAsync()
    {
        TenantId[] tenants = [TenantId.New(), TenantId.New()];
        _sessions.TenantsWithFinishedSessions.AddRange(tenants);

        var result = await ExecuteAsync();

        result.ShouldSucceed();
        _context.Tenants.Keys.Should().BeEquivalentTo(tenants);
        _context.Tenants.Values.Should().AllSatisfy(jobs => jobs.Scheduled<CloseFinishedSessionsOfTenant>().Should().ContainSingle());
    }

    [Fact]
    public async Task Execute_ListsTheTenantsInsideItsElevationOnlyAsync()
    {
        _sessions.TenantsWithFinishedSessions.Add(TenantId.New());

        await ExecuteAsync();

        _elevation.Reasons.Should().Equal("cron: find the tenants with finished sessions");
        _elevation.IsOpen.Should().BeFalse();
        _context.Tenants.Should().ContainSingle();
    }

    [Fact]
    public async Task Execute_Twice_SchedulesEachTenantsJobUnderOneDeduplicationKeyAsync()
    {
        var tenant = TenantId.New();
        _sessions.TenantsWithFinishedSessions.Add(tenant);

        await ExecuteAsync();
        await ExecuteAsync();

        var scheduled = _context.Tenants[tenant].Scheduled();
        scheduled.Should().HaveCount(2);
        scheduled.Select(job => job.Options?.DeduplicationKey).Distinct().Should().ContainSingle().Which.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Execute_MoreTenantsThanAPage_ReachesEveryTenantAsync()
    {
        var tenants = Enumerable.Range(0, CloseFinishedSessionsJob.PageSize + 1).Select(_ => TenantId.New()).ToList();
        _sessions.TenantsWithFinishedSessions.AddRange(tenants);

        await ExecuteAsync();

        _context.Tenants.Keys.Should().BeEquivalentTo(tenants);
    }

    [Fact]
    public async Task Execute_NoFinishedSession_SchedulesNothingAsync()
    {
        var result = await ExecuteAsync();

        result.ShouldSucceed();
        _context.Tenants.Should().BeEmpty();
    }

    private ValueTask<Result> ExecuteAsync() =>
        new CloseFinishedSessionsJob(_sessions, _elevation, _clock.TimeProvider).ExecuteAsync(_context, TestContext.Current.CancellationToken);
}
