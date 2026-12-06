using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Architecture.Tests;

// ADR-0039 decision 1 and "Enforcement": only EXTEXP0013 and EXTEXP0003 are suppressed, only with NoWarn, only in the two projects below.
// No other experimental-API id (EXTEXP*) is suppressed anywhere: not in a project, not in .editorconfig or a .globalconfig, not in C#.
public sealed partial class ExperimentalDiagnosticsTests : IDisposable
{
    private const string NoWarnProject = $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            {NoWarnOpen}$(NoWarn);EXTEXP0013</NoWarn>
          </PropertyGroup>
        </Project>
        """;

    private static readonly string[] s_allowedProjects = ["src/Http/Http.csproj", "tests/Http.Tests/Http.Tests.csproj"];

    private static readonly string[] s_allowedIds = ["EXTEXP0013", "EXTEXP0003"];

    private static readonly string[] s_suppressionProperties = ["NoWarn", "WarningsNotAsErrors"];

    // Split so that this file does not hold the directive it looks for.
    private const string PragmaDisable = "#pragma warning" + " disable";

    // Split for the same reason.
    private const string NoWarnOpen = "<" + "NoWarn>";

    private const string WarningsNotAsErrorsOpen = "<" + "WarningsNotAsErrors>";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("yaf-extexp-");

    [Fact]
    public void Suppression_OutsideAllowedProjects_IsReported()
    {
        Write("src/Core/Core.csproj", NoWarnProject);

        var findings = Scan(_root.FullName);

        findings.Should().ContainSingle().Which.Should().Contain("src/Core/Core.csproj").And.Contain("EXTEXP0013").And.Contain("ADR-0039");
    }

    [Fact]
    public void Suppression_InAllowedProjects_IsAccepted()
    {
        Write("src/Http/Http.csproj", NoWarnProject);
        Write("tests/Http.Tests/Http.Tests.csproj", NoWarnProject);

        var findings = Scan(_root.FullName);

        findings.Should().BeEmpty();
    }

    [Fact]
    public void Suppression_OtherIdInAllowedProject_IsReported()
    {
        Write("src/Http/Http.csproj", NoWarnProject.Replace("EXTEXP0013", "EXTEXP0013;EXTEXP0003;EXTEXP0001", StringComparison.Ordinal));

        var findings = Scan(_root.FullName);

        findings.Should().ContainSingle().Which.Should().Contain("src/Http/Http.csproj").And.Contain("EXTEXP0001");
    }

    [Fact]
    public void WarningsNotAsErrors_InAllowedProject_IsReported()
    {
        var project = NoWarnProject.Replace(NoWarnOpen + "$(NoWarn);EXTEXP0013</NoWarn>", WarningsNotAsErrorsOpen + "EXTEXP0013</WarningsNotAsErrors>", StringComparison.Ordinal);
        Write("tests/Http.Tests/Http.Tests.csproj", project);

        var findings = Scan(_root.FullName);

        findings.Should().ContainSingle().Which.Should().Contain("tests/Http.Tests/Http.Tests.csproj").And.Contain("EXTEXP0013");
    }

    [Theory]
    [InlineData(".editorconfig")]
    [InlineData("src/Http/Http.globalconfig")]
    public void Severity_InAnalyzerConfig_IsReported(string relativePath)
    {
        Write(relativePath, "is_global = true\ndotnet_diagnostic.EXTEXP0013.severity = none\n");

        var findings = Scan(_root.FullName);

        findings.Should().ContainSingle().Which.Should().Contain(relativePath).And.Contain("EXTEXP0013");
    }

    [Theory]
    [InlineData("src/Http/Probe.cs")]
    [InlineData("samples/conference/src/Probe.cs")]
    [InlineData("templates/yaf-service/Probe.cs")]
    public void Pragma_InSourceFile_IsReported(string relativePath)
    {
        Write(relativePath, $"{PragmaDisable} EXTEXP0013\n");

        var findings = Scan(_root.FullName);

        findings.Should().ContainSingle().Which.Should().Contain(relativePath).And.Contain("EXTEXP0013");
    }

    [Fact]
    public void Repository_HasNoSuppressionOutsideAllowedProjects()
    {
        var findings = Scan(RepositoryRoot());

        findings.Should().BeEmpty();
    }

    public void Dispose() => _root.Delete(recursive: true);

    // Every EXTEXP id suppressed outside what ADR-0039 allows, as "<relative path>: <id> ...".
    private static List<string> Scan(string root)
    {
        var findings = new List<string>();
        foreach (var path in Files(root))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            findings.AddRange(Ids(relative, File.ReadAllText(path))
                .Select(id => $"{relative}: {id} is suppressed; ADR-0039 allows only {string.Join(" and ", s_allowedIds)}, only with NoWarn, only in {string.Join(" and ", s_allowedProjects)}"));
        }

        return findings;
    }

    private static IEnumerable<string> Ids(string relativePath, string content)
    {
        if (relativePath.EndsWith(".cs", StringComparison.Ordinal))
        {
            return SourceSuppression().Matches(content).Select(match => match.Groups["id"].Value);
        }

        if (IsAnalyzerConfig(relativePath))
        {
            return AnalyzerConfigSeverity().Matches(content).Select(match => match.Groups["id"].Value);
        }

        var allowedProject = s_allowedProjects.Contains(relativePath);
        return XDocument.Parse(content).Descendants()
            .Where(element => s_suppressionProperties.Contains(element.Name.LocalName))
            .SelectMany(element => ExperimentalId().Matches(element.Value)
                .Select(match => match.Value)
                .Where(id => !(allowedProject && element.Name.LocalName == "NoWarn" && s_allowedIds.Contains(id))));
    }

    private static bool IsAnalyzerConfig(string path) =>
        Path.GetFileName(path) == ".editorconfig" || path.EndsWith(".globalconfig", StringComparison.Ordinal);

    // Project files, Directory.Build.props/.targets, analyzer config files and C# sources, skipping build output, .git and agent worktrees.
    private static IEnumerable<string> Files(string directory)
    {
        var name = Path.GetFileName(directory);
        if (name is "bin" or "obj" or ".git" || (name == "worktrees" && Path.GetFileName(Path.GetDirectoryName(directory)) == ".claude"))
        {
            return [];
        }

        var files = Directory.EnumerateFiles(directory).Where(file => Path.GetFileName(file) is "Directory.Build.props" or "Directory.Build.targets"
            || file.EndsWith(".csproj", StringComparison.Ordinal) || file.EndsWith(".cs", StringComparison.Ordinal) || IsAnalyzerConfig(file));
        return files.Concat(Directory.EnumerateDirectories(directory).SelectMany(Files));
    }

    [GeneratedRegex(@"EXTEXP\d+")]
    private static partial Regex ExperimentalId();

    [GeneratedRegex(@"^\s*#pragma\s+warning\s+disable\b[^\r\n]*?(?<id>EXTEXP\d+)|" + "Suppress" + @"Message(?:Attribute)?\s*\([^)]*?(?<id>EXTEXP\d+)", RegexOptions.Multiline)]
    private static partial Regex SourceSuppression();

    [GeneratedRegex(@"^\s*dotnet_diagnostic\.(?<id>EXTEXP\d+)\.severity\s*=", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex AnalyzerConfigSeverity();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "YAF.slnx")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("YAF.slnx was not found above the test output.");
        }

        return directory.FullName;
    }

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_root.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
