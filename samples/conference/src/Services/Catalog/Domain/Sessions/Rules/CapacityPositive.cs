using YAF.Core.Results;
using YAF.Domain.Rules;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions.Rules;

/// <summary>A session has room for at least one attendee.</summary>
/// <param name="capacity">The capacity to check.</param>
public sealed class CapacityPositive(int capacity) : IBusinessRule
{
    /// <inheritdoc />
    public ErrorDescriptor Error => Session.Errors.CapacityOutOfRange;

    /// <inheritdoc />
    public bool IsSatisfied() => capacity >= 1;
}
