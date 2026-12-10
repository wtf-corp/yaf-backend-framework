using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests;

// The tests of the Registrations API share one host and one PostgreSQL container per collection, and each test acts in a tenant of its
// own (15 §3). The class is the collection's definition and its fixture in one, as CatalogApiHost is. The declared section of
// .editorconfig exempts it from CA1515 (plan 0027, T51).
[CollectionDefinition]
public sealed class RegistrationsApiHost()
    : YafWebApplicationFactory<Program, RegistrationsDbContext>("registrations"), ICollectionFixture<RegistrationsApiHost>;
