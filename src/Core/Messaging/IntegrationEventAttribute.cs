using System.Globalization;
using System.Text.RegularExpressions;

namespace YAF.Core.Messaging;

/// <summary>
/// Gives an <see cref="IIntegrationEvent"/> type its name on the wire: <see cref="Name"/> and <see cref="Version"/>, written
/// <c>&lt;name&gt;.v&lt;version&gt;</c>. The CLR name is never sent, so renaming or moving the class changes nothing.
/// </summary>
/// <remarks>
/// The name is lower case: two or more segments of <c>[a-z0-9]</c> separated by dots, where a segment may join its parts with
/// single hyphens, for example <c>conference.catalog.session-published</c>.
/// </remarks>
/// <example>
/// <code language="csharp">
/// [IntegrationEvent("conference.catalog.session-published", version: 1, OnParked = OnParked.SkipAndContinue)]
/// public sealed record SessionPublishedV1(Guid SessionId, string Title, DateTimeOffset StartsAt, int Capacity)
///     : IIntegrationEvent;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed partial class IntegrationEventAttribute : Attribute
{
    /// <summary>Initializes a new instance of the <see cref="IntegrationEventAttribute"/> class.</summary>
    /// <param name="name">The lower-case dotted name of the event, for example <c>conference.catalog.session-published</c>.</param>
    /// <param name="version">The version of the contract, 1 or more.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not lower-case and dotted.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is less than 1.</exception>
    public IntegrationEventAttribute(string name, int version)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!NamePattern().IsMatch(name))
        {
            throw new ArgumentException(
                "The name must be lower-case segments of [a-z0-9] and single hyphens, separated by dots, for example conference.catalog.session-published.",
                nameof(name));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        Name = name;
        Version = version;
        WireName = string.Create(CultureInfo.InvariantCulture, $"{name}.v{version}");
    }

    /// <summary>Gets the name of the event, without the version.</summary>
    public string Name { get; }

    /// <summary>Gets the version of the contract.</summary>
    public int Version { get; }

    /// <summary>Gets the type name on the wire: <c>&lt;name&gt;.v&lt;version&gt;</c>.</summary>
    public string WireName { get; }

    /// <summary>
    /// Gets what the outbox relay does with later events of the same partition key while an event of this type is parked.
    /// Defaults to <see cref="OnParked.Block"/>; the configuration key <c>Outbox:OnParked:&lt;type&gt;</c> overrides it.
    /// </summary>
    public OnParked OnParked { get; init; }

    [GeneratedRegex(@"^[a-z0-9]+(?:-[a-z0-9]+)*(?:\.[a-z0-9]+(?:-[a-z0-9]+)*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
