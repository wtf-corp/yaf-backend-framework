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
// the scope's services, so a failed handler leaves none. What could not be delivered is refused at the call, except
// a command the host does not register (T67): only the scope's services know the registered ones, so WriteTo refuses it before it schedules the job.
internal sealed class ProcessContext(ProcessManagerRegistration process, string key, TimeProvider time) : IProcessContext
{
    private readonly List<Action<IServiceProvider>> _outputs = [];

    public string Status { get; private set; } = StoredProcess.Active;

    public void Publish<TEvent>(TEvent integrationEvent)
        where TEvent : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        _outputs.Add(services => services.GetRequiredService<IIntegrationEventPublisher>().Publish(integrationEvent));
    }

    public void Send<TResult>(ICommand<TResult> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var type = command.GetType();
        ProcessSendPayload.Check(type);
        var job = new ProcessSendJob(type.ToString(), ProcessSendPayload.Write(command, type));
        _outputs.Add(services =>
        {
            if (ProcessSendJobHandler.Find(services.GetRequiredService<ApplicationRegistrations>(), job.Command) != type)
            {
                throw new InvalidOperationException($"Command {type} has no handler in this host: call AddHandlersFrom with its assembly in AddYafApplication.");
            }

            services.GetRequiredService<IJobScheduler>().Schedule(job);
        });
    }

    // The strings are checked here, as the job's own check sees them only inside the payload's JSON, where they are escaped.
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

        if (StringReader.InvalidTargets(timeout) is { Count: > 0 } invalid)
        {
            throw new ArgumentException($"Timeout {type} holds a control character or invalid Unicode in {string.Join(", ", invalid)}.", nameof(timeout));
        }

        var job = new ProcessTimeoutJob(process.Name, key, type.ToString(), ProcessTimeoutPayload.Write(timeout, type));
        var options = new JobOptions(NotBefore: time.GetUtcNow() + delay);
        _outputs.Add(services => services.GetRequiredService<IJobScheduler>().Schedule(job, options));
    }

    public void Complete() => Status = StoredProcess.Completed;

    public void WriteTo(IServiceProvider services) => _outputs.ForEach(write => write(services));
}
