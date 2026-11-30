using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Domain;

namespace Analyzers.Tests.Domain;

public sealed class SyncVersionAnalyzerTests
{
    private const string Usings = """
        using YAF.Domain;

        namespace Probe;

        """;

    private const string DirectCall = Usings + """
        public static class VersionCopy
        {
            public static void Apply(IAggregateStateSync sync, AggregateVersion version) => sync.SyncVersion(version);
        }
        """;

    [Fact]
    public async Task CallInAnApplicationAssembly_ReportsYAF2011()
    {
        using var result = await RunAsync(DirectCall, "Conference.Catalog.Application");

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF2011 YAF.Domain sync.SyncVersion(version): IAggregateStateSync.SyncVersion is called in 'Conference.Catalog.Application'; "
            + "only the YAF.Persistence packages set an aggregate's version");
    }

    [Fact]
    public async Task CallThroughACast_ReportsYAF2011()
    {
        const string source = Usings + """
            public static class VersionCopy
            {
                public static void Apply(IAggregateRoot aggregate, AggregateVersion version) =>
                    ((IAggregateStateSync)aggregate).SyncVersion(version);
            }
            """;

        using var result = await RunAsync(source, "Conference.Catalog.Application");

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF2011 YAF.Domain ((IAggregateStateSync)aggregate).SyncVersion(version): IAggregateStateSync.SyncVersion is called in "
            + "'Conference.Catalog.Application'; only the YAF.Persistence packages set an aggregate's version");
    }

    [Fact]
    public async Task CallInAPersistenceAssembly_ReportsNothing()
    {
        const string source = Usings + """
            public static class VersionCopy
            {
                public static void Apply(IAggregateStateSync sync, AggregateVersion version) => sync.SyncVersion(version);

                public static void Apply(IAggregateRoot aggregate, AggregateVersion version) =>
                    ((IAggregateStateSync)aggregate).SyncVersion(version);
            }
            """;

        using var result = await RunAsync(source, "YAF.Persistence.EfCore.PostgreSql");

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Diagnostic_IsAWarning()
    {
        using var result = await RunAsync(DirectCall, "Conference.Catalog.Application");

        result.Diagnostics.Should().ContainSingle().Which.Severity.Should().Be(DiagnosticSeverity.Warning);
    }

    private static Task<HarnessResult> RunAsync(string source, string assemblyName) =>
        GeneratorHarness.RunAsync(source, analyzers: [new SyncVersionAnalyzer()], assemblyName: assemblyName);

    private static string Describe(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.Descriptor.Category} {Text(diagnostic)}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
