using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace IntegrationTestApp.Processes;

// The compensation of NoteReviewProcess: only the app itself closes a note, so a process manager may send it.
[SystemOnly]
internal sealed record CloseNoteCommand(Guid NoteId) : ICommand<Result>;
