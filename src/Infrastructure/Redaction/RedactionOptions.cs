using System.ComponentModel.DataAnnotations;
using YAF.Core.Classification;

namespace YAF.Infrastructure.Redaction;

/// <summary>
/// The HMAC key of YAF's redaction policy, bound from the section <c>Redaction:Hmac</c> by
/// <see cref="YafRedactionServiceCollectionExtensions.AddYafRedaction"/> (<c>11</c> §3).
/// </summary>
/// <remarks>
/// A <c>[PersonalData]</c> value is written to a sink as <c>&lt;key id&gt;:&lt;base64 hash&gt;</c>, an HMAC-SHA256 with <see cref="Key"/>,
/// so that entries about the same person correlate without revealing the value. Outside Development the key is required and a host without
/// it does not start; in Development a key is generated for the process and a startup warning says so, so hashes do not correlate across
/// processes.
/// </remarks>
public sealed class RedactionOptions
{
    /// <summary>
    /// Gets or sets the id of <see cref="Key"/> (key <c>Redaction:Hmac:KeyId</c>), written before each hash. Give each key its own id; it is
    /// required when <see cref="Key"/> is set. Without a key, a generated key has id <c>0</c> unless this is set.
    /// </summary>
    public int? KeyId { get; set; }

    /// <summary>
    /// Gets or sets the HMAC key (key <c>Redaction:Hmac:Key</c>): base64, at least 44 characters, which is 32 bytes. It is a secret of the
    /// <c>redaction</c> key ring and comes from the secret store, never from a committed file. There is no default.
    /// </summary>
    [SecretData]
    [Base64String]
    [Length(44, int.MaxValue)]
    public string? Key { get; set; }
}
