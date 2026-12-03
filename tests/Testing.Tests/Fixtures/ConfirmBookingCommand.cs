using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace Testing.Tests.Fixtures;

// Keeps rule 5 of 15 §4: one authorization marker.
[RequiresPermission("bookings", "confirm")]
internal sealed record ConfirmBookingCommand(BookingId BookingId) : ICommand<Result<int>>;
