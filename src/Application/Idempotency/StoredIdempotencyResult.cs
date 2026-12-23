namespace YAF.Application.Idempotency;

/// <summary>
/// The success of an idempotent command as <see cref="IIdempotencyStore"/> keeps it under its key: the value's JSON, or its ciphertext when
/// the result type has a classified member.
/// </summary>
public sealed class StoredIdempotencyResult
{
    /// <summary>Initializes a new instance of the <see cref="StoredIdempotencyResult"/> class.</summary>
    /// <param name="value">
    /// The success value serialized as JSON, or its ciphertext when <paramref name="protectedKeyId"/> is set; <see langword="null"/> for a
    /// <c>Result</c> without a value.
    /// </param>
    /// <param name="classification">
    /// The highest classification of the result type's members, a value of <see cref="Core.Classification.YafTaxonomy"/> such as
    /// <c>Public</c>.
    /// </param>
    /// <param name="protectedKeyId">The id of the key that encrypted <paramref name="value"/>, or <see langword="null"/> when it is in clear.</param>
    /// <exception cref="ArgumentException"><paramref name="classification"/> is empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="classification"/> is <see langword="null"/>.</exception>
    public StoredIdempotencyResult(ReadOnlyMemory<byte>? value, string classification, string? protectedKeyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(classification);
        Value = value;
        Classification = classification;
        ProtectedKeyId = protectedKeyId;
    }

    /// <summary>Gets the value's JSON or its ciphertext; <see langword="null"/> for a <c>Result</c> without a value.</summary>
    public ReadOnlyMemory<byte>? Value { get; }

    /// <summary>Gets the highest classification of the result type's members, such as <c>Public</c>.</summary>
    public string Classification { get; }

    /// <summary>Gets the id of the key that encrypted <see cref="Value"/>, or <see langword="null"/> when it is stored in clear.</summary>
    public string? ProtectedKeyId { get; }
}
