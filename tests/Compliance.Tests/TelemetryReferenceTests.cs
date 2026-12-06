using YAF.Application.Telemetry;
using YAF.Compliance;

namespace Compliance.Tests;

// 12 §5, §9 item 5; ADR-0021 decision 5; plan 0020, T49, deviations 1 and 2.
public sealed class TelemetryReferenceTests
{
    [Fact]
    public void CommittedFile_MatchesTheCatalogue()
    {
        var root = YafCompliance.FindRoot(AppContext.BaseDirectory);

        var committed = File.ReadAllText(Path.Combine(root, TelemetryReference.Path));

        committed.Should().Be(TelemetryReference.Render(), "the committed file is regenerated with `dotnet run --project tools/Compliance -- generate`");
    }

    [Fact]
    public void Render_ListsEverySpanMetricAndLogEvent()
    {
        var reference = TelemetryReference.Render();

        reference.Should().StartWith(TelemetryReference.GeneratedNotice);
        reference.Should().Contain("| `yaf.request` | `YAF.Application` |");
        reference.Should().Contain("| `yaf.request.duration` | histogram | `s` | `YAF.Application` |");
        reference.Should().Contain("| 3001 | `Unhandled` | `YAF.Http` |");
        TelemetryCatalog.All.Should().AllSatisfy(entry => reference.Should().Contain(
            entry.Kind == "log" ? $"| {entry.EventId} | `{entry.Name}` |" : $"| `{entry.Name}` |"));
    }

    [Fact]
    public void Check_FileDiffers_Exits1()
    {
        var root = Directory.CreateTempSubdirectory("yaf-compliance-").FullName;
        var file = Path.Combine(root, TelemetryReference.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, TelemetryReference.Render() + "edited by hand\n");
        using var output = new StringWriter();

        var exitCode = YafCompliance.Run(["check"], root, output);

        exitCode.Should().Be(1);
        output.ToString().Should().Contain(TelemetryReference.Path);
    }

    [Fact]
    public void Check_AfterGenerate_Exits0()
    {
        var root = Directory.CreateTempSubdirectory("yaf-compliance-").FullName;
        using var output = new StringWriter();

        var generated = YafCompliance.Run(["generate"], root, output);
        var checkedExitCode = YafCompliance.Run(["check"], root, output);

        generated.Should().Be(0);
        checkedExitCode.Should().Be(0);
    }

    [Fact]
    public void Run_UnknownCommand_Exits2()
    {
        using var output = new StringWriter();

        var exitCode = YafCompliance.Run(["publish"], Path.GetTempPath(), output);

        exitCode.Should().Be(2);
    }
}
