namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Rewrites the protected values of the service's store that are not under the current key of their ring (<c>05</c> §6, Rotation): the
/// step of a key rotation between making a new key current and removing the old one.
/// </summary>
/// <remarks>
/// A pass runs as the system principal in a cross-tenant elevation over every entity type of the context with protected fields. In batches it
/// rewrites a value whose key id is not the current one of its ring, a value stored before its member was protected, and a lookup hash not
/// under the current <c>lookup</c> key, and it re-wraps the subject keys under the current <c>encryption</c> key. A value written
/// concurrently is left to that write. Remove an old key only when <see cref="CountRemainingAsync"/> returns zero.
/// </remarks>
public interface IReEncryption
{
    /// <summary>Runs one pass of re-encryption.</summary>
    /// <param name="ct">Cancels the pass between batches; the batches already written stay written.</param>
    /// <returns>The number of values still not under the current key of their ring when the pass ends.</returns>
    Task<long> RunAsync(CancellationToken ct);

    /// <summary>Counts the values not under the current key of their ring, without rewriting any.</summary>
    /// <param name="ct">Cancels the count.</param>
    /// <returns>The number of values a pass would rewrite; zero when every value is under the current key.</returns>
    Task<long> CountRemainingAsync(CancellationToken ct);
}
