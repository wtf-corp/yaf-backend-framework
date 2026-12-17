using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using YAF.Application.Jobs;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Jobs;
using YAF.Persistence.EfCore.PostgreSql.Notifications;

namespace YAF.Persistence.EfCore.PostgreSql.Jobs;

// Wakes the host's job runners when another instance commits a job (07 §1.1, wake-up mirrors the outbox; 05 §10; ADR-0047; plan 0032, T46):
// the jobs' registration of the channel listener and notifier (T45), on channel yaf_jobs, on ConnectionStrings:<name>-direct only.
internal static partial class JobsWakeUp
{
    // Registers the listener, and the notifier as the IJobSignal when the direct connection string is set. The descriptors are read when the
    // container is built, so a migrator worker added after this call is seen. Only the first context that implements IJobsDbContext registers
    // them: UseJobs names the unit-of-work context, the first one registered, so the jobs are in its database and a later context's
    // connection would notify, and listen on, another database.
    internal static void Add(IServiceCollection services, IConfiguration configuration, string connectionName, Func<bool> migrator)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(Registered)))
        {
            return;
        }

        services.AddSingleton(new Registered());
        var direct = configuration.GetConnectionString($"{connectionName}-direct");
        services.AddHostedService(provider => new Listener(provider, connectionName, direct, migrator()));

        // Replace, not TryAdd: AddYafJobs adds IJobSignal with TryAdd, so the notifier wins in either call order.
        if (direct is { Length: > 0 })
        {
            services.Replace(ServiceDescriptor.Singleton<IJobSignal>(provider => new Notifier(
                provider.GetKeyedService<IJobSignal>(JobServiceKeys.LocalSignal), direct)));
        }
    }

    // Added by the first context's registration; it holds nothing.
    private sealed class Registered;

    // Listens for NOTIFY yaf_jobs, with heartbeat yaf.jobs-listener, the poll interval Jobs:PollInterval and log events JobsWakeUpMode and
    // JobsListenerFailed. A notification wakes the runners through their local signal, never IJobSignal, so it sends no notification in turn.
    // It does not run in a migrator host nor in a host without a job store, as the runners do not.
    internal sealed partial class Listener(IServiceProvider services, string connectionName, string? directConnectionString, bool migrator)
        : ChannelListener(services, "yaf.jobs-listener", connectionName, directConnectionString)
    {
        protected override NpgsqlCommand Listen(NpgsqlConnection connection) => new("LISTEN yaf_jobs", connection);

        protected override bool Serves(IServiceProvider services) =>
            !migrator && services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IJobStore));

        protected override Action LocalSignal(IServiceProvider services) =>
            services.GetRequiredKeyedService<IJobSignal>(JobServiceKeys.LocalSignal).Notify;

        protected override TimeSpan PollInterval(IServiceProvider services) =>
            services.GetRequiredService<IOptions<JobsOptions>>().Value.PollInterval;

        protected override void LogWakeUpMode(ILogger logger, string wakeUpMode, string directConnectionKey, string directConnectionState) =>
            Log.WakeUpMode(logger, wakeUpMode, directConnectionKey, directConnectionState);

        protected override void LogFailed(ILogger logger, string directConnectionKey, string exceptionType, TimeSpan retryDelay) =>
            Log.Failed(logger, directConnectionKey, exceptionType, retryDelay);

        private static partial class Log
        {
            [LoggerMessage(EventId = TelemetryCatalog.JobsWakeUpMode, EventName = nameof(TelemetryCatalog.JobsWakeUpMode), Level = LogLevel.Information,
                Message = "The job runners are woken by {WakeUpMode}: {DirectConnectionKey} is {DirectConnectionState}")]
            public static partial void WakeUpMode(ILogger logger, string wakeUpMode, string directConnectionKey, string directConnectionState);

            [LoggerMessage(EventId = TelemetryCatalog.JobsListenerFailed, EventName = nameof(TelemetryCatalog.JobsListenerFailed), Level = LogLevel.Warning,
                Message = "The jobs listener on {DirectConnectionKey} failed with {ExceptionType}; it listens again after {RetryDelay}, and the runners poll meanwhile")]
            public static partial void Failed(ILogger logger, string directConnectionKey, string exceptionType, TimeSpan retryDelay);
        }
    }

    // Tells the other instances that jobs may be due. The unit of work calls it after a commit that wrote a job row, and the cron trigger after
    // a commit that triggered an occurrence. It wakes the local runners at once, then sends NOTIFY yaf_jobs in the background; calls made while
    // a notification is being sent mark one more to send, no more, and it never blocks or throws. Without the runners' local signal (a host
    // without AddYafJobs) it only notifies.
    internal sealed class Notifier(IJobSignal? local, string directConnectionString) : IJobSignal, IDisposable, IAsyncDisposable
    {
        private readonly ChannelNotifier _notifier = new(local is null ? null : local.Notify, "yaf_jobs", directConnectionString);

        public void Notify() => _notifier.Notify();

        public void Dispose() => _notifier.Dispose();

        public ValueTask DisposeAsync() => _notifier.DisposeAsync();
    }
}
