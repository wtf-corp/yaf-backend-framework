using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Mementos;

namespace Analyzers.Tests.Mementos;

// YAF2008 (05 §6, "Stored in clear by decision"; 02 §11; 11 §2): [StoredInClear] only on personal data, and only with a reason.
public sealed class StoredInClearAnalyzerTests
{
    private const string Usings = """
        using YAF.Core.Classification;
        using YAF.Domain.Mementos;

        namespace Probe;

        """;

    [Fact]
    public async Task OnSensitivePersonalMember_ReportsYAF2008()
    {
        const string source = """
            public interface IPatientMemento : IAggregateMemento
            {
                [SensitivePersonalData(PersonalDataCategory.Health)]
                [StoredInClear("the ward list is sorted by diagnosis")]
                string Diagnosis { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF2008");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'Diagnosis' cannot be stored in clear: it is sensitive personal data");
        Text(diagnostic).Should().Be("StoredInClear(\"the ward list is sorted by diagnosis\")");
    }

    [Fact]
    public async Task OnSecretMember_Reports()
    {
        const string source = """
            public interface IClientMemento : IAggregateMemento
            {
                [SecretData]
                [StoredInClear("clients are listed by their secret")]
                string Secret { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF2008");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should().Be("'Secret' cannot be stored in clear: it is secret data");
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    [InlineData("null!")]
    public async Task WithoutReason_Reports(string reason)
    {
        var source = $$"""
            public interface IAttendeeMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                [StoredInClear({{reason}})]
                string Surname { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF2008");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should().Be("'Surname' cannot be stored in clear: it has no reason");
    }

    [Fact]
    public async Task OnPersonalMemberWithReason_ReportsNothing()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                [StoredInClear("the attendee list is sorted by surname")]
                string Surname { get; set; }

                [StoredInClear("the list of contacts is sorted by address")]
                YAF.Domain.ValueObjects.EmailAddress? Contact { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task OnTypeLevelSensitiveType_Reports()
    {
        const string source = """
            [SensitivePersonalData(PersonalDataCategory.Health)]
            public readonly record struct Diagnosis(string Code);

            public interface IPatientMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Health)]
                [StoredInClear("the ward list is sorted by diagnosis")]
                Diagnosis? Diagnosis { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF2008");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'Diagnosis' cannot be stored in clear: it is sensitive personal data");
    }

    [Fact]
    public async Task OnSecretField_Reports()
    {
        const string source = """
            public sealed class Client
            {
                [SecretData]
                [StoredInClear("clients are listed by their secret")]
                public string? Secret;
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("YAF2008");
    }

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(Usings + source, analyzers: [new StoredInClearAnalyzer()]);

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
