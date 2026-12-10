using System.Buffers;
using System.Text;
using System.Text.Json;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;

namespace YAF.Infrastructure.Messaging.Outbox;

// The stored form of a classified payload (06 §3, last bullet; 09 §6; research §1; plan 0027, T17). For an event type with a [PersonalData] or
// [SensitivePersonalData] member, the row's envelope holds in place of the data object the JSON string IKeyRing.Protect(messaging, data as
// UTF-8, message id ‖ tenant id), so the row is bound to its id and tenant; Restore gives the object back before the relay publishes. A value
// that does not open throws, and the key ring records crypto.decrypt_failed: the relay counts it as a failed attempt and the stored text is
// never published in its place. Without the key ring a classified payload is neither written nor published (fail closed).
internal sealed class PayloadProtection(IntegrationEventRegistry registry, IKeyRing? keyRing = null)
{
    // The publisher's form of the envelope: as written, unless the event type is classified.
    public string Stored(MessageId id, TenantId tenant, string type, byte[] envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (!registry.TryFind(type, out var entry) || !entry.IsClassified)
        {
            return Encoding.UTF8.GetString(envelope);
        }

        var ring = KeyRing(type);
        return Encoding.UTF8.GetString(Rewrite(envelope, (writer, data) => writer.WriteStringValue(
            ring.Protect(KeyPurposes.Messaging, Encoding.UTF8.GetBytes(data.GetRawText()), AssociatedData(id, tenant)))));
    }

    // The envelope as the relay publishes it, with its data object restored; an envelope whose data is an object is returned as it is.
    public byte[] Restore(OutboxMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var envelope = Encoding.UTF8.GetBytes(message.Envelope);
        using (var document = JsonDocument.Parse(envelope))
        {
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String)
            {
                return envelope;
            }
        }

        var ring = KeyRing(message.Type);
        return Rewrite(envelope, (writer, data) => writer.WriteRawValue(
            ring.Unprotect(KeyPurposes.Messaging, data.GetString()!, AssociatedData(message.Id, message.TenantId))));
    }

    private IKeyRing KeyRing(string type) => keyRing ?? throw new InvalidOperationException(
        $"Integration event type {type} has personal data, so its payload is encrypted in the outbox under the key ring of purpose "
        + $"{KeyPurposes.Messaging}: call AddYafEncryption.");

    // The message id and the tenant id, 16 bytes each, big-endian.
    private static byte[] AssociatedData(MessageId id, TenantId tenant)
    {
        var data = new byte[32];
        id.Value.TryWriteBytes(data.AsSpan(0, 16), bigEndian: true, out _);
        tenant.Value.TryWriteBytes(data.AsSpan(16, 16), bigEndian: true, out _);
        return data;
    }

    // The envelope with every member copied as it is, except data, which writeData writes.
    private static byte[] Rewrite(byte[] envelope, Action<Utf8JsonWriter, JsonElement> writeData)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var document = JsonDocument.Parse(envelope))
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var member in document.RootElement.EnumerateObject())
            {
                if (member.NameEquals("data"))
                {
                    writer.WritePropertyName(member.Name);
                    writeData(writer, member.Value);
                }
                else
                {
                    member.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
