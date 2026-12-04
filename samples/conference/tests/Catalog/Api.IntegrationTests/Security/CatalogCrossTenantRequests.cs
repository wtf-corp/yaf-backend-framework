using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Security;

// The cross-tenant request suite on the catalog API (18 §2 row M4, exit; 15 §5; 09 §5): its four tests, inherited, send every
// permission-checked endpoint of the catalog, the writing ones included, requests that name the wrong tenant, and check that no row of the
// catalog's tables changed. No catalog route holds a tenant, so the mismatch goes in the query parameter tenantId.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
[Control("S1")]
[Control("S4")]
public sealed class CatalogCrossTenantRequests(CatalogApiHost host) : CrossTenantRequests<Program, CatalogDbContext>(host);
