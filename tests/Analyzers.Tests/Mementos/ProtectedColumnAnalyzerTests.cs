using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Mementos;

namespace Analyzers.Tests.Mementos;

// YAF5001 (05 §6, Read models; 09 §11; ADR-0011): a query that projects the stored text of a protected member is materialised only through
// ToUnprotectedListAsync or FirstOrDefaultUnprotectedAsync, into a row member marked [Protected].
public sealed class ProtectedColumnAnalyzerTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.EntityFrameworkCore;
        using YAF.Core.Classification;
        using YAF.Domain.Mementos;
        using YAF.Persistence.EfCore;
        using YAF.Persistence.EfCore.Protection;

        namespace Probe;

        public interface ISpeakerMemento : IAggregateMemento, IDataSubjectOwnedMemento
        {
            [PersonalData(PersonalDataCategory.Identity)]
            [StoredInClear("sorted by family name")]
            string FamilyName { get; set; }

            [PersonalData(PersonalDataCategory.Contact)]
            string? Email { get; set; }
        }

        [MementoData]
        internal sealed partial class SpeakerData : ISpeakerMemento;

        internal sealed record SpeakerRow(Guid Id, string FamilyName, [property: Protected] string? Email);

        internal sealed record PlainRow(Guid Id, string? Email);

        """;

    [Fact]
    public async Task SelectProtectedThenToListAsync_ReportsYAF5001()
    {
        const string source = """
            internal static class SpeakerReadModel
            {
                public static Task<List<SpeakerRow>> ListAsync(IQueryable<SpeakerData> speakers, CancellationToken ct) => speakers
                    .OrderBy(speaker => speaker.FamilyName)
                    .Select(speaker => new SpeakerRow(speaker.Id, speaker.FamilyName, speaker.EmailProtected))
                    .ToListAsync(ct);
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF5001");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should().Be(
            "'EmailProtected' is the stored text of a protected member: materialise the query with ToUnprotectedListAsync or "
            + "FirstOrDefaultUnprotectedAsync, which return the clear value");
        Text(diagnostic).Should().Be("speaker.EmailProtected");
    }

    [Fact]
    public async Task SelectProtectedThenToUnprotectedListAsync_ReportsNothing()
    {
        const string source = """
            internal static class SpeakerReadModel
            {
                public static Task<List<SpeakerRow>> ListAsync(IQueryable<SpeakerData> speakers, CancellationToken ct) => speakers
                    .OrderBy(speaker => speaker.FamilyName)
                    .Skip(10).Take(10)
                    .Select(speaker => new SpeakerRow(speaker.Id, speaker.FamilyName, speaker.EmailProtected))
                    .ToUnprotectedListAsync(ct);

                public static Task<SpeakerRow?> FindAsync(IQueryable<SpeakerData> speakers, Guid id, CancellationToken ct) => speakers
                    .Where(speaker => speaker.Id == id)
                    .Select(speaker => new SpeakerRow(speaker.Id, speaker.FamilyName, speaker.EmailProtected))
                    .FirstOrDefaultUnprotectedAsync(ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task SelectProtectedThenFirstOrDefaultAsync_Reports()
    {
        const string source = """
            internal static class SpeakerReadModel
            {
                public static Task<SpeakerRow?> FindAsync(IQueryable<SpeakerData> speakers, Guid id, CancellationToken ct) => speakers
                    .Where(speaker => speaker.Id == id)
                    .Select(speaker => new SpeakerRow(speaker.Id, speaker.FamilyName, speaker.EmailProtected))
                    .FirstOrDefaultAsync(ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("YAF5001");
    }

    [Fact]
    public async Task ProtectedUsedOnlyInWhere_ReportsNothing()
    {
        const string source = """
            internal static class SpeakerReadModel
            {
                public static Task<List<Guid>> WithEmailAsync(IQueryable<SpeakerData> speakers, CancellationToken ct) => speakers
                    .Where(speaker => speaker.EmailProtected != null)
                    .Select(speaker => speaker.Id)
                    .ToListAsync(ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task RowMemberWithoutProtectedAttribute_Reports()
    {
        const string source = """
            internal static class SpeakerReadModel
            {
                public static Task<List<PlainRow>> ListAsync(IQueryable<SpeakerData> speakers, CancellationToken ct) => speakers
                    .Select(speaker => new PlainRow(speaker.Id, speaker.EmailProtected))
                    .ToUnprotectedListAsync(ct);
            }
            """;

        using var result = await RunAsync(source);

        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("YAF5001");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).Should().Be(
            "'EmailProtected' is the stored text of a protected member: fill a member of the row marked [Protected] with it");
    }

    [Fact]
    public async Task InitializerIntoProtectedMember_ReportsNothing()
    {
        const string source = """
            internal sealed class SpeakerCard
            {
                public Guid Id { get; init; }

                [Protected]
                public string? Email { get; init; }
            }

            internal static class SpeakerReadModel
            {
                public static Task<List<SpeakerCard>> ListAsync(IQueryable<SpeakerData> speakers, CancellationToken ct) => speakers
                    .Select(speaker => new SpeakerCard { Id = speaker.Id, Email = speaker.EmailProtected })
                    .ToUnprotectedListAsync(ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task SelectProtectedIntoVariable_Reports()
    {
        const string source = """
            internal static class SpeakerReadModel
            {
                public static List<string?> List(IQueryable<SpeakerData> speakers)
                {
                    var emails = speakers.Select(speaker => speaker.EmailProtected);
                    return emails.ToList();
                }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("YAF5001");
    }

    [Fact]
    public async Task SelectPlainColumnsThenToListAsync_ReportsNothing()
    {
        const string source = """
            internal static class SpeakerReadModel
            {
                public static Task<List<string>> NamesAsync(IQueryable<SpeakerData> speakers, CancellationToken ct) => speakers
                    .Select(speaker => speaker.FamilyName)
                    .ToListAsync(ct);
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(Usings + source, [new MementoDataGenerator()], [new ProtectedColumnAnalyzer()]);

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
