using YAF.Core.Results;

namespace YAF.Application.Authorization;

/// <summary>
/// Decides whether the current caller may touch one resource, such as a particular registration. A handler calls it after loading the
/// resource; the rule is the service's.
/// </summary>
/// <typeparam name="TResource">The type of resource checked.</typeparam>
public interface IResourceAuthorizer<in TResource>
{
    /// <summary>Decides whether the current caller may touch <paramref name="resource"/>.</summary>
    /// <param name="resource">The resource the handler is about to read or change.</param>
    /// <param name="ct">A token that cancels the check.</param>
    /// <returns>A success, or the failure for the handler to return, such as <see cref="AuthorizationErrors.Forbidden"/>.</returns>
    ValueTask<Result> AuthorizeAsync(TResource resource, CancellationToken ct);
}
