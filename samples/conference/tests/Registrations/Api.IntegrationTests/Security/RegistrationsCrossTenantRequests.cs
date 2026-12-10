using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Security;

// The cross-tenant request suite on the Registrations API (09 §12 item 1; 15 §5; 09 §5): its four tests, inherited, send every
// permission-checked endpoint, the registering one included, requests that name the wrong tenant, and check that no row of the service's
// tables changed. No Registrations route holds a tenant, so the mismatch goes in the query parameter tenantId.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
[Control("S1")]
[Control("S4")]
public sealed class RegistrationsCrossTenantRequests(RegistrationsApiHost host) : CrossTenantRequests<Program, RegistrationsDbContext>(host);
