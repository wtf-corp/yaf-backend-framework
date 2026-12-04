using YAF.Application.Authorization;

namespace IntegrationTestApp.Authorization;

// The features of the test app; its requests and its hand-written edge check name these pairs (YAF4003). notes.export is privileged, so
// its check asks the privilege source every time and never a cache (04 §8); the privilege revocation suite revokes it (15 §5).
internal abstract class TestAppCapabilities : ICapabilityCatalog
{
    public static readonly Feature Notes = Feature.Define("notes", Permission.Define("view"), Permission.Define("export", privileged: true));
}
