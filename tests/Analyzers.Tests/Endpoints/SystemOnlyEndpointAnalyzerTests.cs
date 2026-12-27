using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Endpoints;

namespace Analyzers.Tests.Endpoints;

// 08 §2: a [SystemOnly] request cannot be mapped to an endpoint. YAF8003 reports it at build time, wherever an endpoint names it: a
// MapYaf* helper, .Dispatches<TRequest>(), a Send call of a controller action or [Dispatches(typeof(...))]. The startup refusal stays.
public sealed class SystemOnlyEndpointAnalyzerTests
{
    private const string Usings = """
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Routing;
        using YAF.Application;
        using YAF.Application.Authorization;
        using YAF.Core.Results;
        using YAF.Http.Authorization;
        using YAF.Http.Controllers;
        using YAF.Http.MinimalApis;

        namespace Probe;

        [SystemOnly]
        public sealed record PurgeSessionsCommand : ICommand<Result>;

        [UserScoped]
        public sealed record GetSessionQuery(int Id) : IQuery<Result<int>>;

        """;

    private const string Message =
        ": The request 'Probe.PurgeSessionsCommand' is [SystemOnly] and cannot be mapped to an endpoint; only the service's system actor "
        + "sends it";

    [Fact]
    public async Task MapYafPostOfASystemOnlyRequest_IsYAF8003()
    {
        const string source = Usings + """
            internal static class SessionEndpoints
            {
                public static void Map(IEndpointRouteBuilder routes) =>
                    routes.MapYafPost<PurgeSessionsCommand>("/sessions/purge", static () => TypedResults.Ok());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF8003 YAF.Http routes.MapYafPost<PurgeSessionsCommand>(\"/sessions/purge\", static () => TypedResults.Ok())" + Message);
    }

    [Fact]
    public async Task DispatchesOfIt_IsYAF8003()
    {
        const string source = Usings + """
            internal static class SessionEndpoints
            {
                public static void Map(IEndpointRouteBuilder routes) =>
                    routes.MapPost("/sessions/purge", static () => TypedResults.Ok()).Dispatches<PurgeSessionsCommand>();
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF8003 YAF.Http routes.MapPost(\"/sessions/purge\", static () => TypedResults.Ok()).Dispatches<PurgeSessionsCommand>()" + Message);
    }

    [Fact]
    public async Task SendOfItInAControllerAction_IsYAF8003()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                [HttpPost("purge")]
                public Task<IActionResult> Purge(CancellationToken ct) => SendNoContent(new PurgeSessionsCommand(), ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal("YAF8003 YAF.Http new PurgeSessionsCommand()" + Message);
    }

    [Fact]
    public async Task DispatchesAttributeNamingIt_IsYAF8003()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                [HttpPost("purge")]
                [Dispatches(typeof(PurgeSessionsCommand))]
                public Task<IActionResult> Purge(ICommand<Result> command, CancellationToken ct) => Send(command, ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal("YAF8003 YAF.Http Dispatches(typeof(PurgeSessionsCommand))" + Message);
    }

    [Fact]
    public async Task AUserScopedRequest_IsNotReported()
    {
        const string source = Usings + """
            internal static class SessionEndpoints
            {
                public static void Map(IEndpointRouteBuilder routes)
                {
                    routes.MapYafGet<GetSessionQuery>("/sessions/{id}", static (int id) => TypedResults.Ok());
                    routes.MapGet("/sessions/{id}/title", static (int id) => TypedResults.Ok()).Dispatches<GetSessionQuery>();
                }
            }

            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Get(int id, CancellationToken ct) => Send(new GetSessionQuery(id), ct);

                [Dispatches(typeof(GetSessionQuery))]
                public Task<IActionResult> Find(IQuery<Result<int>> query, CancellationToken ct) => Send(query, ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(source, analyzers: [new SystemOnlyEndpointAnalyzer()]);

    private static string Describe(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.Descriptor.Category} {Text(diagnostic)}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
