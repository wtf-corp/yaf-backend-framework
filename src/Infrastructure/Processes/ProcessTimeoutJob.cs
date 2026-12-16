using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;
using YAF.Application.Jobs;
using YAF.Application.Processes;
using YAF.Core.Results;

namespace YAF.Infrastructure.Processes;

// A timeout a process asked for (04 §9; plan 0032, T34): the consumer name and the key of its process, the full type name of the timeout
// message, and the message as JSON. The job registry sees no classified member in Payload, so the row holds it in clear: a timeout type that has
// one fails the start (ProcessTimeoutStartupCheck).
[Job("yaf.process.timeout")]
internal sealed record ProcessTimeoutJob(string Process, string Key, string Timeout, string Payload) : IJob
{
    // Names only, so that neither the key nor the payload reaches a log.
    public override string ToString() => $"{Process} {Timeout}";
}

// The job scheduler writes a payload with the metadata of a JsonSerializerContext of the job type's assembly.
[JsonSerializable(typeof(ProcessTimeoutJob))]
internal sealed partial class ProcessTimeoutJobContext : JsonSerializerContext;

// Writes and reads a timeout message with the options of a process's state, by which RefusedMembers judges the type at the start.
internal abstract class ProcessTimeoutPayload : ProcessStateAccess
{
    public static string Write(object timeout, Type type) => JsonSerializer.Serialize(timeout, type, Json);

    public static object Read(string payload, Type type) =>
        JsonSerializer.Deserialize(payload, type, Json) ?? throw new InvalidOperationException($"The stored timeout {type} is null.");
}

// Hands the timeout to its process, in the unit of work and the tenant of the job. Both names are looked up among what the host registered, never
// with Type.GetType; one it does not register fails the job, which is parked at its limit.
internal sealed class ProcessTimeoutJobHandler(ProcessRegistry registry, IServiceProvider services) : IJobHandler<ProcessTimeoutJob>
{
    public ValueTask<Result> HandleAsync(ProcessTimeoutJob job, JobContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var process = registry.Processes.FirstOrDefault(process => process.Name == job.Process) ?? throw new InvalidOperationException(
            $"No process manager of this host is named {job.Process}: deploy its rename or removal after its timeouts have drained.");
        var type = process.TimeoutTypes.FirstOrDefault(type => type.ToString() == job.Timeout) ?? throw new InvalidOperationException(
            $"Process manager {process.ProcessType} has no timeout {job.Timeout}: deploy its rename or removal after its timeouts have drained.");
        var router = new TimeoutRouter(ActivatorUtilities.CreateInstance<ProcessRouter>(services), job.Key);
        return process.InvokeAsync(router, ProcessTimeoutPayload.Read(job.Payload, type), ct);
    }

    // The scope from which the registration's typed call takes its router: one that adds the key, which a timeout message does not carry.
    private sealed class TimeoutRouter(ProcessRouter router, string key) : IServiceProvider, IProcessRouter
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IProcessRouter) ? this : null;

        public ValueTask<Result> RouteAsync<TProcess, TMessage>(TMessage message, CancellationToken ct)
            where TProcess : class
            where TMessage : notnull => router.RouteAsync<TProcess, TMessage>(message, key, ct);
    }
}

// Fails the start on a timeout type with a classified member, which no retention or erasure covers before M10 and M12, a member whose content
// that check cannot see, or one that would be lost until the timeout is due: the checks of a process's state (ProcessRegistration).
internal sealed class ProcessTimeoutStartupCheck(ProcessRegistry registry) : IStartupCheck
{
    public string Name => "process-timeouts";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        var failures =
            from process in registry.Processes
            from timeout in process.TimeoutTypes
            let refused = ProcessStateAccess.RefusedMembers(timeout)
            let members = new[] { ProcessRegistry.ClassifiedMember(timeout) }.OfType<string>().Concat(refused.Undeclared).Concat(refused.Lost).ToList()
            where members.Count > 0
            select $"The timeout {timeout} of process manager {process.ProcessType} has members that a timeout cannot store, {string.Join(", ", members)}: "
                + "none may be classified, so keep an id and read the value in the handler; each has a concrete type without derived types, extension data "
                + "or a [JsonConverter] of its own; and each is read back through a public setter or a constructor, or has [JsonIgnore].";
        var detail = string.Join(" ", failures);
        return ValueTask.FromResult(detail.Length == 0 ? StartupCheckResult.Ok() : StartupCheckResult.Failed(detail));
    }
}
