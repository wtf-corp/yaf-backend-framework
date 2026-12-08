using IntegrationTestApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using YAF.Persistence.EfCore.Audit;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests;

// The test app's context has no audit tables, so it registers neither the sealer nor the verifier: the tests that run them register
// recording doubles, and the sample's audit trail tests run the real ones (plan 0023, T60).
public sealed class FactoryAuditTests
{
    [Fact]
    [Trait("Category", "Docker")]
    public async Task SealAsync_HostWithoutAuditTables_ThrowsNamingTheInterface()
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);

        var seal = () => factory.Audit.SealAsync(TestContext.Current.CancellationToken);

        (await seal.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true))
            .WithMessage($"*{nameof(IAuditSealer)}*");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task SealAsync_RunsTheSealerOnce()
    {
        using var factory = new RecordingFactory();
        await factory.InitializeAsync().ConfigureAwait(true);

        var sealedRows = await factory.Audit.SealAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        factory.Sealer.Runs.Should().Be(1);
        sealedRows.Should().Be(RecordingSealer.SealedRows);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task VerifyAsync_ReturnsTheVerifiersResult()
    {
        using var factory = new RecordingFactory();
        await factory.InitializeAsync().ConfigureAwait(true);

        var verified = await factory.Audit.VerifyAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        factory.Verifier.Runs.Should().Be(1);
        verified.Should().BeFalse();
    }

    // Registers a recording sealer and verifier in the test app, which has none of its own.
    private sealed class RecordingFactory() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        public RecordingSealer Sealer { get; } = new();

        public RecordingVerifier Verifier { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped<IAuditSealer>(_ => Sealer);
                services.AddScoped<IAuditChainVerifier>(_ => Verifier);
            });
        }
    }

    private sealed class RecordingSealer : IAuditSealer
    {
        public const int SealedRows = 3;

        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public Task<int> SealAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _runs);
            return Task.FromResult(SealedRows);
        }
    }

    // Reports a broken chain, so that the result cannot be a default the factory returns by itself.
    private sealed class RecordingVerifier : IAuditChainVerifier
    {
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public Task<bool> VerifyAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _runs);
            return Task.FromResult(false);
        }
    }
}
