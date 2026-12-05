using System.Globalization;
using Microsoft.Extensions.Logging.Testing;

namespace YAF.Testing;

/// <summary>
/// Asserts that a value, such as a piece of synthetic personal data or a secret a test sent, appears in no log record (<c>12</c> §2: logs
/// carry names, ids and error codes, never values). A record is searched in its formatted message, its state properties, its scopes and the
/// messages of its exception and the inner exceptions. A failed assertion throws <see cref="YafAssertionException"/>, which names each
/// offending record by its category and event id and where the value was found, never the value itself.
/// </summary>
/// <example>
/// <code>
/// var logs = new FakeLogCollector();
/// var service = new RegistrationService(new FakeLogger&lt;RegistrationService&gt;(logs));
///
/// service.Register(SyntheticData.Email(1));
///
/// LogAssert.ContainsNo(logs, SyntheticData.Email(1));
/// </code>
/// </example>
public static class LogAssert
{
    /// <summary>Asserts that no record collected by <paramref name="logs"/> contains <paramref name="value"/> (ordinal comparison).</summary>
    /// <param name="logs">The collector the loggers under test write to; its records are read, not cleared.</param>
    /// <param name="value">The value that must not be logged; not empty.</param>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty.</exception>
    /// <exception cref="YafAssertionException">A record contains the value; the message names each such record and where the value is.</exception>
    public static void ContainsNo(FakeLogCollector logs, string value)
    {
        ArgumentNullException.ThrowIfNull(logs);
        ArgumentException.ThrowIfNullOrEmpty(value);

        var found = new List<string>();
        foreach (var record in logs.GetSnapshot())
        {
            var places = PlacesOf(record, value);
            if (places.Count > 0)
            {
                found.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"category '{record.Category}', event id {record.Id.Id} '{record.Id.Name}', in {string.Join(", ", places)}"));
            }
        }

        if (found.Count > 0)
        {
            throw new YafAssertionException(
                $"Expected no log record to contain the value, but {found.Count} did: {string.Join("; ", found)}.");
        }
    }

    private static List<string> PlacesOf(FakeLogRecord record, string value)
    {
        var places = new List<string>();
        if (Has(record.Message, value))
        {
            places.Add("its message");
        }

        // FakeLogRecord.StructuredState casts and throws for a state that is not a list of properties, so the state is matched here.
        if (record.State is IReadOnlyList<KeyValuePair<string, string?>> properties)
        {
            places.AddRange(properties.Where(p => Has(p.Value, value)).Select(p => $"state property '{p.Key}'"));
        }
        else if (Has(record.State?.ToString(), value))
        {
            places.Add("its state");
        }

        if (record.Scopes.Any(scope => ScopeHas(scope, value)))
        {
            places.Add("a scope");
        }

        for (var exception = record.Exception; exception is not null; exception = exception.InnerException)
        {
            if (Has(exception.Message, value))
            {
                places.Add($"the message of exception '{exception.GetType().Name}'");
            }
        }

        return places;
    }

    private static bool ScopeHas(object? scope, string value) => scope is IEnumerable<KeyValuePair<string, object?>> properties
        ? properties.Any(p => Has(p.Key, value) || Has(Convert.ToString(p.Value, CultureInfo.InvariantCulture), value))
        : Has(scope?.ToString(), value);

    private static bool Has(string? text, string value) => text?.Contains(value, StringComparison.Ordinal) == true;
}
