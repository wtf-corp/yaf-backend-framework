using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Security;

// The startup guard suite on the Registrations API (09 §12 item 1; 15 §5; 09 §9): its three tests, inherited, start the API in Production
// with each unsafe option on, without an IPrivilegeSource, and with every unsafe option acknowledged. The hosts need no database. The class
// joins the API's collection so that no other test builds a host while the suite builds its own from the same entry point.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class RegistrationsStartupGuards : StartupGuards<Program, RegistrationsDbContext>;
