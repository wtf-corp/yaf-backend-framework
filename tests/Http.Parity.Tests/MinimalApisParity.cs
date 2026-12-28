using ParityApp;
using ParityApp.MinimalApis;
using YAF.Core.Results;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Http;

namespace Http.Parity.Tests;

// The HTTP parity suite against the parity application on minimal APIs (08 §7 item 1; 15 §6; plan 0038, T46). xUnit runs public classes
// only (xUnit1000), and a public class cannot derive from the suite over the host's internal entry point (CA1515 keeps it internal), so
// each test runs one of the suite's cases on a suite of its own, over a host of its own, as TestAppApiKeyAttacks does. ControllersParity
// runs the same cases on the other host.
[Trait("Category", "Docker")]
public sealed class MinimalApisParity
{
    [Fact]
    public Task Create_Is201WithLocationAndBody() => RunAsync(suite => suite.CreateIs201WithLocationAndBody());

    [Fact]
    public Task Get_Is200() => RunAsync(suite => suite.GetIs200());

    [Fact]
    public Task Delete_Is204() => RunAsync(suite => suite.DeleteIs204());

    [Theory]
    [InlineData(ErrorKind.Unauthenticated)]
    [InlineData(ErrorKind.Forbidden)]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Conflict)]
    [InlineData(ErrorKind.PreconditionFailed)]
    [InlineData(ErrorKind.RateLimited)]
    [InlineData(ErrorKind.Unavailable)]
    [InlineData(ErrorKind.Failure)]
    public Task EachErrorKind_HasItsStatusAndCode(ErrorKind kind) => RunAsync(suite => suite.EachErrorKindHasItsStatusAndCode(kind));

    [Fact]
    public Task ValidationErrors_NameTheirTargets() => RunAsync(suite => suite.ValidationErrorsNameTheirTargets());

    [Theory]
    [InlineData(ErrorKind.Validation)]
    [InlineData(ErrorKind.Unauthenticated)]
    [InlineData(ErrorKind.Forbidden)]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Conflict)]
    [InlineData(ErrorKind.PreconditionFailed)]
    [InlineData(ErrorKind.RateLimited)]
    [InlineData(ErrorKind.Unavailable)]
    [InlineData(ErrorKind.Failure)]
    public Task EveryProblem_HasTraceIdAndCode(ErrorKind kind) => RunAsync(suite => suite.EveryProblemHasTraceIdAndCode(kind));

    private static async Task RunAsync(Func<Suite, Task> check)
    {
        using var host = new YafWebApplicationFactory<MinimalApisHost, ParityContext>(ParityServices.ConnectionName);
        await host.InitializeAsync().ConfigureAwait(true);
        await check(new Suite(host)).ConfigureAwait(true);
    }

    private sealed class Suite(YafWebApplicationFactory<MinimalApisHost, ParityContext> host) : HttpParity<MinimalApisHost, ParityContext>(host);
}
