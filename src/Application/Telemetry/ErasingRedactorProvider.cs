using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using YAF.Core.Classification;

namespace YAF.Application.Telemetry;

/// <summary>
/// The redactor provider of a host without a redaction policy (<c>AddYafRedaction</c>): <c>Public</c> and <c>Internal</c> values pass as
/// they are, every other classification, an unknown or foreign one included, is erased (<c>11</c> §3; <c>12</c> §3). It fails closed:
/// nothing classified reaches a sink in clear.
/// </summary>
internal sealed class ErasingRedactorProvider : IRedactorProvider
{
    private static readonly DataClassificationSet s_public = new(YafTaxonomy.Public);
    private static readonly DataClassificationSet s_internal = new(YafTaxonomy.Internal);
    private static readonly ErasingRedactor s_erasing = new();

    public Redactor GetRedactor(DataClassificationSet classifications) =>
        s_public.Equals(classifications) || s_internal.Equals(classifications) ? NullRedactor.Instance : s_erasing;

    private sealed class ErasingRedactor : Redactor
    {
        public override int GetRedactedLength(ReadOnlySpan<char> input) => 0;

        public override int Redact(ReadOnlySpan<char> source, Span<char> destination) => 0;
    }
}
