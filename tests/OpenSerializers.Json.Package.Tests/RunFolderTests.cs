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
    [Arguments("..")]
    [Arguments(".")]
    [Arguments("../../etc")]
    [Arguments("../../artifacts-x")]
    [Arguments("../package-tests-x")]
    [Arguments("/etc")]
    public async Task CreateUnderArtifacts_refuses_a_leaf_that_escapes_or_equals_the_package_tests_folder(string leaf)
    {
        var repoRoot = PackageFeedFixture.FindRepoRoot();

        var act = () => RunFolder.CreateUnderArtifacts(repoRoot, leaf);

        var exception = await Assert.That(act).Throws<InvalidOperationException>();
        await Assert.That(exception!.Message).Contains("package-tests");
    }

    [Test]
    [Arguments("artifacts")]
    [Arguments("package-tests")]
    [Arguments("run-folder")]
    public async Task Dispose_refuses_to_delete_when_a_path_segment_is_a_symbolic_link(string linkedSegment)
    {
        var sandbox = Path.Combine(
            PackageFeedFixture.FindRepoRoot(),
            "artifacts",
            "package-tests",
            $"symlink-test-{Guid.NewGuid().ToString("N")}"
        );
        var fakeRepo = Path.Combine(sandbox, "repo");
        var outside = Path.Combine(sandbox, "outside");
        Directory.CreateDirectory(fakeRepo);
        Directory.CreateDirectory(outside);

        try
        {
            var deleteCalled = false;
            var folder = new RunFolder(fakeRepo, _ => deleteCalled = true);
            var leafName = Path.GetFileName(folder.Path);

            if (string.Equals(linkedSegment, "artifacts", StringComparison.Ordinal))
            {
                var artifactsDir = Path.Combine(fakeRepo, "artifacts");
                Directory.Delete(artifactsDir, recursive: true);
                Directory.CreateDirectory(Path.Combine(outside, "package-tests", leafName));
                Directory.CreateSymbolicLink(artifactsDir, outside);
            }
            else if (string.Equals(linkedSegment, "package-tests", StringComparison.Ordinal))
            {
                var packageTestsDir = Path.Combine(fakeRepo, "artifacts", "package-tests");
                Directory.Delete(packageTestsDir, recursive: true);
                Directory.CreateDirectory(Path.Combine(outside, leafName));
                Directory.CreateSymbolicLink(packageTestsDir, outside);
            }
            else
            {
                Directory.Delete(folder.Path, recursive: true);
                Directory.CreateSymbolicLink(folder.Path, outside);
            }

            var act = folder.Dispose;

            var exception = await Assert.That(act).Throws<InvalidOperationException>();
            await Assert.That(exception!.Message).Contains("symbolic link");
            await Assert.That(deleteCalled).IsFalse();
        }
        finally
        {
            if (Directory.Exists(sandbox))
            {
                Directory.Delete(sandbox, recursive: true);
            }
        }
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
