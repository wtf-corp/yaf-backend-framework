using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Observability;

namespace Analyzers.Tests.Observability;

public sealed class LogPropertiesAnalyzerTests
{
    private const string Usings = """
        using Microsoft.Extensions.Logging;
        using YAF.Core.Classification;

        namespace Probe;

        """;

    private const string Log = """
        public static class Log
        {
            [LoggerMessage(Level = LogLevel.Information, Message = "Order placed")]
            public static void OrderPlaced(ILogger logger, [LogProperties] Order order)
            {
            }
        }
        """;

    [Fact]
    public async Task LogProperties_TypeWithAnUnclassifiedProperty_ReportsYAF12001()
    {
        const string source = Usings + Log + """
            public sealed class Order
            {
                [PublicData]
                public string Number { get; init; } = "";

                public string Note { get; init; } = "";

                public byte[] Data { get; init; } = [];
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF12001 YAF.Observability order: The type 'Probe.Order' is logged with [LogProperties] and has unclassified properties: "
            + "'Data', 'Note'");
    }

    [Fact]
    public async Task LogProperties_OnlyMembersThatDefaultToInternal_NoDiagnostic()
    {
        const string source = Usings + Log + """
            public enum OrderState { Open, Closed }

            public sealed class Order
            {
                public int Lines { get; init; }

                public decimal Total { get; init; }

                public bool Paid { get; init; }

                public System.DateTimeOffset? PlacedAt { get; init; }

                public OrderState State { get; init; }

                public YAF.Core.Ids.TenantId Tenant { get; init; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LogProperties_InheritedUnclassifiedProperty_ReportsYAF12001()
    {
        const string source = Usings + Log + """
            public class Entry
            {
                public string Note { get; init; } = "";
            }

            public sealed class Order : Entry
            {
                [PublicData]
                public string Number { get; init; } = "";
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF12001 YAF.Observability order: The type 'Probe.Order' is logged with [LogProperties] and has unclassified properties: "
            + "'Note'");
    }

    [Fact]
    public async Task LogProperties_ClassifiedType_NoDiagnostic()
    {
        const string source = Usings + Log + """
            [InternalData]
            public sealed class Order
            {
                public string Number { get; init; } = "";

                public string Note { get; init; } = "";
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LogProperties_EveryPropertyClassified_NoDiagnostic()
    {
        const string source = Usings + Log + """
            [PersonalData(PersonalDataCategory.Contact)]
            public sealed record EmailAddress(string Value);

            public sealed class Order
            {
                [PublicData]
                public string Number { get; init; } = "";

                [SecretData]
                public string Token { get; init; } = "";

                public EmailAddress? Buyer { get; init; }

                private string Hidden { get; init; } = "";

                public static string Shared { get; set; } = "";
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LogProperties_IgnoredProperty_NoDiagnostic()
    {
        const string source = Usings + Log + """
            public sealed class Order
            {
                [PublicData]
                public string Number { get; init; } = "";

                [LogPropertyIgnore]
                public string Note { get; init; } = "";
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task NoLogProperties_NoDiagnostic()
    {
        const string source = Usings + """
            public static class Log
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Order {Number} placed")]
                public static void OrderPlaced(ILogger logger, Order order)
                {
                }
            }

            public sealed class Order
            {
                public string Note { get; init; } = "";
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Diagnostic_IsAnError()
    {
        const string source = Usings + Log + """
            public sealed class Order
            {
                public string Note { get; init; } = "";
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.Severity.Should().Be(DiagnosticSeverity.Error);
    }

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(source, analyzers: [new LogPropertiesAnalyzer()]);

    private static string Describe(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.Descriptor.Category} {Text(diagnostic)}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
