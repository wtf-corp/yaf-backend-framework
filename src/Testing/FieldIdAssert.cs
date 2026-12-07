using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using YAF.Application.Security.Protection;

namespace YAF.Testing;

/// <summary>
/// Compares the field ids of the protected members of a service with its approved file, <c>fields.approved.txt</c> by default, because
/// every stored value of a protected member is bound to its field id: an id that changes or disappears leaves the stored values unreadable
/// (<c>05</c> §6, logical field ids). The ids are written one per line, ordered by id, and compared through <see cref="Approvals.Verify"/>.
/// </summary>
/// <remarks>
/// The ids are read from the data classes in the assemblies that implement <see cref="IProtectedData"/>, which the memento data generator
/// emits for a <c>[MementoData]</c> class with a protected member. A field's id is its <c>[FieldId]</c> pin or <c>&lt;memento
/// type&gt;.&lt;member&gt;</c>. When a memento type or a protected member is renamed, pin the recorded id with <c>[FieldId("…")]</c>; never
/// edit or remove a line of the approved file to make the test pass. Only added lines are a change to accept. The test project must set
/// <c>&lt;DeterministicSourcePaths&gt;false&lt;/DeterministicSourcePaths&gt;</c>, as for <see cref="Approvals.Verify"/>.
/// </remarks>
/// <example>
/// <code>
/// [Fact]
/// public void FieldIds_MatchApproved() =>
///     FieldIdAssert.MatchesApproved([typeof(SpeakerData).Assembly]);
/// </code>
/// </example>
public static class FieldIdAssert
{
    private const string MementoData = "YAF.Persistence.EfCore.MementoDataAttribute";

    /// <summary>
    /// Asserts that the field ids of the protected members declared in <paramref name="assemblies"/> equal the file
    /// <c>&lt;name&gt;.approved.txt</c> in the directory of the calling file.
    /// </summary>
    /// <param name="assemblies">The assemblies that hold the data classes. One without a protected member adds nothing; an assembly given
    /// twice is read once.</param>
    /// <param name="name">The name of the approved file without <c>.approved.txt</c>.</param>
    /// <param name="path">Supplied by the compiler; do not pass it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="assemblies"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <exception cref="YafAssertionException">As <see cref="Approvals.Verify"/>: the approved file is missing or differs, the received file
    /// is written and the message lists the added and removed ids.</exception>
    public static void MatchesApproved(IEnumerable<Assembly> assemblies, string name = "fields", [CallerFilePath] string path = "")
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var fields = assemblies.Distinct().SelectMany(assembly => assembly.GetTypes()).Where(IsData).SelectMany(Fields);
        Approvals.Verify(Render(fields), name, path);
    }

    /// <summary>Writes one line per field with its id, ordered by id, each ending in <c>\n</c>.</summary>
    internal static string Render(IEnumerable<ProtectedField> fields)
    {
        var text = new StringBuilder();
        foreach (var id in fields.Select(field => field.FieldId).Order(StringComparer.Ordinal))
        {
            text.Append(id).Append('\n');
        }

        return text.ToString();
    }

    // A [MementoData] class that implements IProtectedData, which the generator makes of one with a protected member. The attribute lives in
    // YAF.Persistence.EfCore, which this package does not reference, so it is matched by name. Another implementation, such as a test's
    // stand-in, has no stored values and no field ids to keep.
    private static bool IsData(Type type) =>
        type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }
        && typeof(IProtectedData).IsAssignableFrom(type)
        && type.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == MementoData);

    // The fields are an instance member of the interface; a generated data class has a parameterless constructor.
    private static IReadOnlyList<ProtectedField> Fields(Type type) =>
        ((IProtectedData)Activator.CreateInstance(type, nonPublic: true)!).ProtectedFields;
}
