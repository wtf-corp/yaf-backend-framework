using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;

namespace YAF.Http.Authentication;

/// <summary>
/// Answers the outcome of ASP.NET Core authorization (<c>08</c> §3, errors): a forbidden request is a <c>403</c> problem document with
/// <see cref="AuthorizationErrors.Forbidden"/>. A request that needs authentication is challenged as usual, and the challenge of the bearer
/// scheme writes the <c>401</c> problem (<see cref="BearerEvents"/>); an allowed request goes on.
/// </summary>
internal sealed class AuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    /// <inheritdoc/>
    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);
        if (!authorizeResult.Forbidden)
        {
            await _default.HandleAsync(next, context, policy, authorizeResult).ConfigureAwait(false);
            return;
        }

        var mapper = context.RequestServices.GetRequiredService<IProblemDetailsMapper>();
        await TypedResults.Problem(mapper.Map([AuthorizationErrors.Forbidden.ToError()], context)).ExecuteAsync(context).ConfigureAwait(false);
    }
}
