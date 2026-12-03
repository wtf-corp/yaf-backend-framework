using System.Reflection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Registration;

namespace YAF.Application.Input;

/// <summary>
/// Refuses to start when a declared request has a <see cref="MarkupAttribute"/> member, on the request or on a type it holds: no markup
/// sanitizer can be registered before the adapter package <c>YAF.Markup.HtmlSanitizer</c> exists (<c>04</c> §3; <c>18</c> §2). Reports every
/// such member together.
/// </summary>
/// <remarks>
/// It checks in <see cref="StartingAsync"/>, as <see cref="HandlerStartupCheck"/> does, so that the host fails before any hosted service starts.
/// </remarks>
internal sealed class MarkupStartupCheck(ApplicationRegistrations registrations) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => Check();

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private Task Check()
    {
        var problems = registrations.Registries
            .SelectMany(registry => registry.DeclaredRequests)
            .Distinct()
            .SelectMany(request => MarkupMembers(request, prefix: null, onPath: [])
                .Select(member => $"Request {request.FullName} has the [Markup] member {member}, and no markup sanitizer can be registered: "
                    + "the sanitizer comes with the adapter package YAF.Markup.HtmlSanitizer. Remove [Markup] until then."))
            .Order(StringComparer.Ordinal)
            .ToList();
        return problems.Count == 0
            ? Task.CompletedTask
            : throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
    }

    /// <summary>The dotted paths of the <see cref="MarkupAttribute"/> members of <paramref name="type"/> and of the types its members hold.</summary>
    /// <remarks><paramref name="onPath"/> holds the types being walked above this one, so that a cycle ends and a type held twice is reported twice.</remarks>
    private static IEnumerable<string> MarkupMembers(Type type, string? prefix, HashSet<Type> onPath)
    {
        if (IsSystemType(type) || !onPath.Add(type))
        {
            yield break;
        }

        try
        {
            var markupParameters = MarkupParameters(type);
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var path = prefix is null ? property.Name : $"{prefix}.{property.Name}";
                if (property.IsDefined(typeof(MarkupAttribute)) || markupParameters.Contains(property.Name))
                {
                    yield return path;
                }

                foreach (var held in HeldTypes(property.PropertyType))
                {
                    foreach (var member in MarkupMembers(held, path, onPath))
                    {
                        yield return member;
                    }
                }
            }
        }
        finally
        {
            onPath.Remove(type);
        }
    }

    // On a positional record the attribute may sit on the constructor parameter, which has the property's name. A derived record that
    // passes a parameter to its base inherits the base's property, so the constructors of every type up the chain are read.
    private static HashSet<string?> MarkupParameters(Type type)
    {
        var names = new HashSet<string?>(StringComparer.Ordinal);
        for (var current = type; current is not null; current = current.BaseType)
        {
            names.UnionWith(current.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .SelectMany(constructor => constructor.GetParameters())
                .Where(parameter => parameter.IsDefined(typeof(MarkupAttribute)))
                .Select(parameter => parameter.Name));
        }

        return names;
    }

    /// <summary>The type itself, and the element and type arguments of arrays, sequences and dictionaries.</summary>
    private static IEnumerable<Type> HeldTypes(Type type) =>
        type.IsArray ? HeldTypes(type.GetElementType()!)
        : type.IsGenericType ? type.GetGenericArguments().SelectMany(HeldTypes).Prepend(type)
        : [type];

    // Types of the System namespaces carry no member that an app marks, as in the input guard's reader.
    private static bool IsSystemType(Type type) =>
        type.Namespace is { } ns && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal));
}
