using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Telemetry;
using YAF.Core.Classification;
using YAF.Core.Ids;

namespace YAF.Infrastructure.Configuration;

// Logs once, at Information, when the host starts (10 §3; 09 §9): the effective options of every section registered through AddYafOptions,
// each written by the redacting formatter (a [SecretData] member masked, a personal one redacted, an unclassified string erased), and the
// configuration fingerprint. The fingerprint is a hash of the effective options in which secret and personal values are masked: the SHA-256
// of the versions of the YAF assemblies that define the options and of the effective values, where every value classified other than
// [PublicData] or [InternalData] (secret, personal, sensitive personal, another taxonomy's, or several at once; on the member or on its type)
// is written as one constant, so the fingerprint carries no derivative of it (11 §2). It fails closed. No key enters it, so it changes with
// every public, internal or unclassified value and not with a masked one or the redaction key. Unclassified scalars such as strings and Uris,
// which 11 §2 does not count as Internal, are hashed as they are: they are framework configuration, not data about people.
// A section bound by more than one class is keyed by the class as well. The host's startup validation runs before any hosted service, so the
// options read here are valid. Features are not hashed yet: feature flags come with M9 (plan 0020, Q1).
internal sealed partial class StartupDiagnostics(
    IServiceProvider services,
    IEnumerable<YafOptionsSection> sections,
    IRedactingFormatter formatter,
    ILogger<StartupDiagnostics> logger) : IHostedService
{
    private const int MaxDepth = 16;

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
        var values = ordered.Select(section => (Name: Name(section, ordered), Value: Value(section))).ToList();
        var fingerprint = Fingerprint(ordered, Json(values, Canonical));
        var dump = Json(values, formatter.Format);
        Log.Fingerprint(logger, fingerprint);
        Log.EffectiveOptions(logger, dump);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static string Name(YafOptionsSection section, List<YafOptionsSection> ordered)
        => ordered.Count(other => other.Section == section.Section) == 1 ? section.Section : $"{section.Section} ({section.OptionsType.FullName})";

    private object Value(YafOptionsSection section)
    {
        var monitorType = typeof(IOptionsMonitor<>).MakeGenericType(section.OptionsType);
        return monitorType.GetProperty(nameof(IOptionsMonitor<>.CurrentValue))!.GetValue(services.GetRequiredService(monitorType))!;
    }

    private static string Json(IEnumerable<(string Name, object Value)> values, Func<object, string> format)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in values)
            {
                writer.WritePropertyName(name);
                writer.WriteRawValue(format(value));
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // The effective values as they are, with secret and personal values masked: hashed, never logged.
    private static string Canonical(object value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteCanonical(writer, value, secret: false, depth: 0);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteCanonical(Utf8JsonWriter writer, object? value, bool secret, int depth)
    {
        if (secret || (value is not null && IsMasked(value.GetType())))
        {
            writer.WriteStringValue("***");
        }
        else if (value is null)
        {
            writer.WriteNullValue();
        }
        else if (value is string or byte[] or ITypedId || value.GetType().IsPrimitive || value is decimal or Enum or DateTime or DateTimeOffset
            or DateOnly or TimeOnly or TimeSpan or Guid or Uri)
        {
            writer.WriteStringValue(value switch
            {
                byte[] bytes => Convert.ToBase64String(bytes),
                ITypedId id => id.Value.ToString(),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString(),
            });
        }
        else if (depth >= MaxDepth)
        {
            writer.WriteStringValue(string.Empty);
        }
        else if (value is IEnumerable items)
        {
            writer.WriteStartArray();
            foreach (var item in items)
            {
                WriteCanonical(writer, item, secret: false, depth + 1);
            }

            writer.WriteEndArray();
        }
        else
        {
            writer.WriteStartObject();
            foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.CanRead && property.GetIndexParameters().Length == 0)
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.GetValue(value), IsMasked(property), depth + 1);
                }
            }

            writer.WriteEndObject();
        }
    }

    // Anything classified other than Public or Internal, so a union holding a secret or personal classification is masked too.
    private static bool IsMasked(MemberInfo member)
        => member.GetCustomAttributes<DataClassificationAttribute>(inherit: true)
            .Any(attribute => attribute.Classification != YafTaxonomy.Public && attribute.Classification != YafTaxonomy.Internal);

    private static string Fingerprint(IEnumerable<YafOptionsSection> ordered, string values)
    {
        var versions = ordered.Select(section => section.OptionsType.Assembly)
            .Append(typeof(StartupDiagnostics).Assembly)
            .Append(typeof(YafOptionsSection).Assembly)
            .Distinct()
            .Select(assembly => (Name: assembly.GetName().Name ?? "", Version: assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion))
            .Where(assembly => assembly.Name.StartsWith("YAF.", StringComparison.Ordinal))
            .Select(assembly => $"{assembly.Name} {assembly.Version}")
            .Order(StringComparer.Ordinal);
        var text = string.Join('\n', versions) + '\n' + values;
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
