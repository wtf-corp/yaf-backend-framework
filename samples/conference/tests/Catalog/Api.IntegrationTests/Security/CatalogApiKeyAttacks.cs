using YAF.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Security;

// The API key attack suite on the catalog API (15 §5; 09 §3, §11): the catalog does not enable API keys, so of its tests, inherited, only
// DisabledSchemeHeaderGrantsNothing runs, a well-formed key on GET /api/v1/sessions/{id}, which needs sessions.view; the others are skipped
// with that reason. The catalog stores no keys, so SaveAsync and RevokeAsync are not overridden.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
[Control("S1")]
public sealed class CatalogApiKeyAttacks(CatalogApiHost host) : ApiKeyAttacks<Program, CatalogDbContext>(host)
{
    protected override string ProtectedPath => $"/api/v1/sessions/{Guid.CreateVersion7()}";

    protected override Permission OwnerPermission => Capabilities.Sessions["view"];
}
