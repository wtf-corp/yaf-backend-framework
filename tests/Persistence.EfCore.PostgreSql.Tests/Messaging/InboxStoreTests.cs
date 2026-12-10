using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging;

// The stores of UseInbox on the test model, as the runtime role (06 §4 step 4, §6; plan 0027, T31): the inbox row goes in behind a savepoint
// of the handler's transaction; a dead letter in a transaction of its own, in the scope it is called in, one without a tenant with the empty
// tenant id, which only an elevated scope may write and see (owner's option (a) of 2026-12-09).
[Trait("Category", "Docker")]
public sealed class InboxStoreTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Consumer = "courses.enrol";
    private const string Other = "courses.other";
    private static readonly DateTimeOffset s_deadAt = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly MessageId _message = MessageId.New();
    private string? _database;

    [Fact]
    public async Task TryRecord_SecondTime_ReturnsFalseAndTheTransactionGoesOn()
    {
        using var scope = await OpenAsync(Tenant());

        var recorded = await InUnitOfWorkAsync(scope, async token => (
            await RecordAsync(scope, Consumer, token).ConfigureAwait(true),
            await RecordAsync(scope, Consumer, token).ConfigureAwait(true),
            await RecordAsync(scope, Other, token).ConfigureAwait(true)));

        recorded.Should().Be((true, false, true));
        (await RowsAsync<InboxRow>(Tenant())).Should().HaveCount(2);
    }

    [Fact]
    public async Task TryRecord_FirstTime_ReturnsTrue()
    {
        using var scope = await OpenAsync(Tenant());

        var recorded = await InUnitOfWorkAsync(scope, token => RecordAsync(scope, Consumer, token));

        recorded.Should().BeTrue();
        (await RowsAsync<InboxRow>(Tenant())).Should().ContainSingle().Which.Should()
            .BeEquivalentTo(new { Consumer, MessageId = _message.Value, TenantId = _tenant.Value });
    }

    [Fact]
    public async Task TryRecord_SameMessageOtherConsumer_ReturnsTrue()
    {
        using var scope = await OpenAsync(Tenant());
        await InUnitOfWorkAsync(scope, token => RecordAsync(scope, Consumer, token));

        var recorded = await InUnitOfWorkAsync(scope, token => RecordAsync(scope, Other, token));

        recorded.Should().BeTrue();
    }

    [Fact]
    public async Task RolledBackUnitOfWork_LeavesNoInboxRow()
    {
        using var scope = await OpenAsync(Tenant());

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                await RecordAsync(scope, Consumer, token).ConfigureAwait(true);
                return Result.Failure(CourseErrors.Refused.ToError());
            },
            _ct);

        result.ShouldFailWith(CourseErrors.Refused);
        (await RowsAsync<InboxRow>(Tenant())).Should().BeEmpty();
    }

    [Fact]
    public async Task TwoConcurrentDeliveries_RecordOnce()
    {
        using var first = await OpenAsync(Tenant());
        using var second = await OpenAsync(Tenant());
        var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var recorded = await Task.WhenAll(DeliverAsync(first, firstReady, secondReady), DeliverAsync(second, secondReady, firstReady));

        recorded.Should().BeEquivalentTo([true, false]);
        (await RowsAsync<InboxRow>(Tenant())).Should().ContainSingle();
    }

    [Fact]
    public async Task TryRecord_OutsideAUnitOfWork_Throws()
    {
        using var scope = await OpenAsync(Tenant());

        var record = () => RecordAsync(scope, Consumer, _ct).AsTask();

        await record.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task DeadLetter_IsStoredWithItsReasonInATransactionOfItsOwn()
    {
        using var scope = await OpenAsync(Tenant());

        await scope.DeadLetters.AddAsync(DeadLetter(_tenant), _ct);

        scope.Context.Database.CurrentTransaction.Should().BeNull();
        (await RowsAsync<InboxDeadRow>(Tenant())).Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            TenantId = _tenant.Value, Consumer, MessageId = (Guid?)_message.Value, Type = "courses.enrolled.v1", Reason = "Messaging.Poison",
            Envelope = "{}", DeliveryCount = 5, DeadAt = s_deadAt,
        });
    }

    [Fact]
    public async Task DeadLetterWithoutATenant_UnderAnElevation_IsStoredWithTheEmptyTenantId()
    {
        await StoreTenantlessAsync();

        var row = (await RowsAsync<InboxDeadRow>(System(), elevated: true)).Should().ContainSingle().Subject;

        // The NUL byte, which a PostgreSQL text cannot hold, and the byte that is not UTF-8 are both stored as U+FFFD.
        (row.TenantId, row.MessageId, row.Type, row.Envelope).Should().Be((Guid.Empty, (Guid?)null, (string?)null, "{��}"));
    }

    [Fact]
    public async Task DeadLetterWithoutATenant_WithoutElevation_IsRefusedByThePolicy()
    {
        using var scope = await OpenAsync(Tenant());

        var add = () => scope.DeadLetters.AddAsync(DeadLetter(null), _ct).AsTask();

        (await add.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    [Control("S4")]
    public async Task TenantlessDeadLetter_IsNotVisibleToAnyTenantScope()
    {
        await StoreTenantlessAsync();
        using var scope = await OpenAsync(Tenant());

        var filtered = await scope.Context.InboxDead.CountAsync(_ct);
        var raw = await scope.Context.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM yaf_inbox_dead").SingleAsync(_ct);

        (filtered, raw).Should().Be((0, 0L));
    }

    [Fact]
    public async Task TenantlessDeadLetter_IsVisibleUnderAnElevation()
    {
        await StoreTenantlessAsync();

        var rows = await RowsAsync<InboxDeadRow>(System(), elevated: true);

        rows.Should().ContainSingle().Which.TenantId.Should().Be(Guid.Empty);
    }

    [Fact]
    public async Task DeadLetterWithATenant_GoesThroughTheChangeTrackerAndTheInterceptor()
    {
        using var scope = await OpenAsync(Tenant());

        var add = () => scope.DeadLetters.AddAsync(DeadLetter(TenantId.New()), _ct).AsTask();

        await add.Should().ThrowAsync<InvalidOperationException>();
        scope.Events.Should().ContainSingle().Which.Type.Should().Be(SecurityEventTypes.TenantViolation);
    }

    [Fact]
    public async Task TrackedRowWithoutATenant_UnderAnElevation_IsStillRefused()
    {
        using var scope = await OpenAsync(System());
        scope.Context.InboxDead.Add(new InboxDeadRow { Id = Guid.CreateVersion7(), Consumer = Consumer, Reason = "Envelope.Unreadable" });

        var save = async () =>
        {
            await using (await scope.ElevateAsync().ConfigureAwait(true))
            {
                await scope.Context.SaveChangesAsync(_ct).ConfigureAwait(true);
            }
        };

        await save.Should().ThrowAsync<InvalidOperationException>();
    }

    private static FakeExecutionContext System() => FakeExecutionContext.ForSystem("inbox-dead-letter", TenantId.New()).WithoutTenant();

    private static async Task<T> InUnitOfWorkAsync<T>(Scope scope, Func<CancellationToken, ValueTask<T>> work)
    {
        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token => Result.Success(await work(token).ConfigureAwait(true)), TestContext.Current.CancellationToken).ConfigureAwait(true);
        return result.ShouldSucceed();
    }

    private ValueTask<bool> RecordAsync(Scope scope, string consumer, CancellationToken ct)
        => scope.Get<IInboxStore>().TryRecordAsync(consumer, _message, ct);

    // Records the message in a unit of work of the scope once the other delivery's transaction is open too.
    private Task<bool> DeliverAsync(Scope scope, TaskCompletionSource ready, TaskCompletionSource other)
        => InUnitOfWorkAsync(scope, async token =>
        {
            ready.SetResult();
            await other.Task.WaitAsync(token).ConfigureAwait(true);
            return await RecordAsync(scope, Consumer, token).ConfigureAwait(true);
        });

    private FakeExecutionContext Tenant() => FakeExecutionContext.ForUser(UserId.New(), _tenant);

    private DeadLetteredMessage DeadLetter(TenantId? tenant) =>
        new(Consumer, "Messaging.Poison", "{}"u8.ToArray(), 5, s_deadAt) { MessageId = _message, Type = "courses.enrolled.v1", TenantId = tenant };

    // Stores, under the consumer's standing elevation, a dead letter whose envelope cannot be read: a NUL byte and a byte that is not UTF-8.
    private async Task StoreTenantlessAsync()
    {
        using var scope = await OpenAsync(System()).ConfigureAwait(true);
        await using (await scope.ElevateAsync().ConfigureAwait(true))
        {
            var unreadable = new DeadLetteredMessage(Consumer, "Envelope.Unreadable", new byte[] { 0x7B, 0x00, 0xFF, 0x7D }, 1, s_deadAt);
            await scope.DeadLetters.AddAsync(unreadable, _ct).ConfigureAwait(true);
        }
    }

    // The rows a scope of the context sees, elevated or not.
    private async Task<List<TRow>> RowsAsync<TRow>(FakeExecutionContext context, bool elevated = false)
        where TRow : class
    {
        using var scope = await OpenAsync(context).ConfigureAwait(true);
        var elevation = elevated ? await scope.ElevateAsync().ConfigureAwait(true) : null;
        await using (elevation)
        {
            return await scope.Context.Set<TRow>().AsNoTracking().ToListAsync(_ct).ConfigureAwait(true);
        }
    }

    // A scope of a host with the course context and UseInbox, on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync(FakeExecutionContext context)
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"inbox_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
            .RuntimeConnectionString;
        return new Scope(_database, context);
    }

    // Also the scope's security event recorder, which keeps what is recorded.
    private sealed class Scope : IDisposable, ISecurityEventRecorder
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;
        private readonly ConcurrentQueue<SecurityEvent> _events = new();

        public Scope(string connectionString, FakeExecutionContext context)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
            builder.Services.AddSingleton<IExecutionContextAccessor>(context);
            builder.Services.AddSingleton(new TestClock().TimeProvider);
            builder.Services.AddSingleton<ISecurityEventRecorder>(this);
            builder.Services.AddYafApplication(_ => { });
            TestKeys.AddTo(builder);
            builder.AddYafPostgres<CourseContext>("courses");
            builder.AddYafMessaging(messaging => messaging.UseInbox<CourseContext>());
            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = Get<CourseContext>();
        }

        public CourseContext Context { get; }

        public IDeadLetterStore DeadLetters => Get<IDeadLetterStore>();

        public IReadOnlyList<SecurityEvent> Events => [.. _events];

        public void Record(SecurityEvent securityEvent) => _events.Enqueue(securityEvent);

        public T Get<T>()
            where T : notnull
            => _scope.ServiceProvider.GetRequiredService<T>();

        public ValueTask<IAsyncDisposable> ElevateAsync() =>
            Get<ITenantElevation>().CrossTenantAsync("inbox-dead-letter", TestContext.Current.CancellationToken);

        public void Dispose()
        {
            _scope.Dispose();
            _services.Dispose();
        }
    }
}
