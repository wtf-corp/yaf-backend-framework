using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Mementos;

namespace Analyzers.Tests.Mementos;

// YAF5002 (05 §6; plan 0023, decision log "Supported protected member types", deviation 8): a protected memento member has a type the
// generated code can turn into bytes and back.
public sealed class ProtectedTypeAnalyzerTests
{
    private const string Usings = """
        using System;
        using YAF.Core.Classification;
        using YAF.Domain.Mementos;
        using YAF.Domain.ValueObjects;

        namespace Probe;

        """;

    [Fact]
    public async Task ProtectedMoneyMember_ReportsYAF5002()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [PersonalData(PersonalDataCategory.Financial)]
                Money Fee { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF5002");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'Fee' is stored protected, but its type 'Money' cannot be: use string, byte[], EmailAddress, Currency or Percentage");
        Text(diagnostic).Should().Be("Fee");
    }

    [Fact]
    public async Task ProtectedStringAndEmailAddress_ReportNothing()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                string Surname { get; set; }

                EmailAddress Email { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ProtectedBytesCurrencyAndPercentage_ReportNothing()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [SecretData]
                byte[] Token { get; set; }

                [PersonalData(PersonalDataCategory.Financial)]
                Currency PaidIn { get; set; }

                [SensitivePersonalData(PersonalDataCategory.Health)]
                Percentage Disability { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ProtectedNullableString_ReportsNothing()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                string? MiddleName { get; set; }

                EmailAddress? Contact { get; set; }

                [SecretData]
                byte[]? Token { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task StoredInClearDateMember_ReportsNothing()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                [StoredInClear("sorted by age")]
                DateOnly BirthDate { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ProtectedNullableValueType_ReportsYAF5002()
    {
        const string source = """
            public interface IRoomMemento : IAggregateMemento
            {
                [SecretData]
                int? DoorCode { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'DoorCode' is stored protected, but its type 'int?' cannot be: use string, byte[], EmailAddress, Currency or Percentage");
    }

    [Fact]
    public async Task TypeClassifiedMember_ReportsYAF5002()
    {
        const string source = """
            [SensitivePersonalData(PersonalDataCategory.Health)]
            public sealed record Diagnosis(string Code);

            public interface IPatientMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                Diagnosis Finding { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.GetMessage(CultureInfo.InvariantCulture).Should()
            .Be("'Finding' is stored protected, but its type 'Diagnosis' cannot be: use string, byte[], EmailAddress, Currency or Percentage");
    }

    [Fact]
    public async Task UnprotectedMoneyMember_ReportsNothing()
    {
        const string source = """
            public interface ISessionMemento : IAggregateMemento
            {
                Money Price { get; set; }

                [PersonalData(PersonalDataCategory.Financial)]
                [StoredInClear("summed in reports")]
                Money Fee { get; set; }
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
                [PersonalData(PersonalDataCategory.Financial)]
                Money Fee { get; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task MemberInheritedFromPlainInterface_IsReported()
    {
        const string source = """
            public interface IHasBirthDate
            {
                [PersonalData(PersonalDataCategory.Identity)]
                DateOnly BirthDate { get; set; }
            }

            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento, IHasBirthDate
            {
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF5002");
        Text(diagnostic).Should().Be("BirthDate");
    }

    [Fact]
    public async Task SupportedInheritedMember_IsNotReported()
    {
        const string source = """
            public interface IHasSurname
            {
                [PersonalData(PersonalDataCategory.Identity)]
                string Surname { get; set; }
            }

            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento, IHasSurname
            {
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task MemberInheritedFromMemento_IsReportedOnce()
    {
        const string source = """
            public interface IPersonMemento : IEntityMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                DateOnly BirthDate { get; set; }
            }

            public interface IAttendeeMemento : IAggregateMemento, IPersonMemento
            {
            }
            """;

        using var result = await RunAsync(source);

        Text(result.Diagnostics.Should().ContainSingle().Which).Should().Be("BirthDate");
    }

    [Fact]
    public async Task MemberOfPlainInterfaceReachedThroughTwoMementos_IsReportedOnce()
    {
        const string source = """
            public interface IHasCost
            {
                [PersonalData(PersonalDataCategory.Financial)]
                Money Cost { get; set; }
            }

            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento, IHasCost
            {
            }

            public interface ISpeakerMemento : IAggregateMemento, IDataSubjectOwnedMemento, IHasCost
            {
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF5002");
        Text(diagnostic).Should().Be("Cost");
    }

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(Usings + source, analyzers: [new ProtectedTypeAnalyzer()]);

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
