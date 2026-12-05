using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Logging;
using YAF.Application.Telemetry;

namespace YAF.Application.Context;

/// <summary>
/// Holds one scope's execution context: <see cref="Begin"/> sets it once; <see cref="Current"/> throws when there is none. With a logger
/// factory, <see cref="Begin"/> also opens the context's log scope (<see cref="ExecutionContextLogValues"/>, <c>12</c> §1 rule 6), which
/// ends with the context; without a redactor provider the scope's personal values are erased.
/// </summary>
/// <param name="loggerFactory">The host's logger factory; without one no log scope is opened.</param>
/// <param name="redactors">The host's redactors, one per classification.</param>
internal sealed class ExecutionContextScope(ILoggerFactory? loggerFactory = null, IRedactorProvider? redactors = null)
    : IExecutionContextAccessor, IExecutionContextScopeFactory
{
    private readonly ILogger? _logger = loggerFactory?.CreateLogger(TelemetryCatalog.ApplicationSource);
    private readonly IRedactorProvider _redactors = redactors ?? new ErasingRedactorProvider();
    private IExecutionContext? _current;
    private int _begun;

    /// <inheritdoc/>
    public IExecutionContext Current => Volatile.Read(ref _current) ?? throw new MissingExecutionContextException();

    /// <inheritdoc/>
    public IDisposable Begin(ExecutionContextSeed seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(seed.Actor);
        ArgumentNullException.ThrowIfNull(seed.AdditionalTenants);
        ArgumentException.ThrowIfNullOrWhiteSpace(seed.Origin);
        var context = new SeededExecutionContext(seed);
        if (Interlocked.Exchange(ref _begun, 1) != 0)
        {
            throw new InvalidOperationException("The execution context of this scope was already set.");
        }

        Volatile.Write(ref _current, context);
        return new End(this, _logger?.BeginScope(new ExecutionContextLogValues(context, _redactors)));
    }

    private sealed class End(ExecutionContextScope scope, IDisposable? logScope) : IDisposable
    {
        public void Dispose()
        {
            logScope?.Dispose();
            Volatile.Write(ref scope._current, null);
        }
    }
}
