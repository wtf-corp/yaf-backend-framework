using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Security;

// The authorization inventory suite on the Registrations API (09 §12 item 1; 15 §5; 08 §2): its three tests, inherited, compare the access
// of every endpoint with authorization.approved.txt next to this file and with the marker of the request it sends.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
[Control("S1")]
[Control("S4")]
public sealed class RegistrationsAuthorizationInventory(RegistrationsApiHost host) : AuthorizationInventory<Program, RegistrationsDbContext>(host);
