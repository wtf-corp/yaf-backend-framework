using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Persistence.EfCore;
using Xunit;
using Xunit.v3;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The async identity suite, its message part (<c>15</c> §5; <c>09</c> §12 item 2; <c>06</c> §8 identity): a message that carries a user's
/// id as initiator is handled as the service's system principal, and the user's permissions are not consulted. An event delivered to the
/// host's consumer is handled as the system principal and its effect is stamped with the initiator; the <c>[SystemOnly]</c> request the
/// consumer dispatches runs; a <c>[RequiresPermission]</c> request and a <c>[UserScoped]</c> request sent as a consumer are refused with
/// <c>core.authorization.system_actor</c>.
/// </summary>
/// <remarks>
/// Each test uses a new user in a new tenant, granted <see cref="PermissionRequestPermission"/> there. The event goes in through
/// <see cref="MessagingOperations.DeliverAsync"/> with that user as initiator. The two refused requests are not sent by the host's consumer,
/// which need not send a request it has no business reason for: the suite sends them itself, with that user as initiator, where the consumer
/// runtime runs a handler, in the execution context it builds from an envelope. A host with no <c>[UserScoped]</c> request leaves
/// <see cref="UserScopedRequest"/> <see langword="null"/>, and that test is reported as skipped, never as passed. The job part of the suite
/// comes with the jobs.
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
        var ct = TestContext.Current.CancellationToken;
        var (user, tenant) = GrantedUser();
        Result own = default;
        await _factory.SeedAsync(tenant, Principal.User(user), async services => own = await Send(services, PermissionRequest, ct).ConfigureAwait(false))
            .ConfigureAwait(false);
        if (own.Errors.FirstOrDefault(error => error.Code.StartsWith("core.authorization.", StringComparison.Ordinal)) is { } refused)
        {
            throw new YafAssertionException(
                $"Expected {PermissionRequest.GetType().Name} to pass authorization for a user who holds {PermissionRequestPermission.Feature}." +
                $"{PermissionRequestPermission.Name}; got '{refused.Code}'. PermissionRequestPermission must be the permission it requires.");
        }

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
        .. _factory.Logs.GetSnapshot().SelectMany(record => record.Scopes).OfType<IReadOnlyList<KeyValuePair<string, object?>>>()
            .Where(scope => Value(scope, "yaf.tenant_id") == tenant.ToString() && Value(scope, "yaf.origin") == ConsumerContext.Origin)
            .Select(scope => Value(scope, "yaf.principal")).Distinct(),
    ];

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
