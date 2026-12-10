using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

// The user-scoped request that publishes: any authenticated caller may announce a note, which the app's consumer then stores.
[UserScoped]
internal sealed record AddNoteCommand(Guid Id) : ICommand<Result>;
