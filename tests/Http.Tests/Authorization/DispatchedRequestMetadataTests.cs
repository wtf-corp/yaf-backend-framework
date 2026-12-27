using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Http.Authorization;

namespace Http.Tests.Authorization;

// 08 §2: For gives a style that builds its own endpoint metadata what .Dispatches<TRequest>() adds, with the same refusals.
public sealed class DispatchedRequestMetadataTests
{
    [Fact]
    public async Task For_ReturnsWhatDispatchesAdds()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();
        app.MapGet("/export", static () => TypedResults.Ok()).Dispatches<ExportSessionsQuery>();
        app.MapGet("/profile", static () => TypedResults.Ok()).Dispatches<ProfileQuery>();
        app.MapGet("/ping", static () => TypedResults.Ok()).Dispatches<PingQuery>();

        foreach (var (route, request) in new[] { ("/export", typeof(ExportSessionsQuery)), ("/profile", typeof(ProfileQuery)), ("/ping", typeof(PingQuery)) })
        {
            var metadata = DispatchedRequestMetadata.For(request);

            metadata.Should().HaveCount(2);
            metadata[0].Should().Be(new DispatchedRequest(request));
            Metadata(app, route).Should().ContainInOrder(metadata);
        }
    }

    [Fact]
    public void For_ASystemOnlyRequest_Throws()
    {
        var create = () => DispatchedRequestMetadata.For(typeof(PurgeSessionsCommand));

        create.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(PurgeSessionsCommand)}*[SystemOnly]*");
    }

    [Fact]
    public void For_ARequestWithoutAMarker_Throws()
    {
        var create = () => DispatchedRequestMetadata.For(typeof(UndeclaredQuery));

        create.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(UndeclaredQuery)}*");
    }

    private static EndpointMetadataCollection Metadata(IEndpointRouteBuilder app, string route) =>
        app.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().Single(endpoint => endpoint.RoutePattern.RawText == route).Metadata;

    private abstract class SessionCapabilities : ICapabilityCatalog
    {
        public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("export"));
    }

    [RequiresPermission("sessions", "export")]
    private abstract record ExportSessionsQuery : IQuery<Result>;

    [UserScoped]
    private abstract record ProfileQuery : IQuery<Result>;

    [AllowAnonymousRequest]
    private abstract record PingQuery : IQuery<Result>;

    [SystemOnly]
    private abstract record PurgeSessionsCommand : ICommand<Result>;

    private abstract record UndeclaredQuery : IQuery<Result>;
}
