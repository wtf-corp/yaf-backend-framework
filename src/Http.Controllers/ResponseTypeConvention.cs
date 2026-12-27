using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace YAF.Http.Controllers;

// 08 §2: an action's endpoint describes the responses of the Send method it calls, with the value type of its request's result, through
// the typed results that a minimal API endpoint returns for the same answer: Send<T> is Ok<T>, Send and SendNoContent are NoContent,
// SendCreated<T> is Created<T> and SendAccepted<T> is Accepted<T>. A failure, whatever its status, is the default response: a problem
// document in application/problem+json. The call is read from the action's IL, or from its state machine's for an async action; an action
// that calls no Send method, or several, gets nothing. A status code or a default response that the action or its controller declares
// itself, with [ProducesResponseType], [ProducesDefaultResponseType] or another IApiResponseMetadataProvider, keeps that declaration.
internal sealed class ResponseTypeConvention : IActionModelConvention
{
    private static readonly Dictionary<short, OpCode> s_opCodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(static field => (OpCode)field.GetValue(null)!).ToDictionary(static code => code.Value);

    private static readonly MethodInfo s_populate =
        typeof(ResponseTypeConvention).GetMethod(nameof(Populate), BindingFlags.NonPublic | BindingFlags.Static)!;

    public void Apply(ActionModel action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (SendOf(action.ActionMethod) is not { } send)
        {
            return;
        }

        var declared = action.Filters.Concat(action.Controller.Filters).OfType<IApiResponseMetadataProvider>().ToList();
        // Only a provider that names a response declares its status: [Produces("application/json")] alone has no type and names none.
        var statusCodes = declared.Where(static provider => provider is not IApiDefaultResponseMetadataProvider && provider.Type is not null)
            .Select(static provider => provider.StatusCode).ToHashSet();
        var builder = new RouteEndpointBuilder(null, RoutePatternFactory.Parse("/"), 0);
        s_populate.MakeGenericMethod(ResultsOf(send)).Invoke(null, [action.ActionMethod, builder]);
        var responses = builder.Metadata.OfType<IProducesResponseTypeMetadata>().Where(response => !statusCodes.Contains(response.StatusCode));
        foreach (var response in responses)
        {
            foreach (var selector in action.Selectors)
            {
                selector.EndpointMetadata.Add(response);
            }
        }

        if (!declared.Exists(static provider => provider is IApiDefaultResponseMetadataProvider))
        {
            action.Filters.Add(new ProblemResponse());
        }
    }

    private static void Populate<TResults>(MethodInfo method, EndpointBuilder builder)
        where TResults : IEndpointMetadataProvider => TResults.PopulateMetadata(method, builder);

    // The typed results a minimal API endpoint returns for the answer of the Send method.
    private static Type ResultsOf(MethodInfo send)
    {
        var success = (send.Name, send.IsGenericMethod) switch
        {
            ("Send", true) => typeof(Ok<>).MakeGenericType(send.GetGenericArguments()),
            ("SendCreated", _) => typeof(Created<>).MakeGenericType(send.GetGenericArguments()),
            ("SendAccepted", _) => typeof(Accepted<>).MakeGenericType(send.GetGenericArguments()),
            _ => typeof(NoContent),
        };
        return typeof(Results<,>).MakeGenericType(success, typeof(ProblemHttpResult));
    }

    // The one Send method of YafControllerBase that the action calls, or null when it calls none or more than one, or one whose value type
    // stays open.
    private static MethodInfo? SendOf(MethodInfo action)
    {
        var bodies = new List<MethodInfo> { action };
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        if (StateMachineOf(action)?.GetMethod(nameof(IAsyncStateMachine.MoveNext), Instance) is { } moveNext)
        {
            bodies.Add(moveNext);
        }

        var sends = bodies.SelectMany(Calls).OfType<MethodInfo>()
            .Where(static method => method.DeclaringType == typeof(YafControllerBase) && method.Name.StartsWith("Send", StringComparison.Ordinal))
            .Distinct().ToList();
        return sends is [{ ContainsGenericParameters: false } send] ? send : null;
    }

    // [AsyncStateMachine] names the state machine of a method in a generic type, or of a generic method, open: the compiler nests it in the
    // declaring type with the method's type parameters after the type's. It is closed with the action's arguments, or null when they do not
    // fit.
    private static Type? StateMachineOf(MethodInfo action)
    {
        var type = action.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
        if (type is not { IsGenericTypeDefinition: true })
        {
            return type;
        }

        Type[] arguments = [.. action.DeclaringType?.GetGenericArguments() ?? [], .. action.IsGenericMethod ? action.GetGenericArguments() : []];
        return arguments.Length == type.GetGenericArguments().Length && !arguments.Any(static argument => argument.IsGenericParameter)
            ? type.MakeGenericType(arguments)
            : null;
    }

    // The methods and constructors the IL of a method names as operands: calls, object creations and delegate targets.
    private static IEnumerable<MethodBase> Calls(MethodInfo method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        var typeArguments = method.DeclaringType is { IsGenericType: true } type ? type.GetGenericArguments() : null;
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (var at = 0; at < il.Length;)
        {
            var code = s_opCodes[il[at] == 0xFE ? unchecked((short)(0xFE00 | il[at + 1])) : il[at]];
            at += code.Size;
            if (code.OperandType == OperandType.InlineMethod
                && method.Module.ResolveMethod(BitConverter.ToInt32(il, at), typeArguments, methodArguments) is { } called)
            {
                yield return called;
            }

            at += code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, at)),
                _ => 4,
            };
        }
    }

    // The default response of a failure: the problem document of IProblemDetailsMapper, in its own media type. The API explorer gives a
    // ProducesResponseTypeAttribute its own media types, where any other provider sets those of every response without its own; no status,
    // as for [ProducesDefaultResponseType].
    private sealed class ProblemResponse() : ProducesResponseTypeAttribute(typeof(ProblemDetails), 0, "application/problem+json"),
        IApiDefaultResponseMetadataProvider;
}
