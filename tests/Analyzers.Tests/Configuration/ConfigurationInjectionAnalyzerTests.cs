using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Configuration;

namespace Analyzers.Tests.Configuration;

public sealed class ConfigurationInjectionAnalyzerTests
{
    private const string Usings = """
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Options;

        namespace Probe;

        """;

    [Fact]
    public async Task ConstructorTakesIConfiguration_ReportsYAF10001()
    {
        const string source = Usings + """
            public sealed class ReservationService
            {
                private readonly string? _holdMinutes;

                public ReservationService(IConfiguration configuration)
                {
                    _holdMinutes = configuration["Catalog:HoldMinutes"];
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF10001 YAF.Configuration configuration: The constructor of 'Probe.ReservationService' takes "
            + "'Microsoft.Extensions.Configuration.IConfiguration'; inject IOptions<T> or IOptionsMonitor<T> instead");
    }

    [Fact]
    public async Task PrimaryConstructorTakesIConfigurationSection_Reports()
    {
        const string source = Usings + """
            internal sealed class ReservationService(IConfigurationSection section)
            {
                public string? HoldMinutes => section["HoldMinutes"];
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF10001 YAF.Configuration section: The constructor of 'Probe.ReservationService' takes "
            + "'Microsoft.Extensions.Configuration.IConfigurationSection'; inject IOptions<T> or IOptionsMonitor<T> instead");
    }

    [Fact]
    public async Task ExtensionMethodTakesIConfiguration_NoDiagnostic()
    {
        const string source = Usings + """
            public static class ReservationServiceCollectionExtensions
            {
                public static IServiceCollection AddReservations(this IServiceCollection services, IConfiguration configuration)
                {
                    _ = configuration["Catalog:HoldMinutes"];
                    return services;
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task TopLevelStatements_NoDiagnostic()
    {
        const string source = """
            using Microsoft.Extensions.Configuration;

            IConfiguration configuration = new ConfigurationBuilder().Build();
            var holdMinutes = Read(configuration);

            static string? Read(IConfiguration configuration) => configuration["Catalog:HoldMinutes"];
            """;

        using var result = await RunAsync(source);

        // The harness compiles a library, which refuses top-level statements (CS8805); only this rule's diagnostics are asserted.
        result.Diagnostics.Where(static diagnostic => diagnostic.Id == "YAF10001").Should().BeEmpty();
    }

    [Fact]
    public async Task OptionsConfigureLambda_NoDiagnostic()
    {
        const string source = Usings + """
            public sealed class ReservationOptions
            {
                public string? HoldMinutes { get; set; }
            }

            public static class ReservationServiceCollectionExtensions
            {
                public static IServiceCollection AddReservations(this IServiceCollection services)
                {
                    services.AddOptions<ReservationOptions>()
                        .Configure<IConfiguration>((options, configuration) => options.HoldMinutes = configuration["Catalog:HoldMinutes"]);
                    return services;
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task PrivateConstructorTakesIConfigurationSection_NoDiagnostic()
    {
        const string source = Usings + """
            public sealed class Issuer
            {
                private readonly string? _audience;

                private Issuer(IConfigurationSection section)
                {
                    _audience = section["Audience"];
                }

                public static Issuer FromConfiguration(IConfiguration configuration) => new(configuration.GetSection("Issuer"));
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(source, analyzers: [new ConfigurationInjectionAnalyzer()]);

    private static string Describe(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.Descriptor.Category} {Text(diagnostic)}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
