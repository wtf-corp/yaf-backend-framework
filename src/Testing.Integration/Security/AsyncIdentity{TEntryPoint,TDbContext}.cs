using System.Diagnostics.Metrics;
using System.Globalization;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Persistence.EfCore;
using Xunit;
using Xunit.v3;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The async identity suite (<c>15</c> §5; <c>09</c> §12 item 2; <c>06</c> §8 identity; <c>07</c> §5 item 1): a message or a job that carries
/// a user's id as initiator is handled as the service's system principal, and the user's permissions are not consulted. An event delivered to the
/// host's consumer is handled as the system principal and its effect is stamped with the initiator; the <c>[SystemOnly]</c> request the
/// consumer dispatches runs; a <c>[RequiresPermission]</c> request and a <c>[UserScoped]</c> request sent as a consumer are refused with
/// <c>core.authorization.system_actor</c>. The same holds for a job, which still runs when its scheduler has lost a permission.
/// </summary>
/// <remarks>
/// <para>
/// Each test uses a new user in a new tenant, granted <see cref="PermissionRequestPermission"/> there. The event goes in through
/// <see cref="MessagingOperations.DeliverAsync"/> with that user as initiator. The two refused requests are not sent by the host's consumer,
/// which need not send a request it has no business reason for: the suite sends them itself, with that user as initiator, where the consumer
/// runtime runs a handler, in the execution context it builds from an envelope. A host with no <c>[UserScoped]</c> request leaves
/// <see cref="UserScopedRequest"/> <see langword="null"/>, and that test is reported as skipped, never as passed.
/// </para>
/// <para>
/// The job cases need a job of the app, which a deriving class names by overriding <see cref="CreateJob"/>; without one they are reported as
/// skipped, never as passed. The job is stored in <c>yaf_jobs</c> and run by the host's own runner, and the suite reads its execution context
/// from the log records of the request it dispatches. The two refused requests are sent by the suite in the job's place, in the execution
/// context the runner builds from the job's row.
/// </para>
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class NotesAsyncIdentity(NotesApiHost host) : AsyncIdentity&lt;Program, NotesDbContext&gt;(host), IClassFixture&lt;NotesApiHost&gt;
/// {
///     protected override object PermissionRequest => new GetNoteQuery(Guid.CreateVersion7());
///     protected override Permission PermissionRequestPermission => Capabilities.Notes["view"];
///     protected override object? UserScopedRequest => new AddNoteCommand(Guid.CreateVersion7());
///     protected override IJob? CreateJob() => new ArchiveNotes();
///     protected override IIntegrationEvent CreateEvent() => new NoteAdded(Guid.CreateVersion7());
///     protected override IQueryable&lt;AggregateData&gt; EffectOf(NotesDbContext db, IIntegrationEvent integrationEvent) =>
///         db.Set&lt;NoteData&gt;().Where(note => note.Id == ((NoteAdded)integrationEvent).NoteId);
/// }
/// </code>
/// </example>
[Control("S7")]
public abstract class AsyncIdentity<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private static readonly MethodInfo s_send =
        typeof(AsyncIdentity<TEntryPoint, TDbContext>).GetMethod(nameof(SendAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app gets the event and the requests; it uses the in-memory transport.</param>
    protected AsyncIdentity(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>Gets a request of the app marked <c>[RequiresPermission]</c>, needing <see cref="PermissionRequestPermission"/>; a new one at
    /// each read.</summary>
    /// <remarks>An <c>IRequest&lt;TResult&gt;</c> whose <c>TResult</c> is a <see cref="IResult"/>. It need not succeed for its user: a
    /// request for something that does not exist will do, as long as the user passes its authorization.</remarks>
    protected abstract object PermissionRequest { get; }

    /// <summary>Gets the permission of the app's capability catalogue that <see cref="PermissionRequest"/> needs; the suite's user holds
    /// it.</summary>
    protected abstract Permission PermissionRequestPermission { get; }

    /// <summary>Gets a request of the app marked <c>[UserScoped]</c>, an <c>IRequest&lt;TResult&gt;</c> whose <c>TResult</c> is a
    /// <see cref="IResult"/>; a new one at each read, or <see langword="null"/> when the app has none.</summary>
    protected virtual object? UserScopedRequest => null;

    /// <summary>Creates a job of the app for the suite to run; a new one at each call, or <see langword="null"/>, the default, when the app has
    /// none, which skips the job cases.</summary>
    /// <remarks>The host runs jobs (<c>AddYafJobs</c>) and has the job's handler. In a tenant without any data the handler must succeed at
    /// its first attempt and dispatch at least one <c>[SystemOnly]</c> request, from whose log records the suite reads the context the job ran
    /// in.</remarks>
    /// <returns>The job, or <see langword="null"/>.</returns>
    protected virtual IJob? CreateJob() => null;

    /// <summary>Creates an integration event that a consumer of the app takes, by dispatching a <c>[SystemOnly]</c> request whose change
    /// <see cref="EffectOf"/> shows; a new one at each call.</summary>
    /// <returns>The event; its type is registered with <c>PublishEventsFrom</c>.</returns>
    protected abstract IIntegrationEvent CreateEvent();

    /// <summary>Queries the rows the app's consumer changed when it handled <paramref name="integrationEvent"/>.</summary>
    /// <param name="db">The app's context, in the event's tenant.</param>
    /// <param name="integrationEvent">The event <see cref="CreateEvent"/> created.</param>
    /// <returns>The query; empty while the event is not handled.</returns>
    protected abstract IQueryable<AggregateData> EffectOf(TDbContext db, IIntegrationEvent integrationEvent);

    /// <summary>The event, delivered with a user as initiator, is handled as the system principal, and the rows it changes are stamped with
    /// the initiator.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    [Control("S7")]
    public async Task EventIsHandledAsTheSystemPrincipalAndStampedWithTheInitiatorAsync()
    {
        var (user, tenant) = GrantedUser();
        var (integrationEvent, stamps) = await DeliverAsync(user, tenant).ConfigureAwait(false);
        if (stamps.Count == 0 || stamps.Any(stamp => stamp != (user.Value, user.Value)))
        {
            throw new YafAssertionException(
                $"Expected the rows {integrationEvent.GetType().Name} changed to be created and modified by its initiator; got {stamps.Count} " +
                $"row(s), {stamps.Count(stamp => stamp != (user.Value, user.Value))} stamped with another principal.");
        }

        var principals = HandlerPrincipals(tenant);
        if (principals.Count == 0 || principals.Any(principal => principal?.StartsWith("system:", StringComparison.Ordinal) != true))
        {
            throw new YafAssertionException(
                $"Expected the app's log records of handling {integrationEvent.GetType().Name} to name a system principal; got " +
                $"[{string.Join(", ", principals.Select(principal => principal?.Split(':')[0]))}].");
        }
    }

    /// <summary>The <c>[SystemOnly]</c> request that the consumer dispatches for the event runs: its effect is there.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public async Task SystemOnlyRequestOfTheConsumerRunsAsync()
    {
        var (user, tenant) = GrantedUser();
        var (integrationEvent, stamps) = await DeliverAsync(user, tenant).ConfigureAwait(false);
        if (stamps.Count == 0)
        {
            throw new YafAssertionException(
                $"Expected the consumer of {integrationEvent.GetType().Name} to change rows through its [SystemOnly] request; EffectOf found none.");
        }
    }

    /// <summary>The <c>[RequiresPermission]</c> request, sent as a consumer with a user who holds its permission as initiator, is refused with
    /// <c>core.authorization.system_actor</c>: the initiator's permission is not consulted.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public async Task PermissionRequestAsAConsumerIsRefusedAsync()
    {
        var (user, tenant) = GrantedUser();
        await PassesForItsUserAsync(user, tenant).ConfigureAwait(false);
        await RefusedAsConsumerAsync(PermissionRequest, user, tenant).ConfigureAwait(false);
    }

    /// <summary>The <c>[UserScoped]</c> request, sent as a consumer with a user as initiator, is refused with
    /// <c>core.authorization.system_actor</c>; skipped when the app has no such request.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task UserScopedRequestAsAConsumerIsRefusedAsync()
    {
        // The skip is xUnit v3's dynamic skip contract, which Assert.Skip uses too: this package references no assertion library.
        var request = UserScopedRequest ?? throw new InvalidOperationException(
            $"{DynamicSkipToken.Value}The app has no [UserScoped] request (UserScopedRequest is null), so none can be sent as a consumer.");
        var (user, tenant) = GrantedUser();
        return RefusedAsConsumerAsync(request, user, tenant);
    }

    /// <summary>The job of <see cref="CreateJob"/>, scheduled by a user, runs as the system principal <c>job:&lt;name&gt;</c> with that user as
    /// initiator; skipped without a job.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    [Control("S7")]
    public async Task JobRunsAsTheSystemPrincipalWithTheSchedulerAsInitiatorAsync()
    {
        var job = RequiredJob();
        var (user, tenant) = GrantedUser();
        await ScheduleAsync(job, user, tenant).ConfigureAwait(false);
        await RanAsTheSystemAsync(job, user, tenant).ConfigureAwait(false);
    }

    /// <summary>A job whose scheduler loses <see cref="PermissionRequestPermission"/> before it starts still runs, as the system principal;
    /// skipped without a job.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public async Task JobOfAUserWhoLostThePermissionStillRunsAsync()
    {
        var job = RequiredJob();
        var (user, tenant) = GrantedUser();
        await PassesForItsUserAsync(user, tenant).ConfigureAwait(false);

        // Revoked before the commit that makes the job visible to the runners, so no run can begin before the revocation.
        await ScheduleAsync(job, user, tenant, () =>
        {
            _factory.Auth.User(user).InTenant(tenant).Revoke(PermissionRequestPermission);
            _factory.Services.GetRequiredService<IPrivilegeCacheInvalidator>().Evict(user);
        }).ConfigureAwait(false);
        if (await AuthorizationCodeAsync(user, tenant).ConfigureAwait(false) is var code && code != AuthorizationErrors.Forbidden.Code)
        {
            throw new YafAssertionException(
                $"Expected {PermissionRequest.GetType().Name} to be refused with {AuthorizationErrors.Forbidden.Code} once its permission was revoked; " +
                $"got '{code ?? "no refusal"}'.");
        }

        await RanAsTheSystemAsync(job, user, tenant).ConfigureAwait(false);
    }

    /// <summary>The <c>[UserScoped]</c> request, sent from the job with its scheduler as initiator, is refused with
    /// <c>core.authorization.system_actor</c>; skipped without a job and when the app has no such request.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public async Task UserScopedRequestFromAJobIsRefusedAsync()
    {
        var job = RequiredJob();
        var request = UserScopedRequest ?? throw new InvalidOperationException(
            $"{DynamicSkipToken.Value}The app has no [UserScoped] request (UserScopedRequest is null), so none can be sent from a job.");
        var (user, tenant) = GrantedUser();
        await RefusedFromJobAsync(request, job, await RowAsync(job, user, tenant).ConfigureAwait(false)).ConfigureAwait(false);
    }

    /// <summary>The <c>[RequiresPermission]</c> request, sent from the job of a user who holds its permission, is refused with
    /// <c>core.authorization.system_actor</c>; skipped without a job.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public async Task PermissionRequestFromAJobIsRefusedAsync()
    {
        var job = RequiredJob();
        var (user, tenant) = GrantedUser();
        await PassesForItsUserAsync(user, tenant).ConfigureAwait(false);
        await RefusedFromJobAsync(PermissionRequest, job, await RowAsync(job, user, tenant).ConfigureAwait(false)).ConfigureAwait(false);
    }

    /// <summary>The <c>[SystemOnly]</c> request that the job dispatches runs; skipped without a job.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public async Task SystemOnlyRequestFromAJobRunsAsync()
    {
        var job = RequiredJob();
        var (user, tenant) = GrantedUser();
        await ScheduleAsync(job, user, tenant).ConfigureAwait(false);
        await RanAsTheSystemAsync(job, user, tenant).ConfigureAwait(false);
        var systemOnly = _factory.Services.GetRequiredService<ApplicationRegistrations>().Registries.SelectMany(registry => registry.HandledRequests)
            .Select(RequestAccess.Of).Where(access => access.Marker is SystemOnlyAttribute).Select(access => access.Name).ToHashSet(StringComparer.Ordinal);
        if (!_factory.Logs.GetSnapshot().Any(record => record.Id.Id == TelemetryCatalog.Handled
            && systemOnly.Contains(record.GetStructuredStateValue("RequestName") ?? string.Empty) && Scopes(record, tenant, JobExecution.Origin).Any()))
        {
            throw new YafAssertionException($"Expected {job.GetType().Name} to dispatch a [SystemOnly] request that succeeds; the app's log records show none.");
        }
    }

    /// <summary>A job's row that names another user as initiator, one who holds <see cref="PermissionRequestPermission"/>, runs as the system
    /// principal, and the <c>[RequiresPermission]</c> request sent from it is refused with <c>core.authorization.system_actor</c>; skipped
    /// without a job.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    [Control("S7")]
    public async Task JobRowNamingAnotherUserGainsNoneOfTheirRightsAsync()
    {
        var job = RequiredJob();
        var (other, tenant) = GrantedUser();
        await PassesForItsUserAsync(other, tenant).ConfigureAwait(false);
        var row = await RowAsync(job, other, tenant).ConfigureAwait(false);

        // Stored by a user without any permission, past the scheduler, which would name that user.
        await InUnitOfWorkAsync(UserId.New(), tenant, services => services.GetRequiredService<IJobStore>().TryAdd(row)).ConfigureAwait(false);
        await RanAsTheSystemAsync(job, other, tenant).ConfigureAwait(false);

        // Last, since the suite's own run leaves log records of the same principal and initiator.
        await RefusedFromJobAsync(PermissionRequest, job, row).ConfigureAwait(false);
    }

    private IJob RequiredJob() => CreateJob() ?? throw new InvalidOperationException(
        $"{DynamicSkipToken.Value}The suite has no job of the app (CreateJob gives null), so its job cases cannot run.");

    // The code PermissionRequest is refused authorization with when the user sends it; null when it passes.
    private async Task<string?> AuthorizationCodeAsync(UserId user, TenantId tenant)
    {
        Result own = default;
        await _factory.SeedAsync(tenant, Principal.User(user), async services =>
            own = await Send(services, PermissionRequest, TestContext.Current.CancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        return own.Errors.FirstOrDefault(error => error.Code.StartsWith("core.authorization.", StringComparison.Ordinal))?.Code;
    }

    private async Task PassesForItsUserAsync(UserId user, TenantId tenant)
    {
        if (await AuthorizationCodeAsync(user, tenant).ConfigureAwait(false) is { } refused)
        {
            throw new YafAssertionException(
                $"Expected {PermissionRequest.GetType().Name} to pass authorization for a user who holds {PermissionRequestPermission.Feature}." +
                $"{PermissionRequestPermission.Name}; got '{refused}'. PermissionRequestPermission must be the permission it requires.");
        }
    }

    private Task InUnitOfWorkAsync(UserId user, TenantId tenant, Action<IServiceProvider> work) =>
        _factory.SeedAsync(tenant, Principal.User(user), async services => await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            _ =>
            {
                work(services);
                return ValueTask.FromResult(Result.Success());
            },
            TestContext.Current.CancellationToken).ConfigureAwait(false));

    // Schedules the job as the user, as a command's handler does; beforeCommit runs while no runner can see the job yet.
    private Task ScheduleAsync(IJob job, UserId user, TenantId tenant, Action? beforeCommit = null) => InUnitOfWorkAsync(user, tenant, services =>
    {
        services.GetRequiredService<IJobScheduler>().Schedule(job);
        beforeCommit?.Invoke();
    });

    // A due row of the job that names the initiator, as the scheduler writes one; not stored.
    private async Task<StoredJob> RowAsync(IJob job, UserId initiator, TenantId tenant)
    {
        if (!_factory.Services.GetRequiredService<JobRegistry>().TryFind(job.GetType(), out var entry))
        {
            throw new InvalidOperationException($"The host has no handler of job type {job.GetType()}, which CreateJob gives.");
        }

        var id = JobId.New();
        var payload = _factory.Services.GetRequiredService<JobPayloadSerializer>().Write(job, entry.Name);
        var scope = _factory.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            payload = scope.ServiceProvider.GetRequiredService<JobPayloadProtection>().Stored(entry, id, tenant, payload);
        }

        return new StoredJob(id, tenant, entry.Name, "default", payload, CorrelationId.New(), 1, _factory.Clock.Now)
        {
            Initiator = new PrincipalRef(PrincipalKind.User, initiator),
        };
    }

    // Runs what is due, then expects the tenant's one job to have succeeded as the system principal with the user as initiator. The host's
    // runner may have run it already, so the job's row is read, not the number of runs.
    private async Task RanAsTheSystemAsync(IJob job, UserId initiator, TenantId tenant)
    {
        var ct = TestContext.Current.CancellationToken;
        await _factory.Jobs.RunDueAsync(ct).ConfigureAwait(false);
        IReadOnlyList<JobInfo> jobs = [];
        await _factory.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            jobs = await services.GetRequiredService<IJobAdmin>().ListAsync(null, int.MaxValue, ct).ConfigureAwait(false)).ConfigureAwait(false);
        var name = job.GetType().GetCustomAttribute<JobAttribute>()!.Name;
        if (jobs.Where(info => info.Name == name).ToList() is not [{ Status: JobStatus.Succeeded }])
        {
            throw new YafAssertionException(
                $"Expected one job {name} in the tenant, succeeded; got [{string.Join(", ", jobs.Select(info => $"{info.Name} {info.Status} {info.LastError}"))}].");
        }

        // The log scope holds a user's id redacted, so the expected one is redacted by the app too; unlike ids give unlike hashes.
        var redactor = _factory.Services.GetRequiredService<IRedactorProvider>().GetRedactor(YafTaxonomy.Personal);
        var expected = ($"system:job:{name}", $"user:{redactor.Redact(initiator.ToString(), null, CultureInfo.InvariantCulture)}");
        var contexts = _factory.Logs.GetSnapshot().SelectMany(record => Scopes(record, tenant, JobExecution.Origin))
            .Select(scope => (Value(scope, "yaf.principal"), Value(scope, "yaf.initiator"))).Distinct().ToList();
        if (!contexts.Contains(expected) || contexts.Any(context => context.Item1?.StartsWith("system:", StringComparison.Ordinal) != true))
        {
            throw new YafAssertionException(
                $"Expected the app's log records of running {name} to name the principal and initiator {expected}; got [{string.Join(", ", contexts)}].");
        }
    }

    // Sends the request from the job, where the runner runs the job's handler, and expects core.authorization.system_actor.
    private async Task RefusedFromJobAsync(object request, IJob job, StoredJob row)
    {
        var probe = new JobProbe((services, ct) => Send(services, request, ct));
        var outcome = await probe.RunAsync(_factory.Services, job.GetType(), row, TestContext.Current.CancellationToken).ConfigureAwait(false);
        if (probe.Result is not { } result)
        {
            throw new YafAssertionException($"Expected {request.GetType().Name} to be sent from {row.Name}; the run ended with {outcome.LastError}.");
        }

        if (result.IsSuccess || result.FirstError.Code != AuthorizationErrors.SystemActor.Code)
        {
            throw new YafAssertionException(
                $"Expected {request.GetType().Name}, sent from {row.Name} with a user as initiator, to be refused with {AuthorizationErrors.SystemActor.Code}; " +
                $"got {(result.IsSuccess ? "success" : $"'{result.FirstError.Code}'")}.");
        }
    }

    // A new user, granted PermissionRequestPermission in a new tenant.
    private (UserId User, TenantId Tenant) GrantedUser()
    {
        var (user, tenant) = (UserId.New(), _factory.NewTenant());
        _factory.Auth.User(user).InTenant(tenant).With(PermissionRequestPermission);
        return (user, tenant);
    }

    // Delivers a new event with the user as initiator, waits until the app is idle, and reads the stamps of the rows it changed.
    private async Task<(IIntegrationEvent Event, List<(Guid CreatedBy, Guid ModifiedBy)> Stamps)> DeliverAsync(UserId user, TenantId tenant)
    {
        var ct = TestContext.Current.CancellationToken;
        var integrationEvent = CreateEvent();
        var deadLetters = _factory.Messaging.DeadLetters.Count;
        await _factory.Messaging.DeliverAsync(integrationEvent, tenant, new PrincipalRef(PrincipalKind.User, user), ct: ct).ConfigureAwait(false);
        await _factory.Messaging.WaitForIdleAsync(ct).ConfigureAwait(false);
        if (_factory.Messaging.DeadLetters.Skip(deadLetters).FirstOrDefault() is { } letter)
        {
            throw new YafAssertionException($"Expected {integrationEvent.GetType().Name} to be handled; {letter.Consumer} dead-lettered it: {letter.Reason}");
        }

        List<(Guid, Guid)> stamps = [];
        await _factory.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            var rows = await EffectOf(services.GetRequiredService<TDbContext>(), integrationEvent)
                .Select(row => new { row.CreatedBy, row.ModifiedBy }).ToListAsync(ct).ConfigureAwait(false);
            stamps = [.. rows.Select(row => (row.CreatedBy, row.ModifiedBy))];
        }).ConfigureAwait(false);
        return (integrationEvent, stamps);
    }

    // The principals of the log scopes the consumer runtime opened in the tenant: actor of each context built from an envelope there.
    private List<string?> HandlerPrincipals(TenantId tenant) =>
    [
        .. _factory.Logs.GetSnapshot().SelectMany(record => Scopes(record, tenant, ConsumerContext.Origin))
            .Select(scope => Value(scope, "yaf.principal")).Distinct(),
    ];

    // The log scopes of a record that an execution context of the origin opened in the tenant.
    private static IEnumerable<IReadOnlyList<KeyValuePair<string, object?>>> Scopes(FakeLogRecord record, TenantId tenant, string origin) =>
        record.Scopes.OfType<IReadOnlyList<KeyValuePair<string, object?>>>()
            .Where(scope => Value(scope, "yaf.tenant_id") == tenant.ToString() && Value(scope, "yaf.origin") == origin);

    // Sends the request where the consumer runtime runs a handler, with the user as initiator, and expects core.authorization.system_actor.
    private async Task RefusedAsConsumerAsync(object request, UserId user, TenantId tenant)
    {
        var result = await new ConsumerProbe(_factory.Services)
            .RunAsync(tenant, new PrincipalRef(PrincipalKind.User, user), (services, ct) => Send(services, request, ct), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        if (result.IsSuccess || result.FirstError.Code != AuthorizationErrors.SystemActor.Code)
        {
            throw new YafAssertionException(
                $"Expected {request.GetType().Name}, sent as a consumer with a user as initiator, to be refused with {AuthorizationErrors.SystemActor.Code}; " +
                $"got {(result.IsSuccess ? "success" : $"'{result.FirstError.Code}'")}.");
        }
    }

    private static string? Value(IReadOnlyList<KeyValuePair<string, object?>> scope, string key) =>
        scope.FirstOrDefault(pair => pair.Key == key).Value?.ToString();

    // Dispatches a request given as object through the scope's dispatcher: SendAsync is generic over the request's result type.
    private static ValueTask<Result> Send(IServiceProvider services, object request, CancellationToken ct)
    {
        var resultType = request.GetType().GetInterfaces()
            .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IRequest<>))
            .Select(type => type.GetGenericArguments()[0]).FirstOrDefault(type => typeof(IResult).IsAssignableFrom(type))
            ?? throw new InvalidOperationException($"{request.GetType()} is no IRequest<TResult> whose TResult is a Result or a Result<T>.");
        return (ValueTask<Result>)s_send.MakeGenericMethod(resultType).Invoke(null, [services.GetRequiredService<IDispatcher>(), request, ct])!;
    }

    private static async ValueTask<Result> SendAsync<TResult>(IDispatcher dispatcher, IRequest<TResult> request, CancellationToken ct)
        where TResult : IResult
    {
        var outcome = await dispatcher.SendAsync(request, ct).ConfigureAwait(false);
        return outcome.IsSuccess ? Result.Success() : Result.Failure(outcome.Errors);
    }
}

// Runs work in the place of a job's handler, through the runner's own JobExecution: its scope, the execution context it builds from the row
// and its pipeline. The work's unit of work is always rolled back and the row is not settled, so it need not be stored.
file sealed class JobProbe(Func<IServiceProvider, CancellationToken, ValueTask<Result>> work)
{
    private readonly Func<IServiceProvider, CancellationToken, ValueTask<Result>> _work = work;

    public Result? Result { get; private set; }

    public ValueTask<JobOutcome> RunAsync(IServiceProvider services, Type jobType, StoredJob row, CancellationToken ct)
    {
        var registry = new JobRegistry();
        registry.Add((JobHandlerRegistration)typeof(JobHandlerRegistration).GetMethod(nameof(JobHandlerRegistration.Create))!
            .MakeGenericMethod(jobType, typeof(Handler)).Invoke(null, null)!);
        return new JobExecution(new Scopes(services.GetRequiredService<IServiceScopeFactory>(), this), registry,
            services.GetRequiredService<JobPayloadSerializer>(), services.GetRequiredService<IMeterFactory>()).RunAsync(row, ct);
    }

    private sealed class Handler(JobProbe probe, IServiceProvider services) : IJobHandler<IJob>
    {
        public async ValueTask<Result> HandleAsync(IJob job, JobContext context, CancellationToken ct)
        {
            probe.Result = await probe._work(services, ct).ConfigureAwait(false);
            return Core.Results.Result.Failure(JobErrors.Abandon.ToError());
        }
    }

    // The host's scopes, which also give the probe's handler.
    private sealed class Scopes(IServiceScopeFactory scopes, JobProbe probe) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new Scope(scopes.CreateAsyncScope(), probe);
    }

    private sealed class Scope(AsyncServiceScope scope, JobProbe probe) : IServiceScope, IServiceProvider, IAsyncDisposable
    {
        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType) =>
            serviceType == typeof(Handler) ? new Handler(probe, scope.ServiceProvider) : scope.ServiceProvider.GetService(serviceType);

        public void Dispose() => scope.Dispose();

        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }
}
