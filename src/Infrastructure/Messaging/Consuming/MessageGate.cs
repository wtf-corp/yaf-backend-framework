using System.Globalization;
using System.Text.Json;
using YAF.Application.Input;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Envelopes;

namespace YAF.Infrastructure.Messaging.Consuming;

// The checks of a delivered message before any handler runs (06 §4 steps 1 and 2; 09 §5, amendment of 2026-12-09). In order: a body that is
// not a JSON object with a type is unreadable; a type no handler of this service names is ignored, so a service built before an event existed
// never blocks its queue; a yaftenant that is missing, not a tenant id or the empty tenant id is a tenant violation; an envelope the
// serializer cannot read, or whose data does not bind, is malformed; a payload with a string the input guard refuses (04 §3) is refused with
// the code of InputErrors.InvalidCharacters. A refused message is dead-lettered unchanged. No reason holds a value of the message.
internal sealed class MessageGate(IntegrationEventRegistry registry)
{
    private const string Unreadable = "The envelope is not a JSON object with a type.";
    private const string TenantViolation = "The envelope's yaftenant is missing, is not a tenant id or is the empty tenant id.";

    private readonly EnvelopeSerializer _serializer = new(registry);

    public Verdict Check(ReadOnlySpan<byte> body)
    {
        if (Peek(body) is not ({ } type, var tenant))
        {
            return Verdict.Refuse(Unreadable);
        }

        if (!registry.TryFind(type, out var entry) || !registry.Handlers.Any(handler => handler.EventType == entry.Type))
        {
            return Verdict.Ignore;
        }

        if (!TenantId.TryParse(tenant, CultureInfo.InvariantCulture, out var tenantId) || tenantId.Value == Guid.Empty)
        {
            return Verdict.Refuse(TenantViolation, isTenantViolation: true);
        }

        if (!_serializer.TryRead(body, out var envelope, out var error))
        {
            return Verdict.Refuse(error);
        }

        return Application.Input.StringReader.InvalidTargets(envelope.Data).Count == 0
            ? Verdict.Pass(envelope)
            : Verdict.Refuse(InputErrors.InvalidCharacters.Code);
    }

    // The type and the yaftenant text of the body; null when it is not a JSON object with a type.
    private static (string Type, string? Tenant)? Peek(ReadOnlySpan<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && Text(root, "type") is { } type ? (type, Text(root, "yaftenant")) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // What the gate decided: pass with the envelope, ignore (acknowledge without a handler) or refuse (dead-letter with the reason).
    internal sealed record Verdict(Envelope? Envelope, string? Reason, bool IsTenantViolation)
    {
        public static Verdict Ignore { get; } = new(null, null, false);

        public static Verdict Pass(Envelope envelope) => new(envelope, null, false);

        public static Verdict Refuse(string reason, bool isTenantViolation = false) => new(null, reason, isTenantViolation);
    }
}
