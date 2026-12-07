using YAF.Compliance;

namespace Compliance.Tests;

// 09 §9; ADR-0005; ADR-0021 decisions 5 and 8; plan 0020, T51; plan 0023, T11.
public sealed class UnsafeOptionsReferenceTests
{
    [Fact]
    public void CommittedFile_ListsEveryRegisteredSwitch()
    {
        var root = YafCompliance.FindRoot(AppContext.BaseDirectory);

        var committed = File.ReadAllText(Path.Combine(root, UnsafeOptionsReference.Path));

        committed.Should().Be(UnsafeOptionsReference.Render(), "the committed file is regenerated with `dotnet run --project tools/Compliance -- generate`");
        UnsafeOptionsReference.Registry().Entries.Should().NotBeEmpty();
        UnsafeOptionsReference.Registry().Entries.Should().AllSatisfy(entry => committed.Should().Contain($"| `{entry.Key}` | {entry.Value} |"));
        committed.Should().Contain("| `Persistence:DisableRowLevelSecurity` |");
        committed.Should().Contain("| `Encryption:AllowEphemeralKey` |");
    }

    [Fact]
    public void Page_StatesWhatTheFrameworkDoesNotClaim()
    {
        var page = UnsafeOptionsReference.Render();

        page.Should().StartWith(UnsafeOptionsReference.GeneratedNotice);
        page.Should().Contain("## What YAF does not claim");
        page.IndexOf("## What YAF does not claim", StringComparison.Ordinal).Should()
            .BeLessThan(page.IndexOf("## Switches", StringComparison.Ordinal), "the page opens with what the framework does not claim (ADR-0021 decision 8)");
        page.Should().Contain("`Security:AcknowledgedUnsafe`");
        page.Should().NotContainEquivalentOf("compliant").And.NotContainEquivalentOf("certified");
    }
}
