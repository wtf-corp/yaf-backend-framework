using YAF.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Security;

// The privilege revocation suite on the catalog API (18 §2 row M4, exit; 15 §5; 09 §4 item 6, §12): its three tests, inherited, revoke the
// catalog's privileged sessions.publish and its ordinary sessions.view. Both requests name a session that does not exist, which is 404,
// past the check.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
[Control("S2")]
public sealed class CatalogPrivilegeRevocation(CatalogApiHost host) : PrivilegeRevocation<Program, CatalogDbContext>(host)
{
    protected override Permission PrivilegedPermission => Capabilities.Sessions["publish"];

    protected override Permission OrdinaryPermission => Capabilities.Sessions["view"];

    protected override HttpRequestMessage PrivilegedRequest() =>
        new(HttpMethod.Post, new Uri($"/api/v1/sessions/{Guid.CreateVersion7()}/publish", UriKind.Relative));

    protected override HttpRequestMessage OrdinaryRequest() =>
        new(HttpMethod.Get, new Uri($"/api/v1/sessions/{Guid.CreateVersion7()}", UriKind.Relative));
}
