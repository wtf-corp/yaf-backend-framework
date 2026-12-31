using System.Diagnostics.Metrics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using YAF.Application.Context;
using YAF.Application.Idempotency;
using YAF.Application.Security.Protection;
using YAF.Application.Telemetry;
using YAF.Core;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace YAF.Application.Pipeline;

/// <summary>
/// The idempotency step, inside the unit of work (<c>04</c> §3 row 8, §6): for a command marked <see cref="IdempotentAttribute"/> sent with
/// a key, claims the key in <see cref="IIdempotencyStore"/>, returns the stored success without the handler, or stores the handler's success
/// so that it commits with the change.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResult">The request's result type.</typeparam>
/// <remarks>
/// Any other request, and a marked command without a key, go straight on. A key without a tenant fails with
/// <see cref="IdempotencyErrors.TenantRequired"/>, a key held by another transaction with <see cref="IdempotencyErrors.InProgress"/>, a key
/// stored for another request name or payload hash with <see cref="IdempotencyErrors.KeyReused"/> (<c>yaf.idempotency.conflicts</c>); a
/// replay counts in <c>yaf.idempotency.replayed</c>. The payload hash is the SHA-256 of the actor's kind and id and the request as JSON
/// (camelCase, enums as strings, a <see cref="DateTimeOffset"/> in UTC with milliseconds as <c>06</c> §5 writes it, an
/// <see cref="Optional{T}"/> as an array, empty when it was not supplied), so one instant with two offsets is one payload, and a member
/// supplied as <see langword="null"/> differs from one not supplied. The stored result keeps its offsets. A failure is not stored: the unit of
/// work rolls it back. A result type with a member classified personal, sensitive personal or secret is stored encrypted under the key ring
/// of purpose <c>idempotency</c>, bound to the tenant id and the key, and opened on replay (<c>04</c> §6; <c>09</c> §6).
/// </remarks>
public sealed class IdempotencyMiddleware<TRequest, TResult> : IRequestMiddleware<TRequest, TResult>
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

    // Reads the whole result type, so only for a marked command; no other stores a result.
    private static readonly string s_classification = IdempotencyStartupCheck.HighestClassification(s_marked ? s_valueType : null);
    private static readonly bool s_protected = IdempotencyStartupCheck.IsProtected(s_classification);
    private static readonly JsonSerializerOptions s_json = IdempotencyStartupCheck.Json;

    private readonly IExecutionContextAccessor _accessor;
    private readonly IIdempotencyStore? _store;
    private readonly IKeyRing? _keyRing;
    private readonly Meter _meter;
    private readonly Counter<long> _replayed;
    private readonly Counter<long> _conflicts;

    /// <summary>Creates the middleware; the dispatcher creates it per request from the scope.</summary>
    /// <param name="accessor">The execution context, for the key, the tenant and the actor.</param>
    /// <param name="meterFactory">The factory of meter <c>YAF.Application</c>.</param>
    /// <param name="store">The store of the keys; a host without an idempotent command needs none.</param>
    /// <param name="keyRing">The key ring, which encrypts a classified result under purpose <c>idempotency</c>; a host whose idempotent
    /// commands have no classified result needs none.</param>
    public IdempotencyMiddleware(IExecutionContextAccessor accessor, IMeterFactory meterFactory, IIdempotencyStore? store = null, IKeyRing? keyRing = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(meterFactory);
        _accessor = accessor;
        _store = store;
        _keyRing = keyRing;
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
            return Replay(stored, tenant, key);
        }

        var result = await next(ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            await store.StoreAsync(tenant, key, s_requestName, hash, Store(result, tenant, key), ct).ConfigureAwait(false);
        }

        return result;
    }

    private static byte[] Hash(Principal actor, TRequest request)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var actorId = string.Create(CultureInfo.InvariantCulture, $"{actor.Kind}:{actor.UserId?.ToString() ?? actor.Name}\n");
        hash.AppendData(Encoding.UTF8.GetBytes(actorId));
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(request, IdempotencyHashJson.Options));
        return hash.GetHashAndReset();
    }

    // The tenant id, 16 bytes big-endian, and the key as UTF-8: a row copied to another tenant or key does not open.
    private static byte[] AssociatedData(TenantId tenant, string key)
    {
        var data = new byte[16 + Encoding.UTF8.GetByteCount(key)];
        tenant.Value.TryWriteBytes(data.AsSpan(0, 16), bigEndian: true, out _);
        Encoding.UTF8.GetBytes(key, data.AsSpan(16));
        return data;
    }

    private StoredIdempotencyResult Store(TResult result, TenantId tenant, string key)
    {
        if (s_valueType is null)
        {
            return new(value: null, s_classification, protectedKeyId: null);
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(typeof(TResult).GetProperty(nameof(Result<object>.Value))!.GetValue(result), s_valueType, s_json);
        if (!s_protected)
        {
            return new(json, s_classification, protectedKeyId: null);
        }

        var ring = Ring();
        var keyId = ring.CurrentKeyId(KeyPurposes.Idempotency);
        return new(Encoding.UTF8.GetBytes(ring.Protect(KeyPurposes.Idempotency, json, AssociatedData(tenant, key))), s_classification, keyId);
    }

    private TResult Replay(StoredIdempotencyResult stored, TenantId tenant, string key)
    {
        if (s_valueType is null)
        {
            return (TResult)(object)Result.Success();
        }

        var json = stored is { Value: { } ciphertext, ProtectedKeyId: not null }
            ? Ring().Unprotect(KeyPurposes.Idempotency, Encoding.UTF8.GetString(ciphertext.Span), AssociatedData(tenant, key))
            : stored.Value;
        var value = json is { } bytes ? JsonSerializer.Deserialize(bytes.Span, s_valueType, s_json) : null;
        var success = typeof(TResult).GetMethod(nameof(Result<object>.Success), BindingFlags.Public | BindingFlags.Static, [s_valueType])!;
        return (TResult)success.Invoke(obj: null, [value])!;
    }

    private IKeyRing Ring() => _keyRing ?? throw new InvalidOperationException(
        $"The result of request {typeof(TRequest).FullName} has classified members, so it is stored encrypted under the key ring of purpose "
        + $"{KeyPurposes.Idempotency}: call AddYafEncryption().");
}

// The options with which a request is hashed: those of the stored result and the two converters below. They only write. Outside the
// middleware, so that its closed types share one instance.
file static class IdempotencyHashJson
{
    public static JsonSerializerOptions Options { get; } = new(IdempotencyStartupCheck.Json)
    {
        Converters = { new UtcMillisecondsConverter(), new OptionalConverterFactory() },
    };

    private sealed class UtcMillisecondsConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => writer.WriteStringValue(Text(value));

        public override void WriteAsPropertyName(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WritePropertyName(Text(value));

        private static string Text(DateTimeOffset value) =>
            value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    }

    private sealed class OptionalConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(Optional<>);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(OptionalConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()))!;
    }

    // [] for a member not supplied, [value] for a supplied one: a supplied null is [null].
    private sealed class OptionalConverter<T> : JsonConverter<Optional<T>>
    {
        public override Optional<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, Optional<T> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            if (value.HasValue)
            {
                JsonSerializer.Serialize(writer, value.Value, options);
            }

            writer.WriteEndArray();
        }
    }
}
