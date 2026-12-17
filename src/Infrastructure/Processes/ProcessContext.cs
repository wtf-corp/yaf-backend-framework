using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Jobs;
using YAF.Application.Messaging;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Core.Messaging;
using StringReader = YAF.Application.Input.StringReader;

namespace YAF.Infrastructure.Processes;

// The outputs of one handled message (04 §9; plan 0032, T34). They are kept until the router has the handler's success and calls WriteTo with
// the scope's services, so a failed handler leaves none. What could not be delivered is refused at the call.
internal sealed class ProcessContext(
    ProcessManagerRegistration process, string key, TimeProvider time, ApplicationRegistrations registrations) : IProcessContext
{
    private readonly List<Action<IServiceProvider>> _outputs = [];

    public string Status { get; private set; } = StoredProcess.Active;

    public void Publish<TEvent>(TEvent integrationEvent)
        where TEvent : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        _outputs.Add(services => services.GetRequiredService<IIntegrationEventPublisher>().Publish(integrationEvent));
    }

    public void Publish<TEvent>(TEvent integrationEvent, PublishOptions options)
        where TEvent : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        ArgumentNullException.ThrowIfNull(options);
        _outputs.Add(services => services.GetRequiredService<IIntegrationEventPublisher>().Publish(integrationEvent, options));
    }

    public void Send<TResult>(ICommand<TResult> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var type = command.GetType();
        ProcessSendPayload.Check(type);
        var job = new ProcessSendJob(type.ToString(), ProcessSendPayload.Write(command, type));
        if (ProcessSendJobHandler.Find(registrations, job.Command) != type)
        {
            throw new InvalidOperationException($"Command {type} has no handler in this host: call AddHandlersFrom with its assembly in AddYafApplication.");
        }

        _outputs.Add(services => services.GetRequiredService<IJobScheduler>().Schedule(job));
    }

    // The strings are checked here, as the job's own check sees them only inside the payload's JSON, where they are escaped: TimeoutPayload.Write.
    public void RequestTimeout<TTimeout>(TTimeout timeout, TimeSpan delay)
        where TTimeout : notnull
    {
        ArgumentNullException.ThrowIfNull(timeout);
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        var type = timeout.GetType();
        if (!process.TimeoutTypes.Contains(type))
        {
            throw new InvalidOperationException($"Process manager {process.ProcessType} has no handler for the timeout {type}: implement IHandlesTimeout<{type.Name}>.");
        }

        var job = new ProcessTimeoutJob(process.Name, key, type.ToString(), TimeoutPayload.Write(timeout, type));
        var options = new JobOptions(NotBefore: time.GetUtcNow() + delay);
        _outputs.Add(services => services.GetRequiredService<IJobScheduler>().Schedule(job, options));
    }

    public void Complete() => Status = StoredProcess.Completed;

    public void WriteTo(IServiceProvider services) => _outputs.ForEach(write => write(services));

    // Writes a timeout as ProcessTimeoutPayload reads it, with the input guard's check of every string the serializer writes, public fields and
    // dictionary keys included, which the guard itself does not all read.
    private abstract class TimeoutPayload : ProcessStateAccess
    {
        private static readonly JsonSerializerOptions s_checked = new(Json) { Converters = { new TextConverter() } };

        public static string Write(object timeout, Type type) => JsonSerializer.Serialize(timeout, type, s_checked);

        private sealed class TextConverter : JsonConverter<string>
        {
            public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString();

            public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(Checked(value));

            public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
                writer.WritePropertyName(Checked(value));

            private static string Checked(string value) => StringReader.InvalidTargets(new Text(value)).Count == 0
                ? value
                : throw new ArgumentException("A timeout requested by a process manager holds a control character or invalid Unicode.", nameof(value));

            private sealed record Text(string Value);
        }
    }
}
