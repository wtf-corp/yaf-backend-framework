using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace YAF.Application.Configuration;

// The monitor of an options class registered with reloadable: true (10 §1 rule 6). Its Starter creates it while the host starts, after the
// startup checks have validated the value, so no reload is missed; it builds the value again each time the configuration reloads. A reload
// that fails validation, or that the binder cannot convert, is logged with the key of each failing member, or the section when no member is
// named, and rejected; the previous value stays. The failure's text can quote the value, so it is not logged (12 §2).
internal sealed partial class LastValidOptionsMonitor<TOptions> : IOptionsMonitor<TOptions>, IDisposable
    where TOptions : class
{
    private readonly IOptionsFactory<TOptions> _factory;
    private readonly string _section;
    private readonly ILogger _logger;
    private readonly IDisposable? _reloads;
    private readonly Lock _lock = new();
    private TOptions _current;
    private Action<TOptions, string?>? _listeners;

    public LastValidOptionsMonitor(IOptionsFactory<TOptions> factory, IConfiguration? configuration, string section, ILoggerFactory? loggerFactory)
    {
        _factory = factory;
        _section = section;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger("YAF.Application.Configuration.LastValidOptionsMonitor");
        _current = factory.Create(Options.DefaultName);
        _reloads = configuration is null ? null : ChangeToken.OnChange(() => configuration.GetReloadToken(), Reload);
    }

    public TOptions CurrentValue => Volatile.Read(ref _current);

    // Only the default name is bound by AddYafOptions; any other name gets the same value.
    public TOptions Get(string? name) => CurrentValue;

    public IDisposable OnChange(Action<TOptions, string?> listener)
    {
        lock (_lock)
        {
            _listeners += listener;
        }

        return new Subscription(this, listener);
    }

    public void Dispose() => _reloads?.Dispose();

    private void Reload()
    {
        TOptions options;
        try
        {
            options = _factory.Create(Options.DefaultName);
        }
        catch (OptionsValidationException exception)
        {
            foreach (var failure in exception.Failures)
            {
                Log.ReloadRejected(_logger, typeof(TOptions).FullName, KeyOf(failure));
            }

            return;
        }
        catch (InvalidOperationException)
        {
            Log.ReloadRejected(_logger, typeof(TOptions).FullName, _section);
            return;
        }

        Volatile.Write(ref _current, options);
        Action<TOptions, string?>? listeners;
        lock (_lock)
        {
            listeners = _listeners;
        }

        listeners?.Invoke(options, Options.DefaultName);
    }

    // The generated validator leads each failure with the member's path, such as "Port: …" or "Inner.Port: …". Only a path whose every step
    // is a public property of the options class is taken, so no other text of the failure reaches the log.
    private string KeyOf(string failure)
    {
        var end = failure.IndexOf(": ", StringComparison.Ordinal);
        if (end <= 0)
        {
            return _section;
        }

        var path = failure[..end].Split('.');
        var type = typeof(TOptions);
        foreach (var step in path)
        {
            type = type.GetProperty(step, BindingFlags.Public | BindingFlags.Instance)?.PropertyType;
            if (type is null)
            {
                return _section;
            }
        }

        return _section + ":" + string.Join(':', path);
    }

    /// <summary>Creates the monitor while the host starts; a value that fails here is reported by the startup checks, not again.</summary>
    internal sealed class Starter(IServiceProvider services) : IAsyncStartupValidator
    {
        public Task ValidateAsync(CancellationToken cancellationToken)
        {
            try
            {
                _ = services.GetRequiredService<IOptionsMonitor<TOptions>>();
            }
            catch (Exception exception) when (exception is OptionsValidationException or InvalidOperationException)
            {
                // StartupChecks has reported this failure and stops the start.
            }

            return Task.CompletedTask;
        }
    }

    private sealed class Subscription(LastValidOptionsMonitor<TOptions> monitor, Action<TOptions, string?> listener) : IDisposable
    {
        public void Dispose()
        {
            lock (monitor._lock)
            {
                monitor._listeners -= listener;
            }
        }
    }

    // Event id 1006 of YAF.Application's range, allocated to this event by plan 0020; TelemetryCatalog lists it once it exists (T11).
    private static partial class Log
    {
        [LoggerMessage(EventId = 1006, EventName = "OptionsReloadRejected", Level = LogLevel.Error,
            Message = "Reload of options {OptionsType} was rejected at {ConfigurationKey}; the previous value stays")]
        public static partial void ReloadRejected(ILogger logger, string? optionsType, string configurationKey);
    }
}
