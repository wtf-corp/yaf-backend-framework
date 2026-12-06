using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Security;

// The startup guard suite on the catalog API (15 §5; 09 §9; plan 0020, T59): its three tests, inherited, start the API in Production with
// each unsafe option on (Persistence:DisableRowLevelSecurity, which AddYafDbContext registers), without an IPrivilegeSource, and with every
// unsafe option acknowledged. The hosts need no database. The class joins the API's collection so that no other test builds a host while
// the suite builds its own from the same entry point.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class CatalogStartupGuards : StartupGuards<Program, CatalogDbContext>;
