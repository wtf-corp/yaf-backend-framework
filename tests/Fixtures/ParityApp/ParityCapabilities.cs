using YAF.Application.Authorization;

namespace ParityApp;

// The one permission of the parity application, which PermissionProbe requires and the suite's callers do not hold (YAF4003).
internal abstract class ParityCapabilities : ICapabilityCatalog
{
    public static readonly Feature Items = Feature.Define("items", Permission.Define("approve"));
}
