using System.Buffers;
using System.Text;
using System.Text.Json;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;

namespace YAF.Infrastructure.Jobs;

// The stored form of a classified job payload (07 §1, last sentence of "Payloads"; 05 §4; 09 §6; plan 0032, T21), built as the outbox's
// PayloadProtection. For a job type with a [PersonalData] or [SensitivePersonalData] member the row holds, in place of the JSON object, the
// JSON string IKeyRing.Protect(messaging, payload as UTF-8, job id ‖ tenant id), with 16 zero bytes for no tenant, so the row is bound to its
// id and tenant; Restore gives the object back. A value that does not open throws, and the key ring records crypto.decrypt_failed. Without
// the key ring a classified job is not scheduled (fail closed).
internal sealed class JobPayloadProtection(IKeyRing? keyRing = null)
{
    // The payload as the row stores it: as written, unless the job type is classified.
    public string Stored(JobRegistry.Entry entry, JobId id, TenantId? tenant, string payload)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(payload);
        if (!entry.IsClassified)
        {
            return payload;
        }

        var ring = keyRing ?? throw new InvalidOperationException(
            $"Job {entry.Name} has personal data, so its payload is encrypted under the key ring of purpose {KeyPurposes.Messaging}: "
            + "call AddYafEncryption.");
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStringValue(ring.Protect(KeyPurposes.Messaging, Encoding.UTF8.GetBytes(payload), AssociatedData(id, tenant)));
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // The payload as the handler reads it; a payload that is a JSON object is returned as it is.
    public string Restore(StoredJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        using var document = JsonDocument.Parse(job.Payload);
        if (document.RootElement.ValueKind != JsonValueKind.String)
        {
            return job.Payload;
        }

        var ring = keyRing ?? throw new InvalidOperationException(
            $"The payload of job {job.Name} is encrypted under the key ring of purpose {KeyPurposes.Messaging}: call AddYafEncryption.");
        return Encoding.UTF8.GetString(
            ring.Unprotect(KeyPurposes.Messaging, document.RootElement.GetString()!, AssociatedData(job.Id, job.Tenant)));
    }

    // The job id and the tenant id, 16 bytes each, big-endian; 16 zero bytes for a job without a tenant.
    private static byte[] AssociatedData(JobId id, TenantId? tenant)
    {
        var data = new byte[32];
        id.Value.TryWriteBytes(data.AsSpan(0, 16), bigEndian: true, out _);
        tenant?.Value.TryWriteBytes(data.AsSpan(16, 16), bigEndian: true, out _);
        return data;
    }
}
