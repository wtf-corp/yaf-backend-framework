using YAF.Application.Authorization;

namespace IntegrationTestApp.Authorization;

// The features of the test app; its requests and its hand-written edge check name these pairs (YAF4003).
internal abstract class TestAppCapabilities : ICapabilityCatalog
{
    public static readonly Feature Notes = Feature.Define("notes", Permission.Define("view"), Permission.Define("export"));
}
