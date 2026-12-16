using System.Text.Json;
using System.Text.Json.Serialization;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Core.Results;
using StringReader = YAF.Application.Input.StringReader;

namespace YAF.Infrastructure.Processes;

// A command a process sent (04 §9; plan 0032, T67): its full type name and the command as JSON. The row holds it in clear, as that of a timeout:
// ProcessSendPayload.Check refuses a command with a classified member when Send is called.
[Job("yaf.process.send")]
internal sealed record ProcessSendJob(string Command, string Payload) : IJob
{
    // The name only, so that the payload reaches no log.
    public override string ToString() => Command;
}

// The job scheduler writes a payload with the metadata of a JsonSerializerContext of the job type's assembly.
[JsonSerializable(typeof(ProcessSendJob))]
internal sealed partial class ProcessSendJobContext : JsonSerializerContext;

// Checks, writes and reads a command with the options of a process's state, by which RefusedMembers judges its type.
internal abstract class ProcessSendPayload : ProcessStateAccess
{
    private static readonly JsonSerializerOptions s_checked = new(Json) { Converters = { new TextConverter() } };

    // Refuses at the call what the job could not dispatch or must not store (plan 0032, deviation 8): the host cannot know at start which
    // commands its process managers send.
    public static void Check(Type command)
    {
        if (!IsSystemOnly(command))
        {
            throw new InvalidOperationException($"Command {command} is not [SystemOnly]: a process manager sends its commands as the system principal.");
        }

        var refused = RefusedMembers(command);
        var members = new[] { ProcessRegistry.ClassifiedMember(command) }.OfType<string>().Concat(refused.Undeclared).Concat(refused.Lost).ToList();
        if (members.Count > 0)
        {
            throw new InvalidOperationException($"Command {command} has members that a process manager cannot send, {string.Join(", ", members)}: none may be "
                + "classified, so send an id and read the value in the handler; each has a concrete type without derived types, extension data or a "
                + "[JsonConverter] of its own; and each is read back through a public setter or a constructor, or has [JsonIgnore].");
        }
    }

    public static bool IsSystemOnly(Type request) => RequestAccess.Of(request).Marker is SystemOnlyAttribute;

    public static string Write(object command, Type type) => JsonSerializer.Serialize(command, type, s_checked);

    public static object Read(string payload, Type type) =>
        JsonSerializer.Deserialize(payload, type, Json) ?? throw new InvalidOperationException($"The stored command {type} is null.");

    // The input guard's check of every string the serializer writes, public fields and dictionary keys included, which the guard itself does not
    // all read. The job's own check sees them only inside the payload's JSON, where they are escaped.
    private sealed class TextConverter : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString();

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(Checked(value));

        public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WritePropertyName(Checked(value));

        private static string Checked(string value) => StringReader.InvalidTargets(new Text(value)).Count == 0
            ? value
            : throw new ArgumentException("A command sent by a process manager holds a control character or invalid Unicode.", nameof(value));

        private sealed record Text(string Value);
    }
}

// Dispatches the command through the full pipeline, in the unit of work and the tenant of the job and as its system principal. The name is
// looked up among the [SystemOnly] commands the host handles, never with Type.GetType; any other fails the job, which is parked at its limit.
internal sealed class ProcessSendJobHandler(ApplicationRegistrations registrations, IDispatcher dispatcher) : IJobHandler<ProcessSendJob>
{
    public ValueTask<Result> HandleAsync(ProcessSendJob job, JobContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var type = Find(registrations, job.Command) ?? throw new InvalidOperationException(
            $"No [SystemOnly] command of this host is named {job.Command}: deploy its rename or removal after its jobs have drained.");
        var call = (Call)Activator.CreateInstance(typeof(Call<>).MakeGenericType(ResultOf(type)!))!;
        return call.SendAsync(dispatcher, ProcessSendPayload.Read(job.Payload, type), ct);
    }

    public static Type? Find(ApplicationRegistrations registrations, string name) =>
        registrations.Registries.SelectMany(registry => registry.HandledRequests)
            .FirstOrDefault(type => type.ToString() == name && ProcessSendPayload.IsSystemOnly(type) && ResultOf(type) is not null);

    // The result of a command; null for a query.
    private static Type? ResultOf(Type request) => request.GetInterfaces()
        .FirstOrDefault(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(ICommand<>))?.GetGenericArguments()[0];

    // The dispatcher's typed call for a command whose result type is known only from its type.
    private abstract class Call
    {
        public abstract ValueTask<Result> SendAsync(IDispatcher dispatcher, object command, CancellationToken ct);
    }

    private sealed class Call<TResult> : Call
    {
        public override async ValueTask<Result> SendAsync(IDispatcher dispatcher, object command, CancellationToken ct) =>
            await dispatcher.SendAsync((ICommand<TResult>)command, ct).ConfigureAwait(false) is IResult { IsSuccess: false } failed
                ? Result.Failure(failed.Errors)
                : Result.Success();
    }
}
