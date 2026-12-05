using System.Collections;
using System.ComponentModel;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YAF.Application.Telemetry;

namespace YAF.Application.Configuration;

// Validates every options class registered through AddYafOptions, then runs every IStartupCheck, before any hosted service starts (10 §1
// rule 3), and throws one OptionsValidationException listing every failure. The host adds the failures of a plain ValidateOnStart() as an
// AggregateException (specs/0020-configuration-observability/research.md §4). The binder's message quotes the value, so it is not reported: the
// key whose value does not convert is found again by converting the section's values, and named without its value (owner's decision on #993).
internal sealed partial class StartupChecks(
    IServiceProvider services,
    IEnumerable<YafOptionsSection> sections,
    IEnumerable<IStartupCheck> checks,
    ILoggerFactory? loggerFactory = null) : IAsyncStartupValidator
{
    private static readonly MethodInfo s_validateSection =
        typeof(StartupChecks).GetMethod(nameof(ValidateSection), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly ILogger _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<StartupChecks>();

    /// <summary>Registers the runner once; <c>AddYafOptions</c> and <c>AddYafApplication</c> both call it.</summary>
    internal static void Register(IServiceCollection services) =>
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAsyncStartupValidator, StartupChecks>());

    public async Task ValidateAsync(CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        Type? failedOptions = null;
        foreach (var section in sections)
        {
            var before = failures.Count;
            s_validateSection.MakeGenericMethod(section.OptionsType).Invoke(this, [section, failures]);
            failedOptions ??= failures.Count > before ? section.OptionsType : null;
        }

        foreach (var check in checks)
        {
            await RunCheckAsync(check, failures, cancellationToken).ConfigureAwait(false);
        }

        if (failures.Count > 0)
        {
            throw new OptionsValidationException(Options.DefaultName, failedOptions ?? typeof(IStartupCheck), failures);
        }
    }

    // The instance is built as the options factory builds it, without its validators, so that each validator's failures can be told apart.
    private void ValidateSection<TOptions>(YafOptionsSection section, List<string> failures)
        where TOptions : class
    {
        TOptions options;
        try
        {
            options = new OptionsFactory<TOptions>(
                services.GetServices<IConfigureOptions<TOptions>>(), services.GetServices<IPostConfigureOptions<TOptions>>(), [])
                .Create(Options.DefaultName);
        }
        catch (InvalidOperationException)
        {
            var unconvertible = TryFindUnconvertible(services.GetService<IConfiguration>(), section.Section, typeof(TOptions));
            failures.Add(unconvertible is var (key, type)
                ? $"{key}: the value does not convert to {type.Name}."
                : $"{section.Section}: a value of this section does not convert to the type of its member.");
            Log.OptionsInvalid(_logger, section.OptionsType.FullName, unconvertible?.Key ?? section.Section);
            return;
        }

        foreach (var validator in services.GetServices<IValidateOptions<TOptions>>())
        {
            var result = validator.Validate(Options.DefaultName, options);
            var prefix = validator.GetType().IsDefined(typeof(OptionsValidatorAttribute), inherit: false) ? section.Section + ":" : "";
            foreach (var failure in result.Failed ? result.Failures ?? [result.FailureMessage] : [])
            {
                failures.Add(prefix + failure);
                Log.OptionsInvalid(_logger, section.OptionsType.FullName, section.Section);
            }
        }
    }

    // Any exception of the lookup (a converter's own, an ambiguous member name) names the section only; its message may quote the value.
    private static (string Key, Type Type)? TryFindUnconvertible(IConfiguration? configuration, string section, Type optionsType)
    {
        try
        {
            return configuration is null ? null : FindUnconvertible(configuration.GetSection(section), optionsType);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    // The first key of the section whose value does not convert to the type of its member, converted as the binder converts it: with the
    // type's converter, in the invariant culture; an empty value is null for a nullable member and converted for any other. Nested objects are
    // walked; collections and dictionaries are not, so their failure names the section only.
    private static (string Key, Type Type)? FindUnconvertible(IConfigurationSection section, Type optionsType)
    {
        foreach (var child in section.GetChildren())
        {
            var property = optionsType.GetProperty(child.Key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            var memberType = property is null ? null : Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (memberType is null || memberType == typeof(object))
            {
                continue;
            }

            var converter = TypeDescriptor.GetConverter(memberType);
            if (converter.CanConvertFrom(typeof(string)))
            {
                if (child.Value is { } value && (value.Length > 0 || memberType == property!.PropertyType) && !Converts(converter, value))
                {
                    return (child.Path, memberType);
                }
            }
            else if (memberType.IsClass && !typeof(IEnumerable).IsAssignableFrom(memberType) && FindUnconvertible(child, memberType) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static bool Converts(TypeConverter converter, string value)
    {
        try
        {
            converter.ConvertFromInvariantString(value);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or NotSupportedException or InvalidCastException
            or OverflowException)
        {
            return false;
        }
    }

    private async Task RunCheckAsync(IStartupCheck check, List<string> failures, CancellationToken ct)
    {
        try
        {
            var result = await check.RunAsync(ct).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                failures.Add($"{check.Name}: {result.Message}");
                Log.CheckFailed(_logger, check.Name, result.ConfigurationKey);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            failures.Add($"{check.Name}: threw {exception.GetType().Name}: {exception.Message}");
            Log.CheckFailed(_logger, check.Name, configurationKey: null);
        }
    }

    // Event ids from TelemetryCatalog. Values are never logged.
    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.OptionsInvalid, EventName = nameof(TelemetryCatalog.OptionsInvalid), Level = LogLevel.Error,
            Message = "Options {OptionsType} failed at {ConfigurationKey}")]
        public static partial void OptionsInvalid(ILogger logger, string? optionsType, string configurationKey);

        [LoggerMessage(EventId = TelemetryCatalog.StartupCheckFailed, EventName = nameof(TelemetryCatalog.StartupCheckFailed),
            Level = LogLevel.Error,
            Message = "Startup check {CheckName} failed at {ConfigurationKey}")]
        public static partial void CheckFailed(ILogger logger, string checkName, string? configurationKey);
    }
}
