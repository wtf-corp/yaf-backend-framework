namespace YAF.Application.Authorization;

/// <summary>
/// Opens a cross-tenant elevation: an explicit, reasoned and recorded scope in which persistence lets the current scope see the rows of every
/// tenant (<c>04</c> §7, <c>09</c> §1 S7). Inject it; nothing else widens tenant visibility.
/// </summary>
/// <remarks>
/// <c>AddYafApplication</c> registers it per scope. While the returned scope is open, <see cref="Context.ITenantScope.IsCrossTenant"/> is
/// <see langword="true"/>; disposing it ends the elevation.
/// </remarks>
/// <example>
/// <code language="csharp">
/// await using (await elevation.CrossTenantAsync("count the sessions of every tenant", ct))
/// {
///     count = await sessions.CountAsync(ct);
/// }
/// </code>
/// </example>
public interface ITenantElevation
{
    /// <summary>
    /// Opens a cross-tenant elevation for the current scope when the actor is a system principal or holds the permission
    /// <c>yaf.cross-tenant</c> in the current tenant. Records <c>elevation.started</c> with <paramref name="reason"/>, and
    /// <c>elevation.ended</c> when the returned scope is disposed.
    /// </summary>
    /// <param name="reason">Why the elevation is needed; recorded with both events. It must not be empty.</param>
    /// <param name="ct">Cancels the permission check.</param>
    /// <returns>The scope of the elevation; disposing it ends the elevation.</returns>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException">An elevation is already open in this scope: elevations cannot be nested.</exception>
    /// <exception cref="ElevationDeniedException">
    /// The actor may not elevate, and <c>authz.denied</c> is recorded. The exception boundary of the pipeline turns it into
    /// <see cref="AuthorizationErrors.Forbidden"/>.
    /// </exception>
    /// <exception cref="Context.MissingExecutionContextException">No entry point has established a context for the scope.</exception>
    ValueTask<IAsyncDisposable> CrossTenantAsync(string reason, CancellationToken ct);
}
