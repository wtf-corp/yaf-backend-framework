using Microsoft.Extensions.Compliance.Redaction;

namespace YAF.Infrastructure.Redaction;

// The redactor of [SecretData]: any value becomes "***", so a sink shows that a secret was there and nothing of it, not even its length
// (11 §3). Microsoft.Extensions.Compliance.Redaction has no masking redactor (specs/0020-configuration-observability/research.md §5).
internal sealed class MaskingRedactor : Redactor
{
    private const string Mask = "***";

    public static MaskingRedactor Instance { get; } = new();

    public override int GetRedactedLength(ReadOnlySpan<char> input) => Mask.Length;

    public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
    {
        Mask.CopyTo(destination);
        return Mask.Length;
    }
}
