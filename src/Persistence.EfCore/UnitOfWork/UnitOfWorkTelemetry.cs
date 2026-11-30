using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace YAF.Persistence.EfCore.UnitOfWork;

/// <summary>What every <see cref="EfUnitOfWork{TContext}"/> shares: source, meter and log events of <c>YAF.Persistence.EfCore</c>.</summary>
internal static partial class UnitOfWorkTelemetry
{
    private const string Name = "YAF.Persistence.EfCore";

    private static readonly string? s_version = typeof(UnitOfWorkTelemetry).Assembly.GetName().Version?.ToString();

    public static ActivitySource Source { get; } = new(Name, s_version);

    /// <summary>Meter <c>YAF.Persistence.EfCore</c> of the factory, which owns it and disposes it with the host.</summary>
    public static Meter CreateMeter(IMeterFactory meterFactory) => meterFactory.Create(Name, s_version);

    public static partial class Log
    {
        [LoggerMessage(EventId = 2001, EventName = "Retry", Level = LogLevel.Warning,
            Message = "Retrying the unit of work after a transient store failure, attempt {Attempt}")]
        public static partial void Retry(ILogger logger, int attempt);

        [LoggerMessage(EventId = 2002, EventName = "DepthExceeded", Level = LogLevel.Warning,
            Message = "Domain events kept raising further events beyond {Limit} rounds; the unit of work was rolled back")]
        public static partial void DepthExceeded(ILogger logger, int limit);
    }
}
