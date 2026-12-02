using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Authorization;

namespace Analyzers.Tests.Authorization;

public sealed class PermissionAnalyzerTests
{
    private const string Catalogue = """
        using YAF.Application.Authorization;
        namespace Probe;
        public sealed class Capabilities : ICapabilityCatalog
        {
            public static readonly Feature Sessions = Feature.Define("sessions",
                Permission.Define("view"), Permission.Define("manage"), Permission.Define("publish", privileged: true));
        }

        """;

    [Fact]
    public async Task UnknownPair_IsReported()
    {
        const string source = Catalogue + """
            [RequiresPermission("sessions", "delete")]
            public sealed record DeleteSession;
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("YAF4003");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        Text(diagnostic).Should().Be("""RequiresPermission("sessions", "delete")""");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("No capability catalogue of this compilation declares the permission 'delete' of feature 'sessions'");
    }

    [Fact]
    public async Task UnknownFeature_IsReported()
    {
        const string source = Catalogue + """
            [RequiresPermission("rooms", "view")]
            public sealed record ViewRoom;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("YAF4003");
    }

    [Fact]
    public async Task KnownPair_IsNotReported()
    {
        const string source = Catalogue + """
            [RequiresPermission("sessions", "publish")]
            public sealed record PublishSession;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task KnownPairThroughConstants_IsNotReported()
    {
        const string source = Catalogue + """
            internal static class Names
            {
                public const string Sessions = "sessions";
            }
            [RequiresPermission(Names.Sessions, "view")]
            public sealed record ViewSession;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task NoCatalogue_IsReported()
    {
        const string source = """
            using YAF.Application.Authorization;
            namespace Probe;
            [RequiresPermission("sessions", "view")]
            public sealed record ViewSession;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("YAF4003");
    }

    [Fact]
    public async Task PairOutsideACatalogue_IsReported()
    {
        const string source = """
            using YAF.Application.Authorization;
            namespace Probe;
            public static class NotACatalogue
            {
                public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("view"));
            }
            [RequiresPermission("sessions", "view")]
            public sealed record ViewSession;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("YAF4003");
    }

    [Fact]
    public async Task CrossTenant_IsKnown()
    {
        const string source = """
            using YAF.Application.Authorization;
            namespace Probe;
            [RequiresPermission("yaf", "cross-tenant")]
            public sealed record ReadAllTenants;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task NonConstantName_IsNotReported()
    {
        const string source = """
            using YAF.Application.Authorization;
            namespace Probe;
            internal static class Names
            {
                public static readonly string Sessions = "sessions";
                public static readonly string Manage = "manage";
            }
            public abstract class Capabilities : ICapabilityCatalog
            {
                public static readonly Feature Sessions = Feature.Define(Names.Sessions, Permission.Define("view"));
                public static readonly Feature Rooms = Feature.Define("rooms", Permission.Define(Names.Manage));
            }
            [RequiresPermission("sessions", "view")]
            public sealed record ViewSession;
            [RequiresPermission("rooms", "manage")]
            public sealed record ManageRoom;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(source, analyzers: [new PermissionAnalyzer()]);

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
