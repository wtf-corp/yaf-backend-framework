using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace YAF.Application.Authorization;

/// <summary>
/// The features of the catalogues that <c>AddCapabilities</c> registered, read once when the application is configured, after the built-in
/// feature <c>yaf</c>. One instance per service collection; a catalogue registered again is read once.
/// </summary>
internal sealed class CapabilityProvider : ICapabilityProvider
{
    private readonly List<Feature> _features = [];
    private readonly Dictionary<(string Feature, string Permission), Permission> _permissions = [];
    private readonly HashSet<Type> _catalogs = [];

    public CapabilityProvider() =>
        Store([Feature.Define("yaf", Permission.Define("cross-tenant", privileged: true))]);

    public IReadOnlyList<Feature> Features => _features;

    public Permission? Find(string feature, string permission) => _permissions.GetValueOrDefault((feature, permission));

    /// <summary>Reads the public static <see cref="Feature"/> fields of <paramref name="catalog"/>, unless it was read already.</summary>
    /// <param name="catalog">The catalogue type.</param>
    /// <exception cref="InvalidOperationException">
    /// A field is <see langword="null"/>, a feature's name is taken, a feature declares a permission twice, or a name is not lower-case letters,
    /// digits and <c>-</c> (<c>.</c> too for a permission). Every such fault of the catalogue is named in one message.
    /// </exception>
    public void Add([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] Type catalog)
    {
        if (_catalogs.Contains(catalog))
        {
            return;
        }

        var faults = new List<string>();
        var features = new List<Feature>();
        var names = _features.Select(feature => feature.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var field in catalog.GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.FieldType == typeof(Feature)))
        {
            if (field.GetValue(null) is not Feature feature)
            {
                faults.Add($"field {field.Name} is null");
                continue;
            }

            Check(feature, names, faults);
            features.Add(feature);
        }

        if (faults.Count > 0)
        {
            throw new InvalidOperationException($"The capability catalogue {catalog} is invalid: {string.Join("; ", faults)}.");
        }

        _catalogs.Add(catalog);
        Store(features);
    }

    private static void Check(Feature feature, HashSet<string> names, List<string> faults)
    {
        if (!IsValid(feature.Name, allowDot: false))
        {
            faults.Add($"feature name '{feature.Name}' is not made of lower-case letters, digits and '-'");
        }

        if (!names.Add(feature.Name))
        {
            faults.Add($"feature '{feature.Name}' is declared twice");
        }

        var permissions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var permission in feature.All)
        {
            if (!IsValid(permission.Name, allowDot: true))
            {
                faults.Add($"permission name '{permission.Name}' of feature '{feature.Name}' is not made of lower-case letters, digits, '-' and '.'");
            }

            if (!permissions.Add(permission.Name))
            {
                faults.Add($"feature '{feature.Name}' declares permission '{permission.Name}' twice");
            }
        }
    }

    private static bool IsValid(string name, bool allowDot) =>
        name.Length > 0 && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' || (allowDot && c == '.'));

    private void Store(IEnumerable<Feature> features)
    {
        foreach (var feature in features)
        {
            _features.Add(feature);
            foreach (var permission in feature.All)
            {
                _permissions.Add((feature.Name, permission.Name), permission);
            }
        }
    }
}
