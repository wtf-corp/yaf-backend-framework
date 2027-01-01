using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using YAF.Analyzers.Endpoints;
using YAF.Http.Controllers.Registration;

namespace Analyzers.Tests.Endpoints;

// 08 §2: the generator lists each action of a YafControllerBase with the one request its Send call sends, and reports YAF8002 for an action
// it cannot resolve that neither names its request with [Dispatches] nor declares its access with an authorization attribute.
public sealed class ControllerActionGeneratorTests
{
    private const string Usings = """
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using YAF.Application;
        using YAF.Core.Results;
        using YAF.Http.Authorization;
        using YAF.Http.Controllers;

        namespace Probe;

        public sealed record GetSessionQuery(int Id) : IQuery<Result<int>>;
        public sealed record DeleteSessionCommand(int Id) : ICommand<Result>;

        """;

    [Fact]
    public async Task AnActionWithOneSend_IsListedWithItsRequest()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Get(int id, CancellationToken ct) => Send(new GetSessionQuery(id), ct);

                public async Task<IActionResult> Delete(int id, CancellationToken ct)
                {
                    return await SendNoContent(new DeleteSessionCommand(id), ct);
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        RequestOf(result, "Get").Should().Be("Probe.GetSessionQuery");
        RequestOf(result, "Delete").Should().Be("Probe.DeleteSessionCommand");
        RequestOf(result, "Missing").Should().BeNull();
    }

    [Fact]
    public async Task AnActionWithTwoRequests_IsYAF8002()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Get(int id, CancellationToken ct) => Send(new GetSessionQuery(id), ct);

                public Task<IActionResult> Either(int id, CancellationToken ct) =>
                    id > 0 ? Send(new GetSessionQuery(id), ct) : Send(new DeleteSessionCommand(id), ct);
            }
            """;

        using var result = await RunAsync(source);

        Reported(result).Should().Equal("Probe.SessionsController.Either(int, System.Threading.CancellationToken)");
        RequestOf(result, "Either").Should().BeNull();
        RequestOf(result, "Get").Should().Be("Probe.GetSessionQuery");
    }

    [Fact]
    public async Task AnActionWithNoSendAndNoDeclaration_IsYAF8002()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public IActionResult Ping() => Ok();
            }
            """;

        using var result = await RunAsync(source);

        Reported(result).Should().Equal("Probe.SessionsController.Ping()");
        result.Diagnostics.Single().Severity.Should().Be(DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task AnActionWithRequirePermission_IsNotReported()
    {
        const string source = Usings + """
            public sealed class FilesController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                [RequirePermission("sessions", "export")]
                public IActionResult Download() => Ok();

                [NonAction]
                public void Helper()
                {
                }
            }

            [Microsoft.AspNetCore.Authorization.AllowAnonymous]
            public sealed class HealthController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public IActionResult Ping() => Ok();
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        result.Assembly!.GetCustomAttribute<YafControllerActionsAttribute>().Should().BeNull("no action sends a request");
    }

    [Fact]
    public async Task DispatchesAttribute_Wins()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Get(int id, CancellationToken ct) => Send(new GetSessionQuery(id), ct);

                [Dispatches(typeof(DeleteSessionCommand))]
                public Task<IActionResult> Delete(int id, CancellationToken ct) => Send(Build(id), ct);

                [Dispatches(typeof(GetSessionQuery))]
                public Task<IActionResult> Other(int id, CancellationToken ct) => Send(new DeleteSessionCommand(id), ct);

                [NonAction]
                public static IRequest<Result> Build(int id) => new DeleteSessionCommand(id);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        RequestOf(result, "Delete").Should().BeNull("the convention reads [Dispatches] first");
        RequestOf(result, "Other").Should().BeNull("the convention reads [Dispatches] first");
    }

    [Fact]
    public async Task ARequestBuiltInAVariable_IsResolved()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public async Task<IActionResult> Get(int id, CancellationToken ct)
                {
                    var query = new GetSessionQuery(id);
                    return await Send(request: query, ct: ct);
                }

                public Task<IActionResult> Delete([FromBody] DeleteSessionCommand command, CancellationToken ct) => Send(command, ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        RequestOf(result, "Get").Should().Be("Probe.GetSessionQuery");
        RequestOf(result, "Delete").Should().Be("Probe.DeleteSessionCommand");
    }

    [Fact]
    public async Task ARequestOfNoSingleType_IsYAF8002()
    {
        const string source = Usings + """
            public record OpenCommand : ICommand<Result>;

            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Interface(int id, CancellationToken ct)
                {
                    IRequest<Result> request = new DeleteSessionCommand(id);
                    return Send(request, ct);
                }

                public Task<IActionResult> Unsealed(CancellationToken ct) => Send(new OpenCommand(), ct);

                public Task<IActionResult> InALambda(int id, CancellationToken ct)
                {
                    System.Func<Task<IActionResult>> send = () => Send(new DeleteSessionCommand(id), ct);
                    return send();
                }

                public Task<IActionResult> Twice(int id, CancellationToken ct) =>
                    id > 0 ? Send(new DeleteSessionCommand(id), ct) : Send(new DeleteSessionCommand(-id), ct);
            }
            """;

        using var result = await RunAsync(source);

        Reported(result).Should().Equal(
            "Probe.SessionsController.Interface(int, System.Threading.CancellationToken)",
            "Probe.SessionsController.Unsealed(System.Threading.CancellationToken)",
            "Probe.SessionsController.InALambda(int, System.Threading.CancellationToken)",
            "Probe.SessionsController.Twice(int, System.Threading.CancellationToken)");
    }

    [Fact]
    public async Task AControllerNotDerivedFromTheBase_IsIgnored()
    {
        const string source = Usings + """
            public sealed class PlainController : ControllerBase
            {
                public IActionResult Ping() => Ok();
            }

            public static class Hidden
            {
                private sealed class SecretController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
                {
                    public IActionResult Ping() => Ok();
                }
            }

            public abstract class BaseController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public IActionResult Ping() => Ok();
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        result.Assembly!.GetCustomAttribute<YafControllerActionsAttribute>().Should().BeNull();
    }

    // MVC takes no member of object, however far up it is overridden, and no implementation of IDisposable.Dispose as an action
    // (DefaultApplicationModelProvider.IsAction, ASP.NET Core v11.0.1).
    [Fact]
    public async Task Generator_ToStringOverride_IsNoAction()
    {
        const string source = Usings + """
            public abstract class NamedController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public override string ToString() => "named";
            }

            public sealed class SessionsController(IDispatcher dispatcher) : NamedController(dispatcher)
            {
                public override string ToString() => "sessions";
            }
            """;

        using var result = await RunAsync(source);

        Reported(result).Should().BeEmpty();
    }

    [Fact]
    public async Task Generator_DisposeImplementation_IsNoAction()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher), System.IDisposable
            {
                public void Dispose()
                {
                }
            }
            """;

        using var result = await RunAsync(source);

        Reported(result).Should().BeEmpty();
    }

    [Fact]
    public async Task Generator_OverrideOfABaseControllersDispose_IsNoAction()
    {
        const string source = Usings + """
            public abstract class DisposableController(IDispatcher dispatcher) : YafControllerBase(dispatcher), System.IDisposable
            {
                public virtual void Dispose()
                {
                }
            }

            public sealed class SessionsController(IDispatcher dispatcher) : DisposableController(dispatcher)
            {
                public override void Dispose()
                {
                }
            }
            """;

        using var result = await RunAsync(source);

        Reported(result).Should().BeEmpty();
    }

    [Fact]
    public async Task Generator_DisposeThatImplementsNothing_IsAnAction()
    {
        const string source = Usings + """
            public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public void Dispose()
                {
                }
            }
            """;

        using var result = await RunAsync(source);

        Reported(result).Should().Equal("Probe.SessionsController.Dispose()");
    }

    [Fact]
    public async Task Generator_NewMethodThatHidesAnExcludedOne_IsAnAction()
    {
        const string source = Usings + """
            public abstract class DisposableController(IDispatcher dispatcher) : YafControllerBase(dispatcher), System.IDisposable
            {
                public void Dispose()
                {
                }
            }

            public sealed class SessionsController(IDispatcher dispatcher) : DisposableController(dispatcher)
            {
                public new void Dispose()
                {
                }

                public new string ToString() => "sessions";
            }
            """;

        using var result = await RunAsync(source);

        Reported(result).Should().Equal("Probe.SessionsController.Dispose()", "Probe.SessionsController.ToString()");
    }

    // An IDE references another project as a compilation, so the base controller's action has a syntax tree of that other compilation.
    [Fact]
    public async Task Generator_ActionInheritedFromAReferencedProject_RunsWithoutAnException()
    {
        const string baseSource = Usings + """
            public abstract class SessionsControllerBase(IDispatcher dispatcher) : YafControllerBase(dispatcher)
            {
                public Task<IActionResult> Get(int id, CancellationToken ct) => Send(new GetSessionQuery(id), ct);
            }
            """;
        const string source = """
            namespace Probe;

            public sealed class SessionsController(YAF.Application.IDispatcher dispatcher) : SessionsControllerBase(dispatcher);
            """;

        using var result = await GeneratorHarness.RunAsync(source, [new ControllerActionGenerator()], references: [ReferencedProject(baseSource)]);

        Reported(result).Should().Equal("Probe.SessionsControllerBase.Get(int, System.Threading.CancellationToken)");
        var location = result.Diagnostics.Single().Location;
        location.SourceTree!.ToString().Substring(location.SourceSpan.Start, location.SourceSpan.Length).Should().Be("SessionsController");
    }

    private static Task<HarnessResult> RunAsync(string source) => GeneratorHarness.RunAsync(source, [new ControllerActionGenerator()]);

    private static CompilationReference ReferencedProject(string source)
    {
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var project = CSharpCompilation.Create(
            "Referenced",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            platform.Select(static path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        project.GetDiagnostics(TestContext.Current.CancellationToken).Where(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Hidden)
            .Should().BeEmpty("the referenced project compiles");
        return project.ToMetadataReference();
    }

    // The action each diagnostic names, which must all be YAF8002.
    private static List<string> Reported(HarnessResult result)
    {
        result.Diagnostics.Should().OnlyContain(static diagnostic => diagnostic.Id == "YAF8002");
        return [.. result.Diagnostics.Select(static diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Split('\'')[1])];
    }

    // The full name of the request the assembly's registry gives for an action of Probe.SessionsController.
    private static string? RequestOf(HarnessResult result, string action)
    {
        var attribute = result.Assembly!.GetCustomAttribute<YafControllerActionsAttribute>();
        attribute.Should().NotBeNull("the generator emits [assembly: YafControllerActions(...)]");
        var registry = (IActionRequestRegistry)Activator.CreateInstance(attribute!.Registry)!;
        return registry.RequestOf(result.Assembly!.GetType("Probe.SessionsController", throwOnError: true)!, action)?.FullName;
    }
}
