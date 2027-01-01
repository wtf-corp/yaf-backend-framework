using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using YAF.Analyzers.Endpoints;

namespace Analyzers.Tests.Endpoints;

// 08 §2: an endpoint holds no logic. YAF8001 reports a repository, a DbContext or a domain type injected into a controller or a minimal API
// endpoint (decision log of plan 0038, 2026-12-22).
public sealed class EndpointInjectionAnalyzerTests
{
    private const string Usings = """
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.EntityFrameworkCore;
        using YAF.Application;
        using YAF.Core.Results;
        using YAF.Http.Controllers;
        using YAF.Http.MinimalApis;
        using IResult = Microsoft.AspNetCore.Http.IResult;

        namespace Probe;

        public sealed record GetSessionQuery(int Id) : IQuery<Result<int>>;

        """;

    [Fact]
    public async Task ARepositoryInAControllersConstructor_IsYAF8001()
    {
        const string source = Usings + """
            public interface ISessionRepository;

            public sealed class SessionsController(IDispatcher dispatcher, ISessionRepository sessions) : YafControllerBase(dispatcher)
            {
                internal ISessionRepository Sessions => sessions;

                public Task<IActionResult> Get(int id, CancellationToken ct) => Send(new GetSessionQuery(id), ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF8001 YAF.Http sessions: The endpoint 'Probe.SessionsController' takes 'Probe.ISessionRepository', a data access or domain "
            + "type; send a request through IDispatcher instead");
    }

    [Fact]
    public async Task ADbContextInAnIEndpointHandler_IsYAF8001()
    {
        const string source = Usings + """
            public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options);

            internal sealed class GetSessionEndpoint : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes)
                {
                    routes.MapGet("/sessions/{id}", HandleAsync);
                    routes.MapGet("/rooms/{id}", static (int id, CatalogDbContext rooms) => TypedResults.Ok());
                }

                private static Task<IResult> HandleAsync(int id, CatalogDbContext db, CancellationToken ct) =>
                    Task.FromResult<IResult>(TypedResults.Ok());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().BeEquivalentTo(
            "YAF8001 YAF.Http rooms: The endpoint 'Probe.GetSessionEndpoint' takes 'Probe.CatalogDbContext', a data access or domain type; "
            + "send a request through IDispatcher instead",
            "YAF8001 YAF.Http db: The endpoint 'Probe.GetSessionEndpoint' takes 'Probe.CatalogDbContext', a data access or domain type; "
            + "send a request through IDispatcher instead");
    }

    [Fact]
    public async Task AnAggregateAsAnActionParameter_IsYAF8001()
    {
        const string source = Usings + """
            public sealed class Session : YAF.Domain.IAggregateRoot
            {
                public System.Collections.Generic.IReadOnlyList<YAF.Domain.Events.IDomainEvent> DomainEvents => [];
                public System.Collections.Generic.IReadOnlyList<YAF.Domain.Events.IDomainEvent> DequeueDomainEvents() => [];
                public Result CheckInvariants() => Result.Success();
            }

            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Get(int id, CancellationToken ct) => Send(new GetSessionQuery(id), ct);

                public Task<IActionResult> Put([FromBody] Session session, CancellationToken ct) => Send(new GetSessionQuery(0), ct);

                [NonAction]
                public void Helper(Session session) { }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Where(static diagnostic => diagnostic.Id == "YAF8001").Select(Describe).Should().Equal(
            "YAF8001 YAF.Http session: The endpoint 'Probe.SessionsController' takes 'Probe.Session', a data access or domain type; "
            + "send a request through IDispatcher instead");
    }

    [Fact]
    public async Task ATypeOfYafDomain_IsYAF8001()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Get(YAF.Domain.AggregateVersion version, CancellationToken ct) => Send(new GetSessionQuery(0), ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF8001 YAF.Http version: The endpoint 'Probe.SessionsController' takes 'YAF.Domain.AggregateVersion', a data access or domain "
            + "type; send a request through IDispatcher instead");
    }

    [Fact]
    public async Task ATypeOfAnAppsDomainAssembly_IsYAF8001()
    {
        var room = CSharpSyntaxTree.ParseText(
            "namespace Probe.Catalog.Domain; public sealed record Room(string Name);", cancellationToken: TestContext.Current.CancellationToken);
        var domain = CSharpCompilation.Create(
                "Probe.Catalog.Domain",
                [room],
                [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .ToMetadataReference();
        const string source = Usings + """
            public sealed class RoomsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Put([FromBody] Probe.Catalog.Domain.Room room, CancellationToken ct) => Send(new GetSessionQuery(0), ct);
            }
            """;

        using var result = await GeneratorHarness.RunAsync(source, analyzers: [new EndpointInjectionAnalyzer()], references: [domain]);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF8001 YAF.Http room: The endpoint 'Probe.RoomsController' takes 'Probe.Catalog.Domain.Room', a data access or domain type; "
            + "send a request through IDispatcher instead");
    }

    // The rule looks inside arrays, Nullable<T> and generic arguments, at any depth (plan 0041, T23).
    [Theory]
    [InlineData("Session[]", "Probe.Session[]")]
    [InlineData("List<Session>", "System.Collections.Generic.List<Probe.Session>")]
    [InlineData("IEnumerable<Session>", "System.Collections.Generic.IEnumerable<Probe.Session>")]
    [InlineData("YAF.Domain.AggregateVersion?", "YAF.Domain.AggregateVersion?")]
    [InlineData("Dictionary<string, List<Session[]>>",
        "System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<Probe.Session[]>>")]
    public async Task Analyzer_WrappedDataAccessType_IsReported(string type, string displayed)
    {
        using var result = await RunAsync(WrappedParameter(type));

        result.Diagnostics.Select(Describe).Should().Equal(
            $"YAF8001 YAF.Http value: The endpoint 'Probe.SessionsController' takes '{displayed}', a data access or domain type; "
            + "send a request through IDispatcher instead");
    }

    [Theory]
    [InlineData("string[]")]
    [InlineData("List<int>")]
    [InlineData("int?")]
    [InlineData("SessionId?")]
    [InlineData("List<SessionId>")]
    [InlineData("List<T[]>")]
    public async Task Analyzer_WrappedOtherType_IsNotReported(string type)
    {
        using var result = await RunAsync(WrappedParameter(type));

        result.Diagnostics.Where(static diagnostic => diagnostic.Id == "YAF8001").Should().BeEmpty();
    }

    [Fact]
    public async Task IDispatcher_IsNotReported()
    {
        const string source = Usings + """
            [YAF.Core.Ids.TypedId]
            public readonly partial record struct SessionId;

            internal sealed class GetSessionEndpoint : IEndpoint
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/sessions/{id}", HandleAsync);

                private static async Task<IResult> HandleAsync(SessionId id, IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
                    TypedResults.Ok(await dispatcher.SendAsync(new GetSessionQuery(0), ct));
            }

            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Get(int id, CancellationToken ct) => Send(new GetSessionQuery(id), ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Where(static diagnostic => diagnostic.Id == "YAF8001").Should().BeEmpty();
    }

    [Fact]
    public async Task AClassThatIsNoEndpoint_IsNotReported()
    {
        const string source = Usings + """
            public interface ISessionRepository;
            public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options);

            internal sealed class GetSessionHandler(ISessionRepository sessions, CatalogDbContext db)
            {
                public Task<int> HandleAsync(GetSessionQuery query, ISessionRepository other) =>
                    Task.FromResult(sessions == other ? query.Id : db.GetHashCode());
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    // T has a constraint that names itself: the rule does not follow constraints, so it ends.
    private static string WrappedParameter(string type) => "using System.Collections.Generic;\n" + Usings + $$"""
        [YAF.Core.Ids.TypedId]
        public readonly partial record struct SessionId;

        public sealed class Session : YAF.Domain.IAggregateRoot
        {
            public IReadOnlyList<YAF.Domain.Events.IDomainEvent> DomainEvents => [];
            public IReadOnlyList<YAF.Domain.Events.IDomainEvent> DequeueDomainEvents() => [];
            public Result CheckInvariants() => Result.Success();
        }

        public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
        {
            public Task<IActionResult> Get<T>({{type}} value, CancellationToken ct) where T : System.IComparable<T> =>
                Send(new GetSessionQuery(0), ct);
        }
        """;

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(source, analyzers: [new EndpointInjectionAnalyzer()]);

    private static string Describe(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.Descriptor.Category} {Text(diagnostic)}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
