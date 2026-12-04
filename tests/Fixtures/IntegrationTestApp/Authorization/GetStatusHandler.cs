using YAF.Application;
using YAF.Core.Results;

namespace IntegrationTestApp.Authorization;

internal sealed class GetStatusHandler : IRequestHandler<GetStatusQuery, Result<string>>
{
    public ValueTask<Result<string>> HandleAsync(GetStatusQuery request, CancellationToken ct) => ValueTask.FromResult<Result<string>>("up");
}
