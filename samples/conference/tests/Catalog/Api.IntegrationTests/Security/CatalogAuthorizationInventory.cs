using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Security;

// The authorization inventory suite on the catalog API (18 §2 row M4, exit; 15 §5; 09 §4 item 10; 08 §2): its three tests, inherited,
// compare the access of every endpoint with authorization.approved.txt next to this file and with the marker of the request it sends.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
[Control("S1")]
[Control("S4")]
public sealed class CatalogAuthorizationInventory(CatalogApiHost host) : AuthorizationInventory<Program, CatalogDbContext>(host);
