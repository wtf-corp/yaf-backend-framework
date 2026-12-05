using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.UnitOfWork;

// The span of the unit of work carries the correlation id and the tenant of the scope's execution context (12 §1, §4).
[Trait("Category", "Docker")]
public sealed class UnitOfWorkSpanTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>, IDisposable
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener = new()
    {
        ShouldListenTo = source => source.Name == "YAF.Persistence.EfCore",
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    };

    [Fact]
    public async Task UnitOfWorkSpan_CarriesCorrelationIdAndTenant()
    {
        _listener.ActivityStopped = _stopped.Enqueue;
        ActivitySource.AddActivityListener(_listener);
        var connectionString = await UnitOfWorkHost.SeedAsync(postgres, _tenant, Course.Create(CourseId.New(), "Course"), _ct);
        using var host = new UnitOfWorkHost(connectionString, _tenant, new CourseChangedHandler.Reaction());
        using var scope = host.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IExecutionContextAccessor>().Current;

        // The listener is process-wide; this test's own parent activity keeps out the spans of tests running in parallel.
        ActivityTraceId traceId;
        using (var parent = new Activity(nameof(UnitOfWorkSpan_CarriesCorrelationIdAndTenant)))
        {
            traceId = parent.Start().TraceId;
            var result = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
                .ExecuteAsync(_ => ValueTask.FromResult(Result.Success()), _ct);
            result.ShouldSucceed();
        }

        var span = _stopped.Should().ContainSingle(activity => activity.TraceId == traceId && activity.OperationName == "yaf.uow").Subject;
        span.GetTagItem("yaf.correlation_id").Should().Be(context.CorrelationId.ToString());
        span.GetTagItem("yaf.tenant_id").Should().Be(_tenant.ToString());
    }

    public void Dispose() => _listener.Dispose();
}
