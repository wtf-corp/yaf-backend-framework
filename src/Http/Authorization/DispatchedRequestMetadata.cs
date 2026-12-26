using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using YAF.Application.Authorization;

namespace YAF.Http.Authorization;

/// <summary>
/// The endpoint metadata of a request type, for an endpoint style that builds its metadata itself, such as an MVC convention: the same
/// metadata that <see cref="YafEndpointConventionBuilderExtensions.Dispatches{TRequest}(RouteHandlerBuilder)"/> adds (<c>08</c> §2).
/// </summary>
public static class DispatchedRequestMetadata
{
    /// <summary>
    /// Gives the metadata that names <paramref name="request"/> as the request an endpoint dispatches, for the authorization inventory,
    /// followed by the edge check derived from the request type's marker. Add both to the endpoint, in this order.
    /// </summary>
    /// <param name="request">The type of the request the endpoint dispatches.</param>
    /// <returns>The metadata objects, in the order to add them.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="request"/> is <see cref="SystemOnlyAttribute"/>, or does not carry exactly one authorization marker: it cannot be
    /// mapped to an endpoint.
    /// </exception>
    public static IReadOnlyList<object> For(Type request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capture = new Capture();
        DispatchedRequest.AddTo(capture, request);
        return [.. capture.Metadata];
    }

    // Collects what DispatchedRequest.AddTo adds to a route builder, so that both styles get it from that one place.
    private sealed class Capture : EndpointBuilder, IEndpointConventionBuilder
    {
        public void Add(Action<EndpointBuilder> convention) => convention(this);

        public override Endpoint Build() => throw new NotSupportedException();
    }
}
