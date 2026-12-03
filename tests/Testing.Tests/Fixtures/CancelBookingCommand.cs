using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace Testing.Tests.Fixtures;

// Breaks rule 5 of 15 §4: two authorization markers.
[UserScoped]
[AllowAnonymousRequest]
internal sealed record CancelBookingCommand(BookingId BookingId) : ICommand<Result<int>>;
