using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Mementos;

namespace Analyzers.Tests.Mementos;

// YAF2012 (02 §11, row "Data subject"; 05 §6; plan 0023, deviation 8): a memento with personal data says whose it is, or why it is no one's.
public sealed class DataSubjectAnalyzerTests
{
    private const string Usings = """
        using YAF.Core.Classification;
        using YAF.Domain.Mementos;
        using YAF.Domain.ValueObjects;

        namespace Probe;

        """;

    [Fact]
    public async Task PersonalMemberWithoutSubject_ReportsYAF2012()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                string Surname { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF2012");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'Probe.IAttendeeMemento' holds personal data in 'Surname' but names no data subject");
        Text(diagnostic).Should().Be("IAttendeeMemento");
    }

    [Theory]
    [InlineData("[SensitivePersonalData(PersonalDataCategory.Health)] string Diagnosis { get; set; }", "Diagnosis")]
    [InlineData("EmailAddress? Contact { get; set; }", "Contact")]
    [InlineData("[PersonalData(PersonalDataCategory.Identity)] [StoredInClear(\"sorted by surname\")] string Surname { get; set; }", "Surname")]
    public async Task SensitiveTypeLevelOrStoredInClearMember_Reports(string member, string name)
    {
        var source = $$"""
            public interface IAttendeeMemento : IAggregateMemento
            {
                {{member}}
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be($"'Probe.IAttendeeMemento' holds personal data in '{name}' but names no data subject");
    }

    [Fact]
    public async Task DataSubjectOwned_ReportsNothing()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                string Surname { get; set; }

                EmailAddress? Contact { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task NoDataSubjectMarked_ReportsNothing()
    {
        const string source = """
            [NoDataSubject("the contact belongs to a company, not to one person")]
            public interface ISupplierMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Contact)]
                string ContactEmail { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    [InlineData("null!")]
    public async Task NoDataSubjectWithoutReason_Reports(string reason)
    {
        var source = $$"""
            [NoDataSubject({{reason}})]
            public interface ISupplierMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Contact)]
                string ContactEmail { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF2012");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'Probe.ISupplierMemento' is marked [NoDataSubject] without a reason");
        Text(diagnostic).Should().Be($"NoDataSubject({reason})");
    }

    [Fact]
    public async Task ChildMementoWithPersonalMember_IsCheckedOnItsOwn()
    {
        const string source = """
            public interface ISessionMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                string Host { get; set; }

                System.Collections.Generic.IReadOnlyList<ISpeakerMemento> Speakers { get; }
            }

            public interface ISpeakerMemento : IOwnedEntityMemento
            {
                EmailAddress Email { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'Probe.ISpeakerMemento' holds personal data in 'Email' but names no data subject");
    }

    [Fact]
    public async Task InheritedPersonalMember_IsCheckedOnTheDerivedMemento()
    {
        const string source = """
            [NoDataSubject("a shared shape of contacts")]
            public interface IContactMemento : IEntityMemento
            {
                [PersonalData(PersonalDataCategory.Contact)]
                string Phone { get; set; }
            }

            public interface ISupplierMemento : IAggregateMemento, IContactMemento
            {
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'Probe.ISupplierMemento' holds personal data in 'Phone' but names no data subject");
    }

    [Fact]
    public async Task MementoWithoutPersonalMember_ReportsNothing()
    {
        const string source = """
            public interface IRoomMemento : IAggregateMemento
            {
                [PublicData]
                string Name { get; set; }

                [SecretData]
                string DoorCode { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task NonMementoType_ReportsNothing()
    {
        const string source = """
            public interface IAttendeeView
            {
                [PersonalData(PersonalDataCategory.Identity)]
                string Surname { get; }
            }

            public sealed class Attendee
            {
                [PersonalData(PersonalDataCategory.Identity)]
                public string? Surname { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(Usings + source, analyzers: [new DataSubjectAnalyzer()]);

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
