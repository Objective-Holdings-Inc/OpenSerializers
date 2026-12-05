using System.Text.RegularExpressions;
using FluentAssertions;

namespace OpenSerializers.Json.Tests;

/// <summary>
/// A project file names other folders through an MSBuild property, never through an absolute user path: such a
/// path is machine-specific and breaks two worktrees side by side.
/// </summary>
public sealed partial class ProjectFileHygieneTests
{
    private static readonly string[] Extensions = [".csproj", ".props", ".targets", ".slnx"];

    private static readonly string[] SkippedFolders = ["bin", "obj", "artifacts", "node_modules"];

    [Fact]
    public void NoProjectFileHoldsAnAbsolutePath()
    {
        var root = FindRepoRoot();
        var offenders = new List<string>();
        foreach (var file in ProjectFiles(root))
        {
            var lines = File.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (AbsolutePath().IsMatch(lines[index]))
                {
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{index + 1}");
                }
            }
        }

        offenders.Should().BeEmpty();
    }

    [Theory]
    [InlineData("<A Include=\"/home/someone/Repos/x/x.csproj\" />", true)]
    [InlineData("<A Include=\"/Users/someone/x/x.csproj\" />", true)]
    [InlineData("<A Include=\"C:\\work\\x.csproj\" />", true)]
    [InlineData("<A Include=\"D:/work/x.csproj\" />", true)]
    [InlineData("<A Include=\"~/work/x.csproj\" />", true)]
    [InlineData("<A Include=\"../.t3/worktrees/id/x.csproj\" />", true)]
    [InlineData("<A Include=\"$(SomeRoot)/src/x.csproj\" />", false)]
    [InlineData("<A Include=\"../../src/x/x.csproj\" />", false)]
    [InlineData("<A Include=\"https://example.org/x\" />", false)]
    public void TheAbsolutePathPatternRecognisesUserPathsAndNothingElse(string line, bool expected) =>
        AbsolutePath().IsMatch(line).Should().Be(expected);

    private static IEnumerable<string> ProjectFiles(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            if (Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }

        foreach (var child in Directory.EnumerateDirectories(folder))
        {
            var name = Path.GetFileName(child);
            if (name[0] == '.' || SkippedFolders.Contains(name))
            {
                continue;
            }

            foreach (var file in ProjectFiles(child))
            {
                yield return file;
            }
        }
    }

    private static string FindRepoRoot()
    {
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent
        )
        {
            if (File.Exists(Path.Combine(directory.FullName, "OpenSerializers.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("OpenSerializers.slnx was not found.");
    }

    // A user folder (/home/, /Users/, ~/), a drive path (C:\ or C:/) or a worktree folder (.t3/worktrees).
    [GeneratedRegex("""(/home/|/Users/|(?<![A-Za-z0-9~])~/|(?<![A-Za-z0-9])[A-Za-z]:[\\/](?!/)|\.t3/worktrees)""")]
    private static partial Regex AbsolutePath();
}
