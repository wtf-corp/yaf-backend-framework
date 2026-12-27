namespace YAF.Persistence.EfCore;

/// <summary>
/// Marks a member of a data class that is stored as one <c>jsonb</c> column: its value as camelCase JSON, read back whole (<c>05</c> §2,
/// §10). Use it for a small value, or a small collection of values, that is replaced as a whole; map a child entity to a table of its own.
/// </summary>
/// <remarks>
/// <para>
/// YAF's conventions, which <c>AddYafDbContext</c> registers, map the member: a value converter writes and reads the JSON with
/// <see cref="System.Text.Json.JsonSerializerOptions.Web"/>, and a value comparer compares the JSON texts, so a change made inside the value,
/// such as an item added to a list, is saved without assigning a new value. The member's type must be one <see cref="System.Text.Json"/>
/// writes and reads.
/// </para>
/// <para>
/// The column holds the value in clear. The model fails to build with an <see cref="InvalidOperationException"/> when anything stored in it
/// is classified other than public or internal: the member itself, the member of the same name of an interface the class implements, or,
/// anywhere in the stored type, the type, the underlying type of a nullable value, an element of a collection or array, a dictionary key or
/// value, a base type, an interface, or a member of any of them. <c>[StoredInClear]</c> on the member allows personal data in it, also nested
/// personal data; it never allows <c>[SecretData]</c> or <c>[SensitivePersonalData]</c>.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// internal sealed partial class SessionData
/// {
///     [JsonColumn]
///     public List&lt;string&gt; Tags { get; set; } = [];
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class JsonColumnAttribute : Attribute;
