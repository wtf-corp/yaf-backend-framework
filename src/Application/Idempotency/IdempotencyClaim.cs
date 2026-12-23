namespace YAF.Application.Idempotency;

/// <summary>
/// What <see cref="IIdempotencyStore.ClaimAsync"/> found under a key: nothing (<see cref="None"/>), so the handler runs; the stored result
/// of the same request (<see cref="Replay"/>); a request that holds the key in another transaction (<see cref="InProgress"/>); or a row of
/// another request (<see cref="Reused"/>).
/// </summary>
public sealed class IdempotencyClaim
{
    private IdempotencyClaim(StoredIdempotencyResult? stored, bool isInProgress, bool isReused)
    {
        Stored = stored;
        IsInProgress = isInProgress;
        IsReused = isReused;
    }

    /// <summary>Gets the claim of a key with no row: the caller holds the key, runs the handler and stores its success.</summary>
    public static IdempotencyClaim None { get; } = new(null, isInProgress: false, isReused: false);

    /// <summary>Gets the claim of a key that another transaction holds: its request is still running (<see cref="IdempotencyErrors.InProgress"/>).</summary>
    public static IdempotencyClaim InProgress { get; } = new(null, isInProgress: true, isReused: false);

    /// <summary>
    /// Gets the claim of a key whose row has another request name or payload hash (<see cref="IdempotencyErrors.KeyReused"/>).
    /// </summary>
    public static IdempotencyClaim Reused { get; } = new(null, isInProgress: false, isReused: true);

    /// <summary>Gets the stored result to return without the handler; <see langword="null"/> unless the claim is a replay.</summary>
    public StoredIdempotencyResult? Stored { get; }

    /// <summary>Gets a value indicating whether another transaction holds the key.</summary>
    public bool IsInProgress { get; }

    /// <summary>Gets a value indicating whether the key's row belongs to another request.</summary>
    public bool IsReused { get; }

    /// <summary>Creates the claim of a key whose row has the same request name and payload hash: its result is returned again.</summary>
    /// <param name="stored">The stored result of the first request.</param>
    /// <returns>A claim whose <see cref="Stored"/> is <paramref name="stored"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stored"/> is <see langword="null"/>.</exception>
    public static IdempotencyClaim Replay(StoredIdempotencyResult stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        return new IdempotencyClaim(stored, isInProgress: false, isReused: false);
    }
}
