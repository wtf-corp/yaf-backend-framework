using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

// The user-scoped request that changes an aggregate: any authenticated caller may archive a note of the tenant.
[UserScoped]
internal sealed record ArchiveNoteCommand(NoteId Id) : ICommand<Result>;
