using System.Diagnostics.Metrics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using YAF.Application.Context;
using YAF.Application.Idempotency;
using YAF.Application.Telemetry;
using YAF.Core.Results;

namespace YAF.Application.Pipeline;

/// <summary>
/// The idempotency step, inside the unit of work (<c>04</c> §3 row 8, §6): for a command marked <see cref="IdempotentAttribute"/> sent with
/// a key, claims the key in <see cref="IIdempotencyStore"/>, returns the stored success without the handler, or stores the handler's success
/// so that it commits with the change.
/// </summary>
/// <remarks>
/// Any other request, and a marked command without a key, go straight on. A key without a tenant fails with
/// <see cref="IdempotencyErrors.TenantRequired"/>, a key held by another transaction with <see cref="IdempotencyErrors.InProgress"/>, a key
/// stored for another request name or payload hash with <see cref="IdempotencyErrors.KeyReused"/> (<c>yaf.idempotency.conflicts</c>); a
/// replay counts in <c>yaf.idempotency.replayed</c>. The payload hash is the SHA-256 of the actor's kind and id and the request as JSON
/// (camelCase, enums as strings). A failure is not stored: the unit of work rolls it back.
/// </remarks>
internal sealed class IdempotencyMiddleware<TRequest, TResult> : IRequestMiddleware<TRequest, TResult>
    where TRequest : IRequest<TResult>
    where TResult : IResult
{
    private static readonly bool s_marked = typeof(TRequest).IsDefined(typeof(IdempotentAttribute), inherit: false);
    private static readonly string s_requestName = TelemetryMiddleware.RequestName(typeof(TRequest));
    private static readonly KeyValuePair<string, object?> s_nameTag = new("yaf.request.name", s_requestName);

    // The T of a Result<T>; null for a Result, which has no value to store.
    private static readonly Type? s_valueType = typeof(TResult).IsGenericType && typeof(TResult).GetGenericTypeDefinition() == typeof(Result<>)
        ? typeof(TResult).GetGenericArguments()[0]
        : null;

    private static readonly string s_classification = IdempotencyStartupCheck.HighestClassification(s_valueType);
    private static readonly JsonSerializerOptions s_json = CreateJsonOptions();

    private readonly IExecutionContextAccessor _accessor;
    private readonly IIdempotencyStore? _store;
    private readonly Meter _meter;
    private readonly Counter<long> _replayed;
    private readonly Counter<long> _conflicts;

    /// <summary>Creates the middleware; the dispatcher creates it per request from the scope.</summary>
    /// <param name="accessor">The execution context, for the key, the tenant and the actor.</param>
    /// <param name="meterFactory">The factory of meter <c>YAF.Application</c>.</param>
    /// <param name="store">The store of the keys; a host without an idempotent command needs none.</param>
    public IdempotencyMiddleware(IExecutionContextAccessor accessor, IMeterFactory meterFactory, IIdempotencyStore? store = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(meterFactory);
        _accessor = accessor;
        _store = store;
        _meter = TelemetryMiddleware.CreateMeter(meterFactory);
        _replayed = _meter.CreateCounter<long>(TelemetryCatalog.IdempotencyReplayedMetric, description: "Results of idempotent commands replayed.");
        _conflicts = _meter.CreateCounter<long>(TelemetryCatalog.IdempotencyConflictsMetric, description: "Idempotency keys refused as reused.");
    }

    /// <summary>Replays, refuses, or runs and stores a marked command sent with a key; runs any other request.</summary>
    /// <param name="request">The request.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The stored success, a refusal, or the result of <paramref name="next"/>.</returns>
    public async ValueTask<TResult> InvokeAsync(TRequest request, RequestDelegate<TResult> next, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (!s_marked || request is not ICommand<TResult> || _accessor.Current is not { IdempotencyKey: { } key } context)
        {
            return await next(ct).ConfigureAwait(false);
        }

        if (context.TenantId is not { } tenant)
        {
            return ResultFactory.Failure<TResult>([IdempotencyErrors.TenantRequired.ToError()]);
        }

        var store = _store ?? throw new InvalidOperationException(
            $"Request {typeof(TRequest).FullName} is [Idempotent] and no {nameof(IIdempotencyStore)} is registered; call AddYafIdempotency().");
        var hash = Hash(context.Actor, request);
        var claim = await store.ClaimAsync(tenant, key, s_requestName, hash, ct).ConfigureAwait(false);
        if (claim.IsInProgress || claim.IsReused)
        {
            if (claim.IsReused)
            {
                _conflicts.Add(1, s_nameTag);
            }

            return ResultFactory.Failure<TResult>([(claim.IsReused ? IdempotencyErrors.KeyReused : IdempotencyErrors.InProgress).ToError()]);
        }

        if (claim.Stored is { } stored)
        {
            _replayed.Add(1, s_nameTag);
            return Replay(stored);
        }

        var result = await next(ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            await store.StoreAsync(tenant, key, s_requestName, hash, Store(result), ct).ConfigureAwait(false);
        }

        return result;
    }

    private static byte[] Hash(Principal actor, TRequest request)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var actorId = string.Create(CultureInfo.InvariantCulture, $"{actor.Kind}:{actor.UserId?.ToString() ?? actor.Name}\n");
        hash.AppendData(Encoding.UTF8.GetBytes(actorId));
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(request, s_json));
        return hash.GetHashAndReset();
    }

    private static StoredIdempotencyResult Store(TResult result)
    {
        var value = s_valueType is null ? null : typeof(TResult).GetProperty(nameof(Result<object>.Value))!.GetValue(result);
        return new(s_valueType is null ? null : JsonSerializer.SerializeToUtf8Bytes(value, s_valueType, s_json), s_classification, protectedKeyId: null);
    }

    private static TResult Replay(StoredIdempotencyResult stored)
    {
        if (s_valueType is null)
        {
            return (TResult)(object)Result.Success();
        }

        var value = stored.Value is { } json ? JsonSerializer.Deserialize(json.Span, s_valueType, s_json) : null;
        var success = typeof(TResult).GetMethod(nameof(Result<object>.Success), BindingFlags.Public | BindingFlags.Static, [s_valueType])!;
        return (TResult)success.Invoke(obj: null, [value])!;
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            Converters = { new JsonStringEnumConverter() },
        };
        options.MakeReadOnly();
        return options;
    }
}
