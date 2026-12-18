using YAF.Core.Results;
using YAF.Domain.Rules;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions.Rules;

/// <summary>A session reserves no more seats than it has room for.</summary>
/// <param name="taken">How many seats are reserved.</param>
/// <param name="capacity">How many attendees fit.</param>
public sealed class SeatLimitNotExceeded(int taken, int capacity) : IBusinessRule
{
    /// <inheritdoc />
    public ErrorDescriptor Error => Session.Errors.SeatLimitExceeded;

    /// <inheritdoc />
    public bool IsSatisfied() => taken < capacity;
}
