using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using YAF.Application.Jobs;
using YAF.Infrastructure.Messaging.Envelopes;
using StringReader = YAF.Application.Input.StringReader;

namespace YAF.Infrastructure.Jobs;

// Writes and reads a job's payload (07 §1; plan 0032, "Payloads"): JSON with the options of 06 §5, as EnvelopeSerializer writes an event's
// data, from the source-generated JsonSerializerContext of the job type's assembly, at most 1 MiB. Its strings pass the input guard's check at
// scheduling, and nothing is rewritten.
internal sealed class JobPayloadSerializer
{
    private const int MaxBytes = 1024 * 1024;

    private readonly ConcurrentDictionary<Type, JsonTypeInfo> _types = new();

    // Throws ArgumentException for a string the input guard refuses, naming the member and never its value, and for a payload above 1 MiB:
    // the command's own input passed the same guard, so either is a programming error.
    public string Write(IJob job, string name)
    {
        ArgumentNullException.ThrowIfNull(job);
        var invalid = StringReader.InvalidTargets(job);
        if (invalid.Count > 0)
        {
            throw new ArgumentException(
                $"Job {name} holds a control character or invalid Unicode in {string.Join(", ", invalid)}: a payload's strings pass the input "
                + "guard (07 §1).", nameof(job));
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(job, TypeInfo(job.GetType()));
        return json.Length <= MaxBytes
            ? Encoding.UTF8.GetString(json)
            : throw new ArgumentException($"The payload of job {name} is larger than 1 MiB: keep a payload to ids (07 §1).", nameof(job));
    }

    public object Read(string payload, Type type) =>
        JsonSerializer.Deserialize(payload, TypeInfo(type)) ?? throw new JsonException($"The payload of job type {type} is null.", null, null, null);

    // The metadata of a job type, from the JsonSerializerContext types of its assembly; created once per type.
    private JsonTypeInfo TypeInfo(Type type) => _types.GetOrAdd(type, static type =>
    {
        var contexts = type.Assembly.GetTypes()
            .Where(candidate => !candidate.IsAbstract && candidate.IsSubclassOf(typeof(JsonSerializerContext)))
            .Select(context => (IJsonTypeInfoResolver)Activator.CreateInstance(context)!)
            .ToArray();
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            RespectNullableAnnotations = true,
            TypeInfoResolver = JsonTypeInfoResolver.Combine(contexts).WithAddedModifier(EnvelopeSerializer.RequireNonNullable),
            Converters =
            {
                new JsonStringEnumConverter(), new EnvelopeSerializer.UtcMillisecondsConverter(), new EnvelopeSerializer.TypedIdConverterFactory(),
            },
        };
        return options.TryGetTypeInfo(type, out var info)
            ? info
            : throw new InvalidOperationException(
                $"No JsonSerializerContext of assembly {type.Assembly.GetName().Name} declares job type {type}: add "
                + $"[JsonSerializable(typeof({type.Name}))] to a context of that assembly.");
    });
}
