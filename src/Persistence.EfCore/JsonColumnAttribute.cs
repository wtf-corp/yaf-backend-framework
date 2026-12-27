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
/// is classified other than public or internal: the member itself, the member of the same name of an interface the class implements (the
/// memento's), or, anywhere in what the serializer writes, a type, the underlying type of a nullable value, an element of a collection or
/// array, a dictionary key or value, a type declared with <c>[JsonDerivedType]</c>, or a written member of any of them, read also on the
/// interfaces a type implements and on the base declaration of an overridden member. It fails too when the
/// declaration does not show what is written: a part typed <see cref="object"/>, <c>JsonElement</c>, <c>JsonDocument</c> or <c>JsonNode</c>, an
/// abstract type or interface without declared derived types, extension data, or a converter other than those of
/// <see cref="System.Text.Json"/>, of smart enumerations and of typed ids.
/// </para>
/// <para>
/// <c>[StoredInClear]</c> allows personal data in the column, also nested personal data; it never allows <c>[SecretData]</c> or
/// <c>[SensitivePersonalData]</c>. When the member implements a memento member, put the marker on the memento member, where the audit trail
/// reads it; a marker on the data class member alone is not counted.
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
