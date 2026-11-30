using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using YAF.Core.Results;

namespace YAF.Testing;

/// <summary>
/// Compares the error catalogue of a service with its approved file, <c>errors.approved.txt</c> by default, because clients match on error
/// codes and a changed code is a breaking change (<c>03</c> §2.1). The catalogue is written as one line <c>&lt;code&gt; | &lt;Kind&gt; |
/// &lt;template&gt;</c> per error, ordered by code, and compared through <see cref="Approvals.Verify"/>.
/// </summary>
/// <remarks>
/// The errors of an assembly are read from the error registry that its <see cref="YafServiceAttribute"/> names; the error registry
/// generator emits both in a project that sets <c>YafServiceCode</c>. Pass every assembly whose errors a client of the service can receive:
/// the service's own and YAF's, whose codes start with <c>core.</c>. The test project must set
/// <c>&lt;DeterministicSourcePaths&gt;false&lt;/DeterministicSourcePaths&gt;</c>, as for <see cref="Approvals.Verify"/>.
/// </remarks>
/// <example>
/// <code>
/// [Fact]
/// public void ErrorCatalogue_MatchesTheApprovedFile() =>
///     ErrorCatalogAssert.MatchesApproved([typeof(Session).Assembly, typeof(CreateSessionCommand).Assembly]);
/// </code>
/// </example>
public static class ErrorCatalogAssert
{
    /// <summary>
    /// Asserts that the errors declared by <paramref name="assemblies"/> are unique by code and equal the file
    /// <c>&lt;name&gt;.approved.txt</c> in the directory of the calling file.
    /// </summary>
    /// <param name="assemblies">The assemblies whose errors make up the catalogue. One without a <see cref="YafServiceAttribute"/> declares no
    /// errors and adds nothing; an assembly given twice is read once.</param>
    /// <param name="name">The name of the approved file without <c>.approved.txt</c>.</param>
    /// <param name="callerFilePath">Supplied by the compiler; do not pass it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="assemblies"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <exception cref="YafAssertionException">
    /// Two errors share a code: the message names the code and the type and field of each declaration, and no file is compared or written.
    /// Otherwise as <see cref="Approvals.Verify"/>: the approved file is missing or differs, the received file is written and the message
    /// lists the added and removed lines.
    /// </exception>
    public static void MatchesApproved(IEnumerable<Assembly> assemblies, string name = "errors", [CallerFilePath] string callerFilePath = "")
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var errors = assemblies.Distinct().SelectMany(Read).ToList();
        var duplicates = errors
            .GroupBy(error => error.Descriptor.Code, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any())
            .Select(group => $"Error code {group.Key} is declared by more than one type: "
                + string.Join(", ", group.Select(error => $"{error.DeclaringType}.{error.Field}").Order(StringComparer.Ordinal))
                + ". Give one of them an [ErrorCode] with a code of its own.")
            .Order(StringComparer.Ordinal)
            .ToList();
        if (duplicates.Count > 0)
        {
            throw new YafAssertionException(string.Join('\n', duplicates));
        }

        Approvals.Verify(Render(errors.Select(error => error.Descriptor)), name, callerFilePath);
    }

    /// <summary>Writes one line <c>&lt;code&gt; | &lt;Kind&gt; | &lt;template&gt;</c> per descriptor, ordered by code, each ending in <c>\n</c>.</summary>
    internal static string Render(IEnumerable<ErrorDescriptor> descriptors)
    {
        var text = new StringBuilder();
        foreach (var descriptor in descriptors.OrderBy(descriptor => descriptor.Code, StringComparer.Ordinal))
        {
            text.Append(descriptor.Code).Append(" | ").Append(descriptor.Kind.ToString()).Append(" | ").Append(descriptor.MessageTemplate).Append('\n');
        }

        return text.ToString();
    }

    private static IReadOnlyList<ErrorRegistration> Read(Assembly assembly) =>
        assembly.GetCustomAttribute<YafServiceAttribute>() is { } service
            ? ((IErrorRegistry)Activator.CreateInstance(service.ErrorRegistry)!).Errors
            : [];
}
