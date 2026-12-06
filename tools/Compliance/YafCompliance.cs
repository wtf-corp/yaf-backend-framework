namespace YAF.Compliance;

/// <summary>
/// The <c>yaf-compliance</c> tool (ADR-0021 decision 5): <c>generate</c> writes the generated references, <c>check</c> exits 1 when a committed
/// one differs from what <c>generate</c> would write. Both run against the repository that contains the working directory.
/// </summary>
internal static class YafCompliance
{
    private static readonly (string Path, Func<string> Render)[] s_references =
    [
        (TelemetryReference.Path, TelemetryReference.Render),
        (ConfigurationReference.Path, ConfigurationReference.Render),
        (UnsafeOptionsReference.Path, UnsafeOptionsReference.Render),
    ];

    /// <summary>Runs the tool in the repository that contains the working directory.</summary>
    /// <param name="args"><c>generate</c> or <c>check</c>.</param>
    /// <returns>0 on success, 1 when <c>check</c> found a file that differs, 2 on a usage error.</returns>
    internal static int Main(string[] args) => Run(args, FindRoot(Directory.GetCurrentDirectory()), Console.Out);

    /// <summary>Runs <c>generate</c> or <c>check</c> against the repository at <paramref name="root"/>.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="root">The repository root.</param>
    /// <param name="output">Where the tool reports what it wrote or what differs.</param>
    /// <returns>0 on success, 1 when <c>check</c> found a file that differs, 2 on a usage error.</returns>
    internal static int Run(string[] args, string root, TextWriter output)
    {
        switch (args)
        {
            case ["generate"]:
                foreach (var (path, render) in s_references)
                {
                    var file = Path.Combine(root, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, render());
                    output.WriteLine($"wrote {path}");
                }

                return 0;

            case ["check"]:
                var differing = s_references
                    .Where(reference => !File.Exists(Path.Combine(root, reference.Path))
                        || File.ReadAllText(Path.Combine(root, reference.Path)) != reference.Render())
                    .Select(reference => reference.Path)
                    .ToList();
                foreach (var path in differing)
                {
                    output.WriteLine($"{path} differs from its source; run `dotnet run --project tools/Compliance -- generate` and commit the result.");
                }

                return differing.Count == 0 ? 0 : 1;

            default:
                output.WriteLine("usage: yaf-compliance generate | check");
                return 2;
        }
    }

    /// <summary>Finds the repository root: the nearest directory at or above <paramref name="start"/> that holds <c>YAF.slnx</c>.</summary>
    /// <param name="start">The directory to start from.</param>
    /// <returns>The repository root.</returns>
    /// <exception cref="InvalidOperationException">No directory at or above <paramref name="start"/> holds <c>YAF.slnx</c>.</exception>
    internal static string FindRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "YAF.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"No YAF.slnx at or above {start}.");
    }
}
