using System.Security.Cryptography;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The values <see cref="LogLeaks{TEntryPoint, TDbContext}"/> sends to the app and then looks for in its telemetry (<c>15</c> §5): a synthetic
/// e-mail address and name, as personal data, and a secret. Each holds a random part of its own, new for every instance, and the suite
/// looks for that part, so it finds a marker that was escaped, encoded or cut short as well as the marker itself.
/// </summary>
/// <remarks>The personal data comes from <see cref="SyntheticData"/> and is obviously fake; the secret is random and secures nothing.</remarks>
/// <example>
/// <code>
/// protected override IEnumerable&lt;HttpRequestMessage&gt; Probes(LeakMarkers markers)
/// {
///     yield return new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/sessions", UriKind.Relative))
///     {
///         Content = JsonContent.Create(new { title = markers.Name, contact = markers.Email, code = markers.Secret }),
///     };
/// }
/// </code>
/// </example>
public sealed class LeakMarkers
{
    private readonly string _emailPart = RandomPart();
    private readonly string _namePart = RandomPart();

    /// <summary>Initializes three new markers.</summary>
    public LeakMarkers()
    {
        Email = SyntheticData.Email(1, $"leak{_emailPart}");
        Name = SyntheticData.Name(1, $"Leak{_namePart}");
        Secret = RandomPart();
    }

    /// <summary>Gets a synthetic e-mail address on <c>example.test</c>, such as <c>leak3f…-0001@example.test</c>.</summary>
    public string Email { get; }

    /// <summary>Gets a synthetic name, such as <c>Leak3f… 0001</c>.</summary>
    public string Name { get; }

    /// <summary>Gets a secret: 32 random lower-case hexadecimal digits.</summary>
    public string Secret { get; }

    /// <summary>Gets the three markers, in the order <see cref="Email"/>, <see cref="Name"/>, <see cref="Secret"/>.</summary>
    public IReadOnlyList<string> All => [Email, Name, Secret];

    // What the suite looks for: each marker's random part, named by the kind of marker it belongs to.
    internal IReadOnlyList<(string Kind, string Part)> Parts => [("e-mail", _emailPart), ("name", _namePart), ("secret", Secret)];

    private static string RandomPart() => RandomNumberGenerator.GetHexString(32, lowercase: true);
}
