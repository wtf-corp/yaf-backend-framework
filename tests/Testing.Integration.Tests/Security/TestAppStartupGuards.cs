using IntegrationTestApp;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The startup guard suite on the test app (15 §5; 09 §9; plan 0020, T45). Its one unsafe option is Persistence:DisableRowLevelSecurity,
// which AddYafDbContext registers (T31), and its one required extension point is the IPrivilegeSource that UseYafHttp asks for. xUnit runs
// public classes only, and a public class cannot derive from the suite over the app's internal context (CA1515), so each test runs one of the
// suite's tests on a suite of its own, as TestAppLogLeaks does. No test needs Docker: the Production hosts have no database and fail before
// they would connect.
public sealed class TestAppStartupGuards
{
    [Fact]
    public void Production_EachUnsafeOptionOn_FailsNamingIt() => new Suite().EachUnsafeOptionOnFailsNamingIt();

    [Fact]
    public void Production_EachRequiredExtensionPointMissing_FailsNamingIt() => new Suite().EachRequiredExtensionPointMissingFailsNamingIt();

    [Fact]
    public void Production_Acknowledged_NoFailureNamesTheKey() => new Suite().AcknowledgedUnsafeOptionsFailNothingNamingThem();

    // The test app calls AddCors (plan 0038, T51), so the case runs here and is not skipped.
    [Fact]
    public void CorsStarInProduction_IsRefused() => new Suite().CorsAnyOriginInProductionFailsNamingIt();

    private sealed class Suite : StartupGuards<Program, TestAppContext>;
}
