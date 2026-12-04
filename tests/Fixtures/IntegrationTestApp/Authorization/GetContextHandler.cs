using YAF.Application;
using YAF.Application.Context;
using YAF.Core.Results;

namespace IntegrationTestApp.Authorization;

// Answers "kind|user|tenant|origin" of the request's execution context.
internal sealed class GetContextHandler(IExecutionContextAccessor accessor) : IRequestHandler<GetContextQuery, Result<string>>
{
    public ValueTask<Result<string>> HandleAsync(GetContextQuery request, CancellationToken ct)
    {
        var context = accessor.Current;
        return ValueTask.FromResult<Result<string>>($"{context.Actor.Kind}|{context.Actor.UserId}|{context.TenantId}|{context.Origin}");
    }
}
