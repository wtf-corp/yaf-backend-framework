using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace YAF.Analyzers.Handlers;

/// <summary>
/// Which types the generated handler registry can name in its <c>typeof</c>, <c>case</c> and <c>AddScoped</c>, and so register:
/// <see cref="HandlerRegistryGenerator"/> registers a handler only when its type and the type arguments of its contract can be named, and
/// <see cref="DuplicateHandlerAnalyzer"/> counts the same handlers (YAF4005).
/// </summary>
internal static class RegistryNaming
{
    /// <summary>Whether <paramref name="type"/> is outside any generic type and accessible within the compilation's assembly.</summary>
    public static bool CanName(INamedTypeSymbol type, Compilation compilation)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsGenericType)
            {
                return false;
            }
        }

        return compilation.IsSymbolAccessibleWithin(type, compilation.Assembly);
    }

    /// <summary>Whether every one of <paramref name="arguments"/> is accessible within the compilation's assembly.</summary>
    public static bool CanNameAll(ImmutableArray<ITypeSymbol> arguments, Compilation compilation) =>
        arguments.All(argument => compilation.IsSymbolAccessibleWithin(argument, compilation.Assembly));
}
