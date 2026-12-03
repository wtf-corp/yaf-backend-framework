using YAF.Application;

namespace Testing.Tests.Fixtures;

// Breaks rule 5 of 15 §4: a stream query without an authorization marker.
internal sealed record StreamBookingsQuery : IStreamQuery<BookingId>;
