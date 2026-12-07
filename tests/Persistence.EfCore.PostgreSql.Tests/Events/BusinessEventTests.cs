using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.BusinessEvents;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Events;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Events;

// Business events stored in yaf_business_events with the unit of work's commit, their data redacted (05 §8, 11 §3; plan 0023, T51). Each
// test runs as the runtime role, under row-level security, for a tenant of its own, and reads what was stored in a new scope.
[Trait("Category", "Docker")]
public sealed class BusinessEventTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly CourseId _course = CourseId.New();

    [Fact]
    public async Task Record_InCommand_IsStoredWithTheCommit()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        scope.Get<IBusinessEventRecorder>().Should().BeOfType<BusinessEventRecorder<CourseContext>>();

        var result = await ExecuteAsync(scope, new BusinessEvent("course.published", _course), Result.Success());

        result.ShouldSucceed();
        var row = (await StoredAsync(host)).Should().ContainSingle().Subject;
        row.Code.Should().Be("course.published");
        row.SubjectId.Should().Be(_course.Value);
        row.Data.Should().Be("{}");
    }

    [Fact]
    public async Task Record_CommandRolledBack_StoresNothing()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);

        var result = await ExecuteAsync(scope, new BusinessEvent("course.published", _course), Result.Failure(CourseErrors.Refused.ToError()));

        result.ShouldFailWith(CourseErrors.Refused);
        (await StoredAsync(host)).Should().BeEmpty();
    }

    [Fact]
    public async Task Data_ClassifiedValues_AreRedacted()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);

        var result = await ExecuteAsync(scope, new BusinessEvent("course.enrolled", _course, new Enrolment("ada@example.org", 2)), Result.Success());

        result.ShouldSucceed();
        var row = (await StoredAsync(host)).Should().ContainSingle().Subject;
        row.Data.Should().NotContain("ada@example.org");
        using var data = JsonDocument.Parse(row.Data);
        data.RootElement.GetProperty(nameof(Enrolment.Email)).GetString().Should().NotBe("ada@example.org");
        data.RootElement.GetProperty(nameof(Enrolment.Seats)).GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Row_CarriesTheContext()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        var initiator = UserId.New();
        var context = FakeExecutionContext.ForSystem("job:enrol", _tenant, initiator);
        using var scope = host.Open(context);
        using var activity = new Activity("business-event-test");
        activity.Start();

        var result = await ExecuteAsync(scope, new BusinessEvent("course.published", _course), Result.Success());

        result.ShouldSucceed();
        var row = (await StoredAsync(host)).Should().ContainSingle().Subject;
        row.Id.Version.Should().Be(7);
        row.TenantId.Should().Be(_tenant.Value);
        row.OccurredAt.Should().Be(new TestClock().Now);
        row.Actor.Should().Be("system:job:enrol");
        row.Initiator.Should().Be($"user:{initiator.Value}");
        row.Origin.Should().Be("test");
        row.CorrelationId.Should().Be(context.CorrelationId.Value);
        row.TraceId.Should().Be(activity.TraceId.ToHexString());
    }

    [Fact]
    public async Task ContextWithoutStore_KeepsTheNoOpRecorder()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _tenant));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.Services.AddYafApplication(_ => { });

        // The note context stores no business events; the unit of work saves nothing of it.
        builder.Services.AddYafDbContext<TransactionScopeHost.NoteContext>(options => options.UseNpgsql(host.ConnectionString));
        using var services = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using var scope = services.CreateScope();
        var recorder = scope.ServiceProvider.GetRequiredService<IBusinessEventRecorder>();

        var result = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            _ =>
            {
                recorder.Record(new BusinessEvent("course.published", _course));
                return ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        (await StoredAsync(host)).Should().BeEmpty();
    }

    // Records the event in the scope's unit of work, as a command handler does, and ends the work with the result.
    private async Task<Result> ExecuteAsync(IsolationHost.Scope scope, BusinessEvent businessEvent, Result result)
    {
        var recorder = scope.Get<IBusinessEventRecorder>();
        return await scope.Get<IUnitOfWork>().ExecuteAsync(
            _ =>
            {
                recorder.Record(businessEvent);
                return ValueTask.FromResult(result);
            },
            _ct).ConfigureAwait(true);
    }

    private async Task<List<BusinessEventRow>> StoredAsync(IsolationHost host)
    {
        using var scope = host.Open(_tenant);
        return await scope.Context.BusinessEvents.AsNoTracking().ToListAsync(_ct).ConfigureAwait(true);
    }

    // The data of an enrolment: the learner's email, which is personal, and the number of seats, which is not.
    private sealed record Enrolment([property: PersonalData(PersonalDataCategory.Contact)] string Email, int Seats);
}
