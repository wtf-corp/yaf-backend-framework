using YAF.Core.Ids;

namespace YAF.Application.Security.Protection;

/// <summary>One data object to protect or unprotect, with what its associated data and the comparison of an update need (<c>05</c> §6).</summary>
/// <param name="Data">The data object.</param>
/// <param name="Tenant">The tenant of the aggregate root the object belongs to, part of the associated data: the stored tenant on a load, the
/// execution context's on an add.</param>
/// <param name="Originals">The clear bytes of each field as the load unprotected them, in the order of
/// <see cref="IProtectedData.ProtectedFields"/>; <see langword="null"/> for an add, or for an update of an object the scope did not load.
/// <see cref="IFieldProtector.ProtectAsync"/> protects only a field whose clear bytes differ from its original, so an unchanged field keeps
/// its stored text and hash, and the save records no change for it.</param>
/// <exception cref="ArgumentNullException"><paramref name="Data"/> is <see langword="null"/>.</exception>
public sealed record ProtectedRow(IProtectedData Data, TenantId Tenant, IReadOnlyList<byte[]?>? Originals = null)
{
    /// <summary>Gets the data object.</summary>
    public IProtectedData Data { get; } = Data ?? throw new ArgumentNullException(nameof(Data));
}
