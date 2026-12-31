using System.Reflection;
using YAF.Testing.Integration.Http;

namespace Http.Parity.Tests;

// A case added to HttpParity<,> runs on a host only when that host's class forwards it (08 §7 item 1; plan 0041, T27). This test needs no
// Docker, so a case that is not forwarded fails every run.
public sealed class ForwardingTests
{
    [Fact]
    public void EachCase_IsForwardedByBothHosts()
    {
        var cases = TestsOf(typeof(HttpParity<,>));

        string[] missing = [.. MissingFrom(typeof(MinimalApisParity), cases), .. MissingFrom(typeof(ControllersParity), cases)];

        Assert.NotEmpty(cases);
        Assert.True(missing.Length == 0, string.Join(Environment.NewLine, missing));
    }

    private static IEnumerable<string> MissingFrom(Type host, string[] cases) =>
        cases.Except(TestsOf(host).Select(name => name.Replace("_", "", StringComparison.Ordinal)), StringComparer.Ordinal)
            .Select(name => $"{host.Name} has no test for the case {name}.");

    // [Theory] derives from [Fact].
    private static string[] TestsOf(Type type) =>
        [.. type.GetMethods().Where(method => method.IsDefined(typeof(FactAttribute))).Select(method => method.Name)];
}
