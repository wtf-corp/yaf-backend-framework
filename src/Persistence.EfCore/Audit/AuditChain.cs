using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// The hash of a link of a tenant's audit chain (<c>05</c> §7, Hash chain): <c>SHA-256(prev_hash ‖ canonical JSON of the row)</c>, where
/// <c>prev_hash</c> is the previous link's hash as 64 lower-case hexadecimal digits, <see cref="Genesis"/> for the first, and the canonical
/// JSON holds the row's columns in a fixed order, as <see cref="Utf8JsonWriter"/> writes them without indentation, with <c>changes</c> as
/// PostgreSQL's text of the <c>jsonb</c> value. The sealer and the verifier compute it alike.
/// </summary>
internal static class AuditChain
{
    /// <summary>The <c>prev_hash</c> of the first link of a chain.</summary>
    public const string Genesis = "0000000000000000000000000000000000000000000000000000000000000000";

    public static string Hash(string prevHash, AuditRow row)
    {
        var buffer = new ArrayBufferWriter<byte>();
        buffer.Write(Encoding.ASCII.GetBytes(prevHash));
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("id", row.Id);
            json.WriteString("tenant_id", row.TenantId);
            json.WriteString("occurred_at", row.OccurredAt.ToUniversalTime());
            json.WriteString("actor", row.Actor);
            json.WriteString("initiator", row.Initiator);
            json.WriteString("origin", row.Origin);
            json.WriteString("correlation_id", row.CorrelationId);
            json.WriteString("trace_id", row.TraceId);
            json.WriteString("entity", row.Entity);
            json.WriteString("entity_id", row.EntityId);
            json.WriteString("operation", row.Operation);
            json.WriteString("changes", row.Changes);
            json.WriteNumber("xact_id", row.XactId);
            json.WriteEndObject();
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }
}
