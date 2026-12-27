using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using YAF.Http.Authorization;
using YAF.Http.Controllers.Registration;

namespace YAF.Http.Controllers;

// 08 §2: an action's edge check comes from the marker of the request it dispatches, named with [Dispatches] or listed in the registry of
// its controller's assembly, through what .Dispatches<TRequest>() adds to a minimal API endpoint. An action with neither gets nothing, so
// the fallback policy of AddYafHttp denies it unless it declares its access by hand. A [SystemOnly] request, or one without exactly one
// marker, throws while the application model is built, before the host serves a request.
internal sealed class DispatchedRequestConvention : IActionModelConvention
{
    private readonly ConcurrentDictionary<Assembly, IActionRequestRegistry?> _registries = new();

    public void Apply(ActionModel action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var controller = action.Controller.ControllerType.AsType();
        var request = action.ActionMethod.GetCustomAttribute<DispatchesAttribute>()?.Request
            ?? _registries.GetOrAdd(controller.Assembly, Registry)?.RequestOf(controller, action.ActionMethod.Name);
        if (request is null)
        {
            return;
        }

        var metadata = DispatchedRequestMetadata.For(request);
        foreach (var selector in action.Selectors)
        {
            foreach (var item in metadata)
            {
                selector.EndpointMetadata.Add(item);
            }
        }
    }

    // The registry the assembly names, or none when it has no controller action the generator could list.
    private static IActionRequestRegistry? Registry(Assembly assembly)
    {
        if (assembly.GetCustomAttribute<YafControllerActionsAttribute>()?.Registry is not { } type)
        {
            return null;
        }

        if (!typeof(IActionRequestRegistry).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException(
                $"The controller action registry {type} named by assembly {assembly.GetName().Name} is not an IActionRequestRegistry with a "
                + "public parameterless constructor.");
        }

        return (IActionRequestRegistry)Activator.CreateInstance(type)!;
    }
}
