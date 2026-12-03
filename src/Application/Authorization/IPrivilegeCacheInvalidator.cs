using YAF.Core.Ids;

namespace YAF.Application.Authorization;

/// <summary>
/// Drops the cached grants of a user, so that the next check asks the <see cref="IPrivilegeSource"/>. An app calls it when it changes a
/// user's grants.
/// </summary>
public interface IPrivilegeCacheInvalidator
{
    /// <summary>Drops the cached grants of the user in every tenant.</summary>
    /// <param name="userId">The user whose grants changed.</param>
    void Evict(UserId userId);
}
