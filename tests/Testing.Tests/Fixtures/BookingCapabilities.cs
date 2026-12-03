using YAF.Application.Authorization;

namespace Testing.Tests.Fixtures;

// Declares the pair the request fixtures name, as YAF4003 requires of every project that loads the analyzers.
internal abstract class BookingCapabilities : ICapabilityCatalog
{
    public static readonly Feature Bookings = Feature.Define("bookings", Permission.Define("confirm"));
}
