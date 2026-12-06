namespace YAF.Application.Configuration;

/// <summary>
/// The switches of the host that weaken a control (<c>09</c> §9, ADR-0004): options named <c>Allow…</c> or <c>Disable…</c>, <see langword="false"/>
/// by default. A package adds its switch with <c>AddYafUnsafeOption</c>; a startup check then refuses the switch outside Development unless
/// <c>Security:AcknowledgedUnsafe</c> lists its key.
/// </summary>
public sealed class UnsafeOptionsRegistry
{
    private static readonly string[] s_prefixes = ["Allow", "Disable"];

    private readonly OrderedDictionary<string, string> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the registered switches: each configuration key, in the order registered, with why the switch exists.</summary>
    public IReadOnlyDictionary<string, string> Entries => _entries;

    /// <summary>Registers a switch. Registering a key again keeps the first reason.</summary>
    /// <param name="key">The switch's configuration key, such as <c>Persistence:DisableRowLevelSecurity</c>. Its last segment starts with
    /// <c>Allow</c> or <c>Disable</c>.</param>
    /// <param name="reason">What the switch is for and what it weakens; it is listed on the unsafe-options page.</param>
    /// <exception cref="ArgumentException"><paramref name="key"/> or <paramref name="reason"/> is empty or white space, or the last segment of
    /// <paramref name="key"/> does not start with <c>Allow</c> or <c>Disable</c>.</exception>
    public void Register(string key, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var name = key[(key.LastIndexOf(':', StringComparison.Ordinal) + 1)..];
        if (!s_prefixes.Any(prefix => name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                $"The unsafe option '{key}' must be named Allow… or Disable… in its last segment, such as 'Persistence:DisableRowLevelSecurity'.",
                nameof(key));
        }

        _entries.TryAdd(key, reason);
    }
}
