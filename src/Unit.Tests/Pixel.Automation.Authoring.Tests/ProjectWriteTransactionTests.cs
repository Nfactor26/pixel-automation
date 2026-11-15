using NUnit.Framework;
using Pixel.Automation.Authoring;

namespace Pixel.Automation.Authoring.Tests;

public class ProjectWriteTransactionTests
{
    private const string Version = "1.0.0.0";
    private const string Existing = Version + "/TestCases/existing.test";
    private const string Added = Version + "/Scripts/new/add.csx";
    private sealed class InterruptedWriteException : Exception { }

    [Test]
    public void ASecondWriterCannotEnterAndTheLockIsReleasedOnDispose()
    {
        WithProject((project, _, _) =>
        {
            var first = new ProjectWriteTransaction(project);
            var second = new ProjectWriteTransaction(project + Path.DirectorySeparatorChar);
            using (first.Lock())
            {
                var busy = Assert.Throws<AuthoringException>(() => second.Lock());
                Assert.That(busy!.Diagnostic.Code, Is.EqualTo("PROJECT_BUSY"));
            }
            using (second.Lock())
                Assert.That(File.Exists(Path.Combine(project, ProjectWriteTransaction.LockName)), Is.True);
            Assert.That(File.Exists(Path.Combine(project, ProjectWriteTransaction.LockName)), Is.False);
        });
    }

    [Test]
    public void InjectedIoFailureRollsBackAlreadyPublishedFiles()
    {
        WithProject((project, stage, changes) =>
        {
            var transaction = new ProjectWriteTransaction(project);
            using var locked = transaction.Lock();
            var failure = Assert.Throws<AuthoringException>(() => transaction.Publish(stage, Version, changes, count =>
            {
                if (count == 2) throw new IOException("Injected publication failure");
            }));
            Assert.That(failure!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"));
            AssertRestored(project, changes);
        });
    }

    [Test]
    public void InterruptedLegacyMetadataMigrationRestoresDeletedMetadata()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-write-migration-test-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var stage = Path.Combine(root, "stage");
        const string legacy = "provenance.json";
        const string scoped = Version + "/Temp/provenance.json";
        try
        {
            Write(project, "project.atm", "{}");
            Write(project, legacy, "legacy provenance");
            Write(project, scoped, "old scoped provenance");
            Write(stage, scoped, "migrated provenance");
            var entries = new List<ProjectWriteTransaction.Entry>
            {
                new(scoped, ProjectWriteTransaction.HashIfPresent(Path.Combine(project, scoped)), ProjectWriteTransaction.HashIfPresent(Path.Combine(stage, scoped))),
                new(legacy, ProjectWriteTransaction.HashIfPresent(Path.Combine(project, legacy)), null)
            };
            var transaction = new ProjectWriteTransaction(project);
            using (transaction.Lock())
            {
                var failure = Assert.Throws<AuthoringException>(() => transaction.Publish(stage, Version, entries, count =>
                {
                    if (count == 2) throw new IOException("Injected migration publication failure");
                }));
                Assert.That(failure!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"));
            }
            Assert.That(File.ReadAllText(Path.Combine(project, legacy)), Is.EqualTo("legacy provenance"));
            Assert.That(File.ReadAllText(Path.Combine(project, scoped)), Is.EqualTo("old scoped provenance"));
            Assert.That(Directory.Exists(Path.Combine(project, ProjectWriteTransaction.DirectoryName)), Is.False);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void InterruptedWriteCanBeRecoveredByANewWriter()
    {
        WithProject((project, stage, changes) =>
        {
            var transaction = new ProjectWriteTransaction(project);
            using (transaction.Lock())
            {
                Assert.Throws<InterruptedWriteException>(() => transaction.Publish(stage, Version, changes, count =>
                {
                    if (count == 2) throw new InterruptedWriteException();
                }));
            }
            Assert.That(ProjectWriteTransaction.HashIfPresent(Path.Combine(project, Added)), Is.EqualTo(changes[0].After));
            Assert.That(ProjectWriteTransaction.HashIfPresent(Path.Combine(project, Existing)), Is.EqualTo(changes[1].After));
            var pending = Assert.Throws<AuthoringException>(transaction.RequireClean);
            Assert.That(pending!.Diagnostic.Code, Is.EqualTo("PROJECT_RECOVERY_REQUIRED"));
            var service = new ProjectAppendService();
            Assert.That(service.Recover(project), Is.EqualTo(2));
            AssertRestored(project, changes);
            Assert.That(service.Recover(project), Is.Zero);
        });
    }

    [Test]
    public void RecoveryPreservesEditsMadeAfterTheInterruption()
    {
        WithProject((project, stage, changes) =>
        {
            var transaction = new ProjectWriteTransaction(project);
            using (transaction.Lock())
                Assert.Throws<InterruptedWriteException>(() => transaction.Publish(stage, Version, changes, count =>
                {
                    if (count == 2) throw new InterruptedWriteException();
                }));
            File.WriteAllText(Path.Combine(project, Existing), "later Designer edit");
            var conflict = Assert.Throws<AuthoringException>(() => new ProjectAppendService().Recover(project));
            Assert.That(conflict!.Diagnostic.Code, Is.EqualTo("RECOVERY_CONFLICT"));
            Assert.That(File.ReadAllText(Path.Combine(project, Existing)), Is.EqualTo("later Designer edit"));
            Assert.That(ProjectWriteTransaction.HashIfPresent(Path.Combine(project, Added)), Is.EqualTo(changes[0].After));
            Assert.That(Directory.Exists(Path.Combine(project, ProjectWriteTransaction.DirectoryName)), Is.True);
        });
    }

    private static void AssertRestored(string project, List<ProjectWriteTransaction.Entry> changes)
    {
        Assert.That(ProjectWriteTransaction.HashIfPresent(Path.Combine(project, Existing)), Is.EqualTo(changes[1].Before));
        Assert.That(File.Exists(Path.Combine(project, Added)), Is.False);
        Assert.That(Directory.Exists(Path.Combine(project, Version, "Scripts", "new")), Is.False);
        Assert.That(Directory.Exists(Path.Combine(project, ProjectWriteTransaction.DirectoryName)), Is.False);
    }

    private static void WithProject(Action<string, string, List<ProjectWriteTransaction.Entry>> exercise)
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-write-test-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var stage = Path.Combine(root, "stage");
        try
        {
            Write(project, Existing, "original native bytes");
            Write(project, "project.atm", "{}");
            Write(stage, Existing, "replacement native bytes");
            Write(stage, Added, "new script");
            exercise(project, stage, new[] { Added, Existing }.Select(relative =>
                new ProjectWriteTransaction.Entry(relative,
                    ProjectWriteTransaction.HashIfPresent(Path.Combine(project, relative)),
                    ProjectWriteTransaction.HashIfPresent(Path.Combine(stage, relative))!)).ToList());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static void Write(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
