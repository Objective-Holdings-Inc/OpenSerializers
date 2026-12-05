using FluentAssertions;

namespace OpenSerializers.Json.Package.Tests;

public sealed class RunFolderTests
{
    [Test]
    public void The_folder_is_created_below_the_artifacts_folder_of_the_repository()
    {
        var repoRoot = PackageFeedFixture.FindRepoRoot();
        using var folder = new RunFolder(repoRoot);

        Directory.Exists(folder.Path).Should().BeTrue();
        folder.Path.Should().StartWith(Path.Combine(repoRoot, "artifacts") + Path.DirectorySeparatorChar);
    }

    [Test]
    public void Dispose_deletes_the_folder_and_its_content()
    {
        var folder = new RunFolder(PackageFeedFixture.FindRepoRoot());
        File.WriteAllText(Path.Combine(folder.Path, "file.txt"), "x");

        folder.Dispose();

        Directory.Exists(folder.Path).Should().BeFalse();
    }

    [Test]
    [Arguments(typeof(IOException))]
    [Arguments(typeof(UnauthorizedAccessException))]
    public void Dispose_logs_an_IOException_or_UnauthorizedAccessException_and_leaves_the_folder(Type exceptionType)
    {
        var failure = (Exception)Activator.CreateInstance(exceptionType, "locked")!;
        var log = new StringWriter();
        var folder = new RunFolder(PackageFeedFixture.FindRepoRoot(), _ => throw failure, log);

        folder.Dispose();

        log.ToString().Should().Contain(folder.Path).And.Contain("locked");
        Directory.Exists(folder.Path).Should().BeTrue();
        Directory.Delete(folder.Path, recursive: true);
    }

    [Test]
    public void Dispose_lets_any_other_exception_escape()
    {
        var folder = new RunFolder(
            PackageFeedFixture.FindRepoRoot(),
            _ => throw new InvalidOperationException("not an IO failure")
        );

        var act = folder.Dispose;

        act.Should().Throw<InvalidOperationException>().WithMessage("not an IO failure");
        Directory.Delete(folder.Path, recursive: true);
    }
}
