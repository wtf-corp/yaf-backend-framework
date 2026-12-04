using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

// The permission-checked request: a note of the request's tenant, by id.
[RequiresPermission("notes", "view")]
internal sealed record GetNoteQuery(Guid Id) : IQuery<Result<Guid>>;
