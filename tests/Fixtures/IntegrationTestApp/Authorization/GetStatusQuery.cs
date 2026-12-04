using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace IntegrationTestApp.Authorization;

// The anonymous request: the app's status, open to any caller.
[AllowAnonymousRequest]
internal sealed record GetStatusQuery : IQuery<Result<string>>;
