using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Scheduling;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Infrastructure.Jobs;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Jobs;

// The reminder of a session (16 §3 job with delay and quiet hours; 07 §1, §1.1, §2): publishing a scheduled session schedules the job
// catalog.send-session-reminder in the publishing unit of work, for a day before the session starts, moved to 07:00 in Berlin when that falls in
// the quiet hours of appsettings.json (22:00 to 07:00). The job runs in the session's tenant as the system principal with the publisher as
// initiator, and reminds through the sample's port, which writes a log line with the job's id as idempotency key. The jobs are read with
// IJobAdmin in the test's tenant, since the job type is the application's own. The tests that run the job move the collection's clock by an
// hour, or to the end of the quiet hours, and leave readiness healthy. Each test acts as a new organiser in a tenant of its own.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SessionReminderTests
{
    private const string Job = "catalog.send-session-reminder";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public SessionReminderTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Theory]
    [InlineData("2027-03-04T14:00:00Z", "2027-03-03T14:00:00Z")]
    [InlineData("2027-03-04T05:00:00Z", "2027-03-03T06:00:00Z")]
    public async Task PublishedSession_GetsOneReminderADayBeforeItStartsAsync(string startsAt, string notBefore)
    {
        var session = await StoreAsync(DateTimeOffset.Parse(startsAt, CultureInfo.InvariantCulture)).ConfigureAwait(true);

        using var published = await PublishAsync(session).ConfigureAwait(true);

        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RemindersAsync().ConfigureAwait(true)).Should().ContainSingle()
            .Which.Should().Match<JobInfo>(job => job.Status == JobStatus.Pending && job.Tenant == _tenant
                && job.NotBefore == DateTimeOffset.Parse(notBefore, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task RefusedPublish_SchedulesNothingAsync()
    {
        var session = await StoreAsync(new DateTimeOffset(2027, 3, 4, 14, 0, 0, TimeSpan.Zero), published: true).ConfigureAwait(true);

        using var refused = await PublishAsync(session).ConfigureAwait(true);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOfAsync(refused).ConfigureAwait(true)).Should().Be("catalog.session.already_published");
        (await RemindersAsync().ConfigureAwait(true)).Should().BeEmpty();
    }

    [Fact]
    public async Task SessionWithoutASchedule_GetsNoneAsync()
    {
        var session = await StoreAsync(startsAt: null).ConfigureAwait(true);

        using var published = await PublishAsync(session).ConfigureAwait(true);

        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RemindersAsync().ConfigureAwait(true)).Should().BeEmpty();
    }

    [Fact]
    public async Task Reminder_RunsInTheTenantAsTheSystemActorWithThePublisherAsInitiatorAsync()
    {
        var due = DueInAnHourOrLater();
        var session = await StoreAsync(due.AddDays(1)).ConfigureAwait(true);
        using var published = await PublishAsync(session).ConfigureAwait(true);

        await RunDueAtAsync(due).ConfigureAwait(true);

        var redactor = _app.Services.GetRequiredService<IRedactorProvider>().GetRedactor(YafTaxonomy.Personal);
        var scope = ReminderScope(RemindedOf(session).Should().ContainSingle().Subject);
        (Value(scope, "yaf.tenant_id"), Value(scope, "yaf.principal"), Value(scope, "yaf.initiator")).Should().Be((
            _tenant.ToString(),
            $"system:job:{Job}",
            $"user:{redactor.Redact(_organiser.ToString(), null, CultureInfo.InvariantCulture)}"));
    }

    [Fact]
    public async Task Reminder_OfACancelledSession_SendsNothingAsync()
    {
        var due = DueInAnHourOrLater();
        var session = await StoreAsync(due.AddDays(1)).ConfigureAwait(true);
        using var published = await PublishAsync(session).ConfigureAwait(true);
        using var cancelled = await _app.CreateClient().As(_organiser, _tenant)
            .PostAsync(new Uri($"/api/v1/sessions/{session}/cancel", UriKind.Relative), null, _ct).ConfigureAwait(true);

        await RunDueAtAsync(due).ConfigureAwait(true);

        cancelled.StatusCode.Should().Be(HttpStatusCode.NoContent);
        RemindedOf(session).Should().BeEmpty();
        (await RemindersAsync().ConfigureAwait(true)).Should().ContainSingle().Which.Status.Should().Be(JobStatus.Succeeded);
    }

    [Fact]
    public async Task Reminder_PassesTheJobIdAsIdempotencyKeyAsync()
    {
        var due = DueInAnHourOrLater();
        var session = await StoreAsync(due.AddDays(1)).ConfigureAwait(true);
        using var published = await PublishAsync(session).ConfigureAwait(true);

        await RunDueAtAsync(due).ConfigureAwait(true);

        var job = (await RemindersAsync().ConfigureAwait(true)).Should().ContainSingle().Subject;
        RemindedOf(session).Should().ContainSingle()
            .Which.GetStructuredStateValue("IdempotencyKey").Should().Be(job.Id.ToString());
    }

    // The stored payload, as PostgreSQL returns jsonb: the session's id is the guid string in format D. A typed id in the job writes the same
    // text, so a reminder stored before the change is read after it (ADR-0048, follow-up 2).
    [Fact]
    public async Task Reminder_IsStoredAsTheSessionsGuidStringAsync()
    {
        var session = await StoreAsync(new DateTimeOffset(2027, 3, 4, 14, 0, 0, TimeSpan.Zero)).ConfigureAwait(true);

        using var published = await PublishAsync(session).ConfigureAwait(true);

        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await PayloadsAsync().ConfigureAwait(true)).Should().Equal($$"""{"sessionId": "{{session.Value:D}}"}""");
    }

    // A time for a reminder outside the quiet hours and at least an hour from now, so that the job is not due before the test moves the clock:
    // the host's runners take a due job by themselves.
    private DateTimeOffset DueInAnHourOrLater() => _app.Services.GetRequiredService<QuietHours>().NotBefore(_app.Clock.Now.AddHours(1));

    // Moves the collection's clock to the reminder and runs what is due. The runners measure their queues once per poll interval of the clock,
    // and readiness reports the last measurement, which a jump of the clock leaves behind with the cron occurrences it made due. So the clock
    // then moves on by poll intervals until readiness is healthy again: the tests after this one find the host as this one found it.
    private async Task RunDueAtAsync(DateTimeOffset due)
    {
        _app.Clock.SetNow(due);
        await _app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
        var poll = _app.Services.GetRequiredService<IOptions<JobsOptions>>().Value.PollInterval;
        await Eventually.Async(
            async () =>
            {
                _app.Clock.Advance(poll);
                await _app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
                using var client = _app.CreateClient();
                (await client.GetStringAsync(new Uri("/health/ready", UriKind.Relative), _ct).ConfigureAwait(true)).Should().Be("Healthy");
            },
            TimeSpan.FromSeconds(30),
            _ct).ConfigureAwait(true);
    }

    // The log records of the sample's port that reminded of the session.
    private List<FakeLogRecord> RemindedOf(SessionId session) =>
        [.. _app.Logs.GetSnapshot().Where(record => record.Id.Name == "SessionReminded"
            && record.GetStructuredStateValue("SessionId") == session.ToString())];

    // The log scope of the execution context the record was written in.
    private static IReadOnlyList<KeyValuePair<string, object?>> ReminderScope(FakeLogRecord record) =>
        record.Scopes.OfType<IReadOnlyList<KeyValuePair<string, object?>>>().Single(scope => scope.Any(pair => pair.Key == "yaf.origin"));

    private static string? Value(IReadOnlyList<KeyValuePair<string, object?>> scope, string key) =>
        scope.FirstOrDefault(pair => pair.Key == key).Value?.ToString();

    // A session of the test's tenant, stored as the organiser: a draft, or published already, and scheduled to start at startsAt.
    private async Task<SessionId> StoreAsync(DateTimeOffset? startsAt, bool published = false)
    {
        var schedule = startsAt is { } start ? Period.Create(start, start.AddHours(1)).ShouldSucceed() : null;
        var session = Session.Create(
                SessionId.New(), "Reminded", 30, SessionFormat.Talk, new Money(0m, Currency.FromCode("EUR").ShouldSucceed()), schedule)
            .ShouldSucceed();
        if (published)
        {
            session.Publish().ShouldSucceed();
        }

        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
        {
            await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return session.Id;
    }

    private async Task<HttpResponseMessage> PublishAsync(SessionId session)
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        return await client.PostAsync(new Uri($"/api/v1/sessions/{session}/publish", UriKind.Relative), null, _ct).ConfigureAwait(true);
    }

    // The reminders of the test's tenant in every status, as its organiser sees them under row-level security.
    private async Task<IReadOnlyList<JobInfo>> RemindersAsync()
    {
        IReadOnlyList<JobInfo> jobs = [];
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            jobs = await services.GetRequiredService<IJobAdmin>().ListAsync(null, int.MaxValue, _ct).ConfigureAwait(true)).ConfigureAwait(true);
        return [.. jobs.Where(job => job.Name == Job)];
    }

    // The text of the payloads of the test's tenant's reminders, read with SQL under row-level security.
    private async Task<IReadOnlyList<string>> PayloadsAsync()
    {
        IReadOnlyList<string> payloads = [];
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            payloads = await services.GetRequiredService<CatalogDbContext>().Database
                .SqlQuery<string>($"SELECT payload::text AS \"Value\" FROM yaf_jobs WHERE name = {Job}").ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return payloads;
    }

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }
}
