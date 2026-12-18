using Microsoft.Extensions.Logging;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Application.Sessions.SendSessionReminder;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Reminders;

// SAMPLE-ONLY: the sample has no channel to remind through before M9, so its reminder is a log line with the session's id and the
// idempotency key, both ids, and nothing else (docs/adr/0001-session-reminders-write-a-log-line.md). An app implements ISessionReminders
// with its mail or notification gateway and passes the key on to it.
internal sealed partial class LoggingSessionReminders(ILogger<LoggingSessionReminders> logger) : ISessionReminders
{
    public ValueTask<Result> RemindAsync(SessionId sessionId, string idempotencyKey, CancellationToken ct)
    {
        Reminded(logger, sessionId.Value, idempotencyKey);
        return ValueTask.FromResult(Result.Success());
    }

    [LoggerMessage(EventId = 10001, EventName = "SessionReminded", Level = LogLevel.Information,
        Message = "Reminded of session {SessionId} with idempotency key {IdempotencyKey}")]
    private static partial void Reminded(ILogger logger, Guid sessionId, string idempotencyKey);
}
