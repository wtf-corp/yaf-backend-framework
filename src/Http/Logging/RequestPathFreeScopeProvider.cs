using System.Collections;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YAF.Http.Logging;

// The scopes of every log record, without a request path (12 §2 rule 3; #1068). ASP.NET Core's hosting opens a scope with RequestId and
// RequestPath for each request; this provider keeps the scope and drops RequestPath, whatever opened it. The logger factory takes the
// IExternalScopeProvider registered in the container in place of its own (Microsoft.Extensions.Logging 11.0.0, LoggerFactory; also
// Microsoft.Extensions.Telemetry 11.0.1, ExtendedLoggerFactory). The scopes themselves, and the trace and span ids of the factory's
// ActivityTrackingOptions, stay with the factory's own provider, which a factory of one provider hands over here.
internal sealed class RequestPathFreeScopeProvider : IExternalScopeProvider
{
    internal const string RequestPath = "RequestPath";

    private readonly IExternalScopeProvider _scopes;

    public RequestPathFreeScopeProvider(IOptionsMonitor<LoggerFilterOptions> filters, IOptions<LoggerFactoryOptions> options)
    {
        using var handover = new Handover();
        using (new LoggerFactory([handover], filters, options))
        {
            _scopes = handover.Scopes!;
        }
    }

    public void ForEachScope<TState>(Action<object?, TState> callback, TState state) => _scopes.ForEachScope(callback, state);

    public IDisposable Push(object? state) =>
        _scopes.Push(state is IReadOnlyList<KeyValuePair<string, object?>> properties && properties.Any(static p => p.Key == RequestPath)
            ? new WithoutRequestPath([.. properties.Where(static p => p.Key != RequestPath)])
            : state);

    // Receives the scope provider of the factory it is given to.
    private sealed class Handover : ILoggerProvider, ISupportExternalScope
    {
        public IExternalScopeProvider? Scopes { get; private set; }

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => Scopes = scopeProvider;

        public ILogger CreateLogger(string categoryName) => throw new NotSupportedException();

        public void Dispose()
        {
        }
    }

    private sealed class WithoutRequestPath(KeyValuePair<string, object?>[] properties) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public int Count => properties.Length;

        public KeyValuePair<string, object?> this[int index] => properties[index];

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)properties).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override string ToString() =>
            string.Join(" ", properties.Select(static p => string.Create(CultureInfo.InvariantCulture, $"{p.Key}:{p.Value}")));
    }
}
