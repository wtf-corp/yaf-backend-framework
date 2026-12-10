using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

// The system-only request: the app's consumer stores the note it was told about.
[SystemOnly]
internal sealed record StoreNoteCommand(Guid Id) : ICommand<Result>;
