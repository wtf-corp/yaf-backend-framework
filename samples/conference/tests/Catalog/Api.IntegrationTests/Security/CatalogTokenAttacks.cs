using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Security;

// The token attack suite on the catalog API (18 §2 row M4, exit; 15 §5; 09 §11, §12): its ten tests, inherited, attack
// GET /api/v1/sessions/{id}, which needs sessions.view, on the collection's host, which runs in Development.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
[Control("S1")]
public sealed class CatalogTokenAttacks(CatalogApiHost host) : TokenAttacks<Program, CatalogDbContext>(host)
{
    protected override string ProtectedPath => $"/api/v1/sessions/{Guid.CreateVersion7()}";
}
