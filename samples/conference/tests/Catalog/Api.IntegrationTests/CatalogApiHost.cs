using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests;

// The tests of the Catalog API share one host and one PostgreSQL container per collection, and each test acts in a tenant of its own
// (15 §3). The class is the collection's definition and its fixture in one, so the test executable has a single public type besides
// its tests. The declared section of .editorconfig exempts it from CA1515 (plan 0016, Q2).
#region host
[CollectionDefinition]
public sealed class CatalogApiHost()
    : YafWebApplicationFactory<Program, CatalogDbContext>("catalog"), ICollectionFixture<CatalogApiHost>;
#endregion
