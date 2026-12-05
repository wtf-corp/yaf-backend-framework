using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;

namespace YAF.Application.Telemetry;

/// <summary>
/// Sets attributes on the current span through the host's redaction policy (<c>12</c> §3). Framework code sets a span attribute that
/// carries caller data only through <see cref="SetTag"/>, never through <see cref="Activity.SetTag"/>.
/// </summary>
/// <remarks>
/// <c>AddYafApplication</c> registers it as a singleton. Without a redaction policy (<c>AddYafRedaction</c>) the host gets an erasing
/// fallback: <c>Public</c> and <c>Internal</c> values are set as they are, every other value is erased.
/// </remarks>
/// <param name="redactors">The host's redactors, one per classification.</param>
public sealed class YafActivity(IRedactorProvider redactors)
{
    /// <summary>
    /// Sets the attribute <paramref name="name"/> of <see cref="Activity.Current"/> to <paramref name="value"/>, redacted by the redactor of
    /// <paramref name="classification"/>. A value its redactor leaves as it is (<c>Public</c>, <c>Internal</c>) is set unchanged; any other
    /// is set as its redacted text, formatted with the invariant culture. Without a current span it does nothing.
    /// </summary>
    /// <param name="name">The attribute's name, such as <c>yaf.tenant_id</c>.</param>
    /// <param name="value">The value; <see langword="null"/> removes the attribute.</param>
    /// <param name="classification">The value's classification, such as <c>YafTaxonomy.Personal</c>.</param>
    /// <example>
    /// <code language="csharp">
    /// yafActivity.SetTag("yaf.tenant_id", tenantId.ToString(), YafTaxonomy.Internal);
    /// </code>
    /// </example>
    public void SetTag(string name, object? value, DataClassification classification)
    {
        ArgumentNullException.ThrowIfNull(name);
        var activity = Activity.Current;
        if (activity is null)
        {
            return;
        }

        if (value is null)
        {
            activity.SetTag(name, null);
            return;
        }

        var redactor = redactors.GetRedactor(classification);
        activity.SetTag(name, redactor is NullRedactor ? value : redactor.Redact(value, null, CultureInfo.InvariantCulture));
    }
}
