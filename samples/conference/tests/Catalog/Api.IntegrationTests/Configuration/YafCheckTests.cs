namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Configuration;

// dotnet run -- --yaf-check on the Catalog API (10 §3; plan 0020, T46 and deviation 3): its own entry point, in the Development
// environment, with the settings a deployment supplies as secrets. The checks run without starting the app, and the exit code is the
// result. The class joins the API's collection so that no other test builds a host while the entry point builds its own.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class YafCheckTests
{
    private static readonly string[] s_secrets =
    [
        "--ConnectionStrings:catalog=Host=localhost;Database=catalog;Username=catalog",
        "--Auth:Jwt:Authority=https://issuer.example.test/",
        "--Auth:Jwt:Audiences:0=catalog",
    ];

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task CommittedConfiguration_PassesTheChecksAsync()
    {
        var exitCode = await CheckAsync(s_secrets).ConfigureAwait(true);

        exitCode.Should().Be(0);
    }

    [Fact]
    public async Task InvalidSetting_ReturnsOneAsync()
    {
        var exitCode = await CheckAsync([.. s_secrets, "--Http:ValidationStatusCode=418"]).ConfigureAwait(true);

        exitCode.Should().Be(1);
    }

    // Runs the API's entry point with --yaf-check; the timeout ends a run that would start the app instead. The switch comes last: the
    // command line's configuration reads the argument after a key without a value as its value.
    private async Task<int> CheckAsync(string[] settings)
    {
        var entryPoint = typeof(Program).Assembly.EntryPoint!;
        string[] args =
        [
            "--environment=Development",
            $"--applicationName={typeof(Program).Assembly.GetName().Name}",
            $"--contentRoot={Path.GetDirectoryName(typeof(Program).Assembly.Location)}",
            .. settings,
            "--yaf-check",
        ];

        var exitCode = await Task.Run(() => entryPoint.Invoke(null, [args]), _ct).WaitAsync(TimeSpan.FromMinutes(1), _ct).ConfigureAwait(true);

        return (int)exitCode!;
    }
}
