using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using YAF.Analyzers.Handlers;

namespace YAF.Analyzers.Endpoints;

/// <summary>
/// Emits, in a compilation with a controller derived from <c>YAF.Http.Controllers.YafControllerBase</c>, the assembly's
/// <c>[assembly: YafControllerActions(…)]</c> and the file-local <c>YAF.Generated.YafControllerActionRegistry</c> it names (08 §2): for each
/// action, the type of the one request its <c>Send</c> method sends, so that the action's edge check is derived from the request's marker.
/// </summary>
/// <remarks>
/// Deny by default: an action is listed only when its body names exactly one <c>Send</c> method of <c>YafControllerBase</c>, called directly
/// (not in a lambda or local function, as the IL that <c>ResponseTypeConvention</c> reads), with a request whose static type is a sealed
/// class or a struct that the registry can name; and when no other action of the controller has the same name. Any other action that names
/// its request with <c>[Dispatches]</c>, or declares its access with an authorization attribute on itself or its controller, is left out;
/// the rest are <c>YAF8002</c>. A controller the registry cannot name (private, generic, or inside a generic type) is ignored: none of its
/// actions is listed.
/// </remarks>
[Generator(LanguageNames.CSharp)]
internal sealed class ControllerActionGenerator : IIncrementalGenerator
{
    public static readonly DiagnosticDescriptor UnresolvedAction = new(
        "YAF8002",
        "Controller action's request cannot be determined",
        "The action '{0}' does not send exactly one request of a sealed type; name it with [Dispatches(typeof(...))], or declare the action's "
            + "access with an authorization attribute if it dispatches none",
        "YAF.Http",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A controller action's edge check is derived from the marker of the request it sends. The generator finds the request in "
            + "the action's one Send call; an action whose request it cannot find would have no edge check and be denied.");

    private const string ControllerBaseName = "YAF.Http.Controllers.YafControllerBase";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var controllers = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                static (syntax, token) => ToController(syntax, token))
            .Collect();

        context.RegisterSourceOutput(controllers, static (output, controllers) => Emit(output, controllers));
    }

    private static Controller? ToController(GeneratorSyntaxContext syntax, CancellationToken token)
    {
        var compilation = syntax.SemanticModel.Compilation;
        if (compilation.GetTypeByMetadataName(ControllerBaseName) is not { } controllerBase
            || syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, token) is not INamedTypeSymbol { IsAbstract: false } type
            || !DerivesFrom(type, controllerBase)
            || HasAttribute(type, "Microsoft.AspNetCore.Mvc.NonControllerAttribute")
            || !RegistryNaming.CanName(type, compilation))
        {
            return null;
        }

        var actions = Actions(type, controllerBase, compilation);
        var declared = Hierarchy(type, controllerBase).Any(HasAuthorization);
        var entries = new List<(string Action, string Request)>();
        var unresolved = new List<(Location Location, string Action)>();
        foreach (var action in actions)
        {
            var dispatches = HasAttribute(action, "YAF.Http.Controllers.DispatchesAttribute");
            var request = dispatches || actions.Count(other => other.Name == action.Name) > 1
                ? null
                : RequestOf(action, controllerBase, compilation, token);
            if (request is not null)
            {
                entries.Add((action.Name, request));
            }
            else if (!dispatches && !declared && !HasAuthorization(action))
            {
                var location = action.Locations.FirstOrDefault(location => location.SourceTree is { } tree && compilation.ContainsSyntaxTree(tree))
                    ?? type.Locations[0];
                unresolved.Add((location, action.ToDisplayString()));
            }
        }

        return new Controller(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), entries, unresolved);
    }

    // The public instance methods MVC takes as the controller's actions, the most derived of each overridden one, down to YafControllerBase.
    private static List<IMethodSymbol> Actions(INamedTypeSymbol type, INamedTypeSymbol controllerBase, Compilation compilation)
    {
        var dispose = compilation.GetSpecialType(SpecialType.System_IDisposable).GetMembers(nameof(IDisposable.Dispose)).FirstOrDefault();
        var actions = new List<IMethodSymbol>();
        var overridden = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        foreach (var current in Hierarchy(type, controllerBase))
        {
            foreach (var method in current.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.OverriddenMethod is { } baseMethod)
                {
                    overridden.Add(baseMethod);
                }

                if (method is { MethodKind: MethodKind.Ordinary, DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsAbstract: false, IsGenericMethod: false }
                    && !overridden.Contains(method)
                    && !IsObjectMemberOrDispose(method, dispose)
                    && !HasAttribute(method, "Microsoft.AspNetCore.Mvc.NonActionAttribute"))
                {
                    actions.Add(method);
                }
            }
        }

        return actions;
    }

    // As MVC's DefaultApplicationModelProvider.IsAction decides it: from the method's first declaration, which a 'new' method is itself.
    private static bool IsObjectMemberOrDispose(IMethodSymbol method, ISymbol? dispose)
    {
        var original = method;
        while (original.OverriddenMethod is { } baseMethod)
        {
            original = baseMethod;
        }

        return original.ContainingType.SpecialType == SpecialType.System_Object
            || (dispose is not null
                && SymbolEqualityComparer.Default.Equals(original.ContainingType.FindImplementationForInterfaceMember(dispose), original));
    }

    // The full name of the one request the action sends, or null when the generator cannot tell which. The body of an action inherited from
    // another project cannot be read: a build gives no source for it, an IDE a syntax tree this compilation has no semantic model for.
    private static string? RequestOf(IMethodSymbol action, INamedTypeSymbol controllerBase, Compilation compilation, CancellationToken token)
    {
        if (action.DeclaringSyntaxReferences.FirstOrDefault() is not { } reference
            || !compilation.ContainsSyntaxTree(reference.SyntaxTree)
            || reference.GetSyntax(token) is not MethodDeclarationSyntax declaration
            || ((SyntaxNode?)declaration.Body ?? declaration.ExpressionBody) is not { } body)
        {
            return null;
        }

        var model = compilation.GetSemanticModel(declaration.SyntaxTree);
        var sends = body.DescendantNodes().OfType<SimpleNameSyntax>()
            .Where(name => model.GetSymbolInfo(name, token).Symbol is IMethodSymbol method
                && SymbolEqualityComparer.Default.Equals(method.OriginalDefinition.ContainingType, controllerBase)
                && method.Name.StartsWith("Send", StringComparison.Ordinal))
            .ToList();
        if (sends.Count != 1
            || Invocation(sends[0]) is not { } invocation
            || sends[0].Ancestors().TakeWhile(node => node != body).Any(static node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            || model.GetOperation(invocation, token) is not IInvocationOperation call
            || call.Arguments.FirstOrDefault(static argument => argument.Parameter?.Ordinal == 0)?.Value is not { } value)
        {
            return null;
        }

        var request = value is IConversionOperation { IsImplicit: true } conversion ? conversion.Operand.Type : value.Type;
        return request is INamedTypeSymbol { IsAbstract: false } named
            && (named.TypeKind == TypeKind.Struct || (named.TypeKind == TypeKind.Class && named.IsSealed))
            && RegistryNaming.CanName(named, compilation)
                ? named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                : null;
    }

    // The invocation the name is the called method of, or null when the name is a method group passed on.
    private static InvocationExpressionSyntax? Invocation(SimpleNameSyntax name)
    {
        var callee = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? (ExpressionSyntax)access : name;
        return callee.Parent is InvocationExpressionSyntax invocation && invocation.Expression == callee ? invocation : null;
    }

    private static IEnumerable<INamedTypeSymbol> Hierarchy(INamedTypeSymbol type, INamedTypeSymbol controllerBase)
    {
        for (var current = type; current is not null && !SymbolEqualityComparer.Default.Equals(current, controllerBase); current = current.BaseType)
        {
            yield return current;
        }
    }

    private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol controllerBase)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, controllerBase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAttribute(ISymbol symbol, string name) =>
        symbol.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == name);

    // An access declared by hand: [Authorize], [AllowAnonymous], [RequirePermission] or another attribute ASP.NET Core authorization reads.
    private static bool HasAuthorization(ISymbol symbol) =>
        symbol.GetAttributes().Any(static attribute => attribute.AttributeClass?.AllInterfaces.Any(static contract => contract.ToDisplayString()
            is "Microsoft.AspNetCore.Authorization.IAuthorizeData"
            or "Microsoft.AspNetCore.Authorization.IAllowAnonymous"
            or "Microsoft.AspNetCore.Authorization.IAuthorizationRequirementData") == true);

    private static void Emit(SourceProductionContext output, ImmutableArray<Controller?> found)
    {
        // A partial controller declared with a base list in several places is found once per declaration, and an action of a base
        // controller once per controller.
        var controllers = found.OfType<Controller>().GroupBy(static controller => controller.Name).Select(static group => group.First()).ToList();
        foreach (var (location, action) in controllers.SelectMany(static controller => controller.Unresolved).Distinct())
        {
            output.ReportDiagnostic(Diagnostic.Create(UnresolvedAction, location, action));
        }

        var cases = new StringBuilder();
        foreach (var controller in controllers.Where(static controller => controller.Entries.Count > 0))
        {
            cases.Append("            if (controller == typeof(").Append(controller.Name).AppendLine("))")
                .AppendLine("            {")
                .AppendLine("                return action switch")
                .AppendLine("                {");
            foreach (var (action, request) in controller.Entries)
            {
                cases.Append("                    ").Append(SymbolDisplay.FormatLiteral(action, quote: true))
                    .Append(" => typeof(").Append(request).AppendLine("),");
            }

            cases.AppendLine("                    _ => null,")
                .AppendLine("                };")
                .AppendLine("            }")
                .AppendLine();
        }

        if (cases.Length == 0)
        {
            return;
        }

        output.AddSource("YAF.ControllerActionRegistry.g.cs", $$"""
            // <auto-generated/>
            #nullable enable
            [assembly: global::YAF.Http.Controllers.Registration.YafControllerActions(typeof(global::YAF.Generated.YafControllerActionRegistry))]

            namespace YAF.Generated
            {
                file sealed class YafControllerActionRegistry : global::YAF.Http.Controllers.Registration.IActionRequestRegistry
                {
                    public global::System.Type? RequestOf(global::System.Type controller, string action)
                    {
            {{cases}}                return null;
                    }
                }
            }

            """);
    }

    private sealed record Controller(string Name, List<(string Action, string Request)> Entries, List<(Location Location, string Action)> Unresolved);
}
