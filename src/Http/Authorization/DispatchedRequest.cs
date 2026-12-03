using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using YAF.Application.Authorization;

namespace YAF.Http.Authorization;

/// <summary>
/// The endpoint metadata that names the request an endpoint dispatches, for the authorization inventory (<c>08</c> §2). It is added with
/// the edge check that <see cref="AddTo"/> derives from the request type's marker.
/// </summary>
/// <param name="RequestType">The type of the request the endpoint dispatches.</param>
internal sealed record DispatchedRequest(Type RequestType)
{
    private static readonly AuthorizationPolicy s_authenticated = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

    /// <summary>
    /// Adds to the endpoint the edge check of <paramref name="request"/>'s marker and this metadata: <see cref="RequiresPermissionAttribute"/>
    /// becomes the matching <see cref="RequirePermissionAttribute"/>, <see cref="UserScopedAttribute"/> an authenticated caller and
    /// <see cref="AllowAnonymousRequestAttribute"/> <see cref="AllowAnonymousAttribute"/>.
    /// </summary>
    /// <param name="builder">The route builder of the endpoint.</param>
    /// <param name="request">The request type the endpoint dispatches.</param>
    /// <exception cref="InvalidOperationException">
    /// The request is <see cref="SystemOnlyAttribute"/>, or does not carry exactly one marker: it cannot be mapped to an endpoint.
    /// </exception>
    public static void AddTo(IEndpointConventionBuilder builder, Type request)
    {
        object check = RequestAccess.Of(request).Marker switch
        {
            RequiresPermissionAttribute marker => new RequirePermissionAttribute(marker.Feature, marker.Permission),
            UserScopedAttribute => s_authenticated,
            AllowAnonymousRequestAttribute => new AllowAnonymousAttribute(),
            SystemOnlyAttribute => throw new InvalidOperationException(
                $"Request '{request.FullName}' is [SystemOnly] and cannot be mapped to an endpoint: only the service's system actor sends it."),
            _ => throw new InvalidOperationException(
                $"Request '{request.FullName}' does not carry exactly one authorization marker, so its endpoint would have no declared access."),
        };
        builder.WithMetadata(new DispatchedRequest(request), check);
    }
}
