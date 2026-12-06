using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YAF.Application.Security;
using YAF.Application.Telemetry;

namespace YAF.Application.Configuration;

// 09 §9, ADR-0004, ADR-0017 rule 9. Reads each switch of the UnsafeOptionsRegistry as a boolean; unset is the default, false. Outside
// Development (or without an IHostEnvironment) a switch that is on and not listed in Security:AcknowledgedUnsafe fails the start. A switch that
// is on and allowed logs a warning and records config.insecure_flag; without a recorder that event is lost, so outside Development the start
// fails naming AddYafApplication, and in Development the warning stands alone (plan 0020, fix round 1 on #963). A value that is not a boolean
// fails in every environment, without quoting it. AddYafUnsafeOption creates the check and hands it the reader of the configuration
// (YAF10001: the configuration is read in the Add* extension).
internal sealed partial class UnsafeOptionsStartupCheck(
    UnsafeOptionsRegistry registry,
    IOptions<SecurityOptions> security,
    IServiceScopeFactory scopes,
    Func<string, string?> read,
    IHostEnvironment? environment,
    ILoggerFactory? loggerFactory) : IStartupCheck
{
    private const string AcknowledgedKey = "Security:AcknowledgedUnsafe";

    private readonly ILogger _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<UnsafeOptionsStartupCheck>();

    public string Name => "unsafe-options";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(Check());

    private StartupCheckResult Check()
    {
        var development = environment?.IsDevelopment() == true;
        var acknowledged = new HashSet<string>(security.Value.AcknowledgedUnsafe, StringComparer.OrdinalIgnoreCase);
        var problems = new List<(string Key, string Message)>();
        var allowed = new List<string>();
        foreach (var key in registry.Entries.Keys)
        {
            var value = read(key);
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (!bool.TryParse(value, out var on))
            {
                problems.Add((key, $"The unsafe option {key} is not true or false."));
            }
            else if (on && !development && !acknowledged.Contains(key))
            {
                problems.Add((key, $"The unsafe option {key} is on outside Development, and {AcknowledgedKey} does not list it. "
                    + $"Turn it off, or list it in {AcknowledgedKey} to accept the weakened control."));
            }
            else if (on)
            {
                allowed.Add(key);
            }
        }

        if (allowed.Count > 0 && !Flag(allowed, development) && !development)
        {
            problems.AddRange(allowed.Select(key => (key, $"The unsafe option {key} is on, but no ISecurityEventRecorder is registered to record "
                + $"{SecurityEventTypes.ConfigInsecureFlag}. Call AddYafApplication().")));
        }

        return problems.Count == 0
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems.Select(problem => problem.Message)), problems[0].Key);
    }

    // Logs each switch and records its event; false when no recorder is registered.
    private bool Flag(List<string> keys, bool development)
    {
        using var scope = scopes.CreateScope();
        var recorder = scope.ServiceProvider.GetService<ISecurityEventRecorder>();
        foreach (var key in keys)
        {
            Log.UnsafeOptionActive(_logger, key);
            recorder?.Record(new SecurityEvent
            {
                Type = SecurityEventTypes.ConfigInsecureFlag,
                Severity = SecurityEventSeverity.Warning,
                Outcome = SecurityEventOutcome.Success,
                Resource = key,
                Reason = development ? "development" : "acknowledged",
            });
        }

        return recorder is not null;
    }

    // Event id from TelemetryCatalog. The key is logged, never its value.
    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.UnsafeOptionActive, EventName = nameof(TelemetryCatalog.UnsafeOptionActive), Level = LogLevel.Warning,
            Message = "Unsafe option {ConfigurationKey} is on and weakens a control")]
        public static partial void UnsafeOptionActive(ILogger logger, string configurationKey);
    }
}
