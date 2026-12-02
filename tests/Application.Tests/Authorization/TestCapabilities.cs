using YAF.Application.Authorization;

namespace Application.Tests.Authorization;

/// <summary>Declares the pairs the request fixtures of this project name, as YAF4003 requires of every project that loads the analyzers.</summary>
internal abstract class TestCapabilities : ICapabilityCatalog
{
    public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("manage"));
}
