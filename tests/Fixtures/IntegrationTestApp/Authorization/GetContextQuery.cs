using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace IntegrationTestApp.Authorization;

// The user-scoped request: any authenticated caller may ask with what execution context its request runs.
[UserScoped]
internal sealed record GetContextQuery : IQuery<Result<string>>;
