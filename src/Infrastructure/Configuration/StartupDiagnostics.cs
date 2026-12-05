using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Telemetry;

namespace YAF.Infrastructure.Configuration;

// Logs once, at Information, when the host starts (10 §3; 09 §9): the effective options of every section registered through AddYafOptions,
// each written by the redacting formatter (a [SecretData] member masked, a personal one redacted, an unclassified string erased), and the
// configuration fingerprint, the SHA-256 of that dump and of the versions of the YAF assemblies that define the options. A secret is masked
// before it is hashed, so changing it does not change the fingerprint. The host's startup validation runs before any hosted service, so the
// options read here are valid. Features are not hashed yet: feature flags come with M9 (plan 0020, Q1).
internal sealed partial class StartupDiagnostics(
    IServiceProvider services,
    IEnumerable<YafOptionsSection> sections,
    IRedactingFormatter formatter,
    ILogger<StartupDiagnostics> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return Task.CompletedTask;
        }

        var ordered = sections.DistinctBy(section => section.OptionsType)
            .OrderBy(section => section.Section, StringComparer.Ordinal)
            .ThenBy(section => section.OptionsType.FullName, StringComparer.Ordinal)
            .ToList();
        var dump = Dump(ordered);
        var fingerprint = Fingerprint(ordered, dump);
        Log.Fingerprint(logger, fingerprint);
        Log.EffectiveOptions(logger, dump);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private string Dump(IEnumerable<YafOptionsSection> ordered)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var section in ordered)
            {
                var monitorType = typeof(IOptionsMonitor<>).MakeGenericType(section.OptionsType);
                var value = monitorType.GetProperty(nameof(IOptionsMonitor<>.CurrentValue))!.GetValue(services.GetRequiredService(monitorType))!;
                writer.WritePropertyName(section.Section);
                writer.WriteRawValue(formatter.Format(value));
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Fingerprint(IEnumerable<YafOptionsSection> ordered, string dump)
    {
        var versions = ordered.Select(section => section.OptionsType.Assembly)
            .Append(typeof(StartupDiagnostics).Assembly)
            .Append(typeof(YafOptionsSection).Assembly)
            .Distinct()
            .Select(assembly => (Name: assembly.GetName().Name ?? "", Version: assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion))
            .Where(assembly => assembly.Name.StartsWith("YAF.", StringComparison.Ordinal))
            .Select(assembly => $"{assembly.Name} {assembly.Version}")
            .Order(StringComparer.Ordinal);
        var text = string.Join('\n', versions) + '\n' + dump;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    // Event ids from TelemetryCatalog. The dump is written by the redacting formatter before it is logged.
    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.ConfigurationFingerprint, EventName = nameof(TelemetryCatalog.ConfigurationFingerprint),
            Level = LogLevel.Information, Message = "Configuration fingerprint {Fingerprint}")]
        public static partial void Fingerprint(ILogger logger, string fingerprint);

        [LoggerMessage(EventId = TelemetryCatalog.EffectiveOptions, EventName = nameof(TelemetryCatalog.EffectiveOptions),
            Level = LogLevel.Information, Message = "Effective options {Options}")]
        public static partial void EffectiveOptions(ILogger logger, string options);
    }
}
