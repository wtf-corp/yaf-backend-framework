using System.Collections;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;

namespace YAF.Application.Input;

/// <summary>Reads every string of a request for the input guard and names the members whose text is not acceptable.</summary>
internal static class StringReader
{
    /// <summary>How deep values are read below the request; the JSON binding refuses deeper input too (<c>08</c> §3).</summary>
    private const int MaxDepth = 32;

    // The compiled readers of a type's public readable properties, with their camelCase names, built once per type.
    private static readonly ConcurrentDictionary<Type, (string Name, Func<object, object?> Read)[]> s_members = new();

    /// <summary>Reads the request and returns the camelCase path of every string that is not acceptable, in the order read.</summary>
    /// <param name="request">The request to read; it is not changed.</param>
    /// <returns>The paths; empty when every string is acceptable.</returns>
    public static IReadOnlyList<string> InvalidTargets(object request)
    {
        var targets = new List<string>();
        foreach (var (name, read) in Members(request.GetType()))
        {
            Walk(read(request), name, 1, targets);
        }

        return targets;
    }

    /// <summary>Tells whether a text holds no control character other than tab, CR and LF, and no unpaired surrogate.</summary>
    /// <param name="text">The text to check.</param>
    /// <returns><see langword="true"/> when the text is acceptable.</returns>
    private static bool IsAcceptable(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(c) || (char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            {
                return false;
            }
        }

        return true;
    }

    private static void Walk(object? value, string path, int depth, List<string> targets)
    {
        switch (value)
        {
            case null:
                return;
            case string text:
                if (!IsAcceptable(text))
                {
                    targets.Add(path);
                }

                return;
            case IEnumerable when depth >= MaxDepth:
                targets.Add(path);
                return;
            case IDictionary dictionary:
                // Keys and values are reported at the dictionary's path, so that no key, which is input, appears in the error.
                var entries = new List<string>();
                foreach (DictionaryEntry entry in dictionary)
                {
                    Walk(entry.Key, path, depth + 1, entries);
                    Walk(entry.Value, path, depth + 1, entries);
                }

                if (entries.Count > 0)
                {
                    targets.Add(path);
                }

                return;
            case IEnumerable items:
                var index = 0;
                foreach (var item in items)
                {
                    Walk(item, $"{path}[{index++}]", depth + 1, targets);
                }

                return;
            default:
                var members = Members(value.GetType());
                if (members.Length > 0 && depth >= MaxDepth)
                {
                    targets.Add(path);
                    return;
                }

                foreach (var (name, read) in members)
                {
                    Walk(read(value), $"{path}.{name}", depth + 1, targets);
                }

                return;
        }
    }

    // Types of the System namespaces (numbers, dates, ids, Type, Uri, …) carry no caller text that a property would reach, and some of them
    // return their own type from a property (DateTime.Date), so they are not read.
    private static (string Name, Func<object, object?> Read)[] Members(Type type) =>
        type.Namespace is { } ns && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal))
            ? []
            : s_members.GetOrAdd(type, static type =>
            [
                .. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(property => property.GetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0)
                    .Select(property => (JsonNamingPolicy.CamelCase.ConvertName(property.Name), Compile(type, property))),
            ]);

    private static Func<object, object?> Compile(Type type, PropertyInfo property)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var read = Expression.Convert(Expression.Property(Expression.Convert(instance, type), property), typeof(object));
        return Expression.Lambda<Func<object, object?>>(read, instance).Compile();
    }
}
