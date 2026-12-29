// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenSerializers.Json.Package.Tests;

public sealed class RunFolderTests
{
    [Test]
    public async Task The_folder_is_created_below_the_artifacts_folder_of_the_repository()
    {
        var repoRoot = PackageFeedFixture.FindRepoRoot();
        using var folder = new RunFolder(repoRoot);

        await Assert.That(Directory.Exists(folder.Path)).IsTrue();
        await Assert.That(folder.Path).StartsWith(Path.Combine(repoRoot, "artifacts") + Path.DirectorySeparatorChar);
    }

    [Test]
    public async Task Dispose_deletes_the_folder_and_its_content()
    {
        var folder = new RunFolder(PackageFeedFixture.FindRepoRoot());
        File.WriteAllText(Path.Combine(folder.Path, "file.txt"), "x");

        folder.Dispose();

        await Assert.That(Directory.Exists(folder.Path)).IsFalse();
    }

    [Test]
    [Arguments(typeof(IOException))]
    [Arguments(typeof(UnauthorizedAccessException))]
    public async Task Dispose_logs_an_IOException_or_UnauthorizedAccessException_and_leaves_the_folder(
        Type exceptionType
    )
    {
        var failure = (Exception)Activator.CreateInstance(exceptionType, "locked")!;
        var log = new StringWriter();
        var folder = new RunFolder(PackageFeedFixture.FindRepoRoot(), _ => throw failure, log);

        folder.Dispose();

        try
        {
            await Assert.That(log.ToString()).Contains(folder.Path).And.Contains("locked");
            await Assert.That(Directory.Exists(folder.Path)).IsTrue();
        }
        finally
        {
            Directory.Delete(folder.Path, recursive: true);
        }
    }

    [Test]
    public async Task Dispose_lets_any_other_exception_escape()
    {
        var folder = new RunFolder(
            PackageFeedFixture.FindRepoRoot(),
            _ => throw new InvalidOperationException("not an IO failure")
        );

        var act = folder.Dispose;

        try
        {
            await Assert.That(act).Throws<InvalidOperationException>().WithMessage("not an IO failure");
        }
        finally
        {
            Directory.Delete(folder.Path, recursive: true);
        }
    }
}
