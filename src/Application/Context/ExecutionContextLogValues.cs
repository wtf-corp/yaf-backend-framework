using System.Collections;
using System.Globalization;
using Microsoft.Extensions.Compliance.Redaction;
using YAF.Core.Classification;
using YAF.Core.Ids;

namespace YAF.Application.Context;

/// <summary>
/// The values of the log scope an execution context opens (<c>12</c> §1 rule 6): <c>yaf.tenant_id</c>, <c>yaf.principal</c>,
/// <c>yaf.initiator</c> (only when the context has one), <c>yaf.correlation_id</c> and <c>yaf.origin</c>. A principal is written
/// <c>&lt;kind&gt;:&lt;id&gt;</c>; a user's id goes through the <c>Personal</c> redactor, so the clear id is in no value (<c>11</c> §3).
/// </summary>
internal sealed class ExecutionContextLogValues : IReadOnlyList<KeyValuePair<string, object?>>
{
    private readonly KeyValuePair<string, object?>[] _values;

    public ExecutionContextLogValues(IExecutionContext context, IRedactorProvider redactors)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(redactors);
        var personal = redactors.GetRedactor(YafTaxonomy.Personal);
        List<KeyValuePair<string, object?>> values =
        [
            new("yaf.tenant_id", context.TenantId?.ToString()),
            new("yaf.principal", Format(context.Actor.Kind, context.Actor.UserId, context.Actor.Name, personal)),
        ];
        if (context.Initiator is { } initiator)
        {
            values.Add(new("yaf.initiator", Format(initiator.Kind, initiator.Id, null, personal)));
        }

        values.Add(new("yaf.correlation_id", context.CorrelationId.ToString()));
        values.Add(new("yaf.origin", context.Origin));
        _values = [.. values];
    }

    public int Count => _values.Length;

    public KeyValuePair<string, object?> this[int index] => _values[index];

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)_values).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public override string ToString() => string.Join(", ", _values.Select(pair => $"{pair.Key}:{pair.Value}"));

    private static string Format(PrincipalKind kind, UserId? userId, string? name, Redactor personal)
    {
        var prefix = kind switch
        {
            PrincipalKind.Anonymous => "anonymous",
            PrincipalKind.User => "user",
            PrincipalKind.Service => "service",
            PrincipalKind.System => "system",
            _ => "unknown",
        };
        var id = userId is { } user ? personal.Redact(user.ToString(), null, CultureInfo.InvariantCulture) : name;
        return id is null ? prefix : $"{prefix}:{id}";
    }
}
