using Microsoft.EntityFrameworkCore;
using YAF.Application.Scheduling;
using YAF.Core.Results;

namespace IntegrationTestApp.Jobs;

// The cron job of the test app that does not elevate (07 §5 item 3; plan 0032, T62): it logs the occurrence it runs for and how many notes it
// sees, and changes nothing. Its schedule, 30 February, never occurs: a test that needs occurrences configures another one.
[CronJob(Name, DefaultSchedule = "0 0 30 2 *")]
internal sealed partial class SweepNotes(TestAppContext db, ILogger<SweepNotes> logger) : ICronJob
{
    public const string Name = "testapp.sweep-notes";

    public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
    {
        var notes = await db.Set<NoteData>().CountAsync(ct).ConfigureAwait(false);
        NotesSwept(logger, ctx.ScheduledFor, notes);
        return Result.Success();
    }

    [LoggerMessage(EventId = 9601, Level = LogLevel.Information, Message = "The sweep of {ScheduledFor} saw {Notes} notes")]
    private static partial void NotesSwept(ILogger logger, DateTimeOffset scheduledFor, int notes);
}
