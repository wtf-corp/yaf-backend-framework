using Microsoft.Extensions.Diagnostics.Enrichment;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace YAF.Application.Context;

/// <summary>
/// Adds the values of the execution context's log scope (<see cref="ExecutionContextLogValues"/>) to each log record written inside it
/// (<c>12</c> §1 rule 7), so that they are on the record when it is written, even when it is buffered and the scope has ended by the time
/// a provider reads it. Outside a context it adds nothing. A value is added as the scope holds it: a user's id is already pseudonymised.
/// </summary>
/// <remarks>
/// It finds the scope through the logger factory's scope provider, which it receives as a logger provider that writes nothing; a host
/// whose logger factory does not hand it the provider gets no values from it.
/// </remarks>
internal sealed class ExecutionContextLogEnricher : ILogEnricher, ILoggerProvider, ISupportExternalScope
{
    private IExternalScopeProvider? _scopes;

    /// <inheritdoc/>
    public void Enrich(IEnrichmentTagCollector collector)
    {
        ArgumentNullException.ThrowIfNull(collector);
        var innermost = new Innermost();
        Volatile.Read(ref _scopes)?.ForEachScope(static (scope, found) => found.Values = scope as ExecutionContextLogValues ?? found.Values, innermost);
        foreach (var (name, value) in (IEnumerable<KeyValuePair<string, object?>>?)innermost.Values ?? [])
        {
            if (value is not null)
            {
                collector.Add(name, value);
            }
        }
    }

    /// <inheritdoc/>
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => Volatile.Write(ref _scopes, scopeProvider);

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => NullLogger.Instance;

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    // ForEachScope walks from the outermost scope to the innermost; a nested context's values win.
    private sealed class Innermost
    {
        public ExecutionContextLogValues? Values { get; set; }
    }
}
