#nullable enable
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Automation.Projects;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Scripting.Common.CSharp;
using Pixel.Scripting.Editor.Core.Contracts;
using Pixel.Scripting.Script.Editor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
public sealed class AutomationProjectDataModelServiceFixture
{
    [Test]
    public async Task CommittedDiskChangesDoNotMakeUnchangedCodeBuffersLookDirty()
    {
        var sourceDirectory = Path.Combine(Path.GetTempPath(), "pixel-code-buffer-baseline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sourceDirectory);
        try
        {
            var workspace = Substitute.For<ICodeWorkspaceManager>();
            workspace.GetProjectDocuments("Model").Returns(new[] { "Row.cs" });
            var buffer = "namespace Sample { public class Row {} }";
            workspace.GetBufferAsync("Row.cs", "Model").Returns(_ => Task.FromResult(buffer));
            var editorService = Substitute.For<IEditorService>();
            editorService.GetWorkspaceManager().Returns(workspace);
            var factory = new CodeEditorFactory(editorService);
            factory.Initialize(sourceDirectory, Array.Empty<string>(), Array.Empty<string>());
            factory.AddProject("Model", "Sample", Array.Empty<string>());
            factory.AddDocument("Row.cs", "Model", buffer);

            await File.WriteAllTextAsync(Path.Combine(sourceDirectory, "Row.cs"), "namespace Sample { public class Row { public int Id; } }");
            Assert.That(await factory.HasUnsavedChangesAsync("Model", sourceDirectory), Is.False,
                "A committed disk update must not be mistaken for a changed user buffer.");

            buffer = "namespace Sample { public class Row { public string Unsaved; } }";
            Assert.That(await factory.HasUnsavedChangesAsync("Model", sourceDirectory), Is.True);
        }
        finally
        {
            if (Directory.Exists(sourceDirectory)) Directory.Delete(sourceDirectory, recursive: true);
        }
    }

    [Test]
    public async Task CompilesInterdependentBatchRejectsInvalidCandidateAndReportsBreakingRename()
    {
        var harness = CreateHarness();
        try
        {
            var emptyList = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            var created = await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                emptyList.Revision,
                new[]
                {
                    new AutomationProjectDataModelFile("OrderRow.cs", "namespace Sample { public class OrderRow { public int Id { get; set; } } }"),
                    new AutomationProjectDataModelFile("OrderEnvelope.cs", "namespace Sample { public class OrderEnvelope { public OrderRow Row { get; set; } } }")
                });

            Assert.That(await harness.Service.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version,
                "Sample.OrderEnvelope"), Is.Not.Null);
            var compileFailure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.UpdateFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                    created.Revision, new[] { new AutomationProjectDataModelFile("OrderRow.cs", "bad") }));
            Assert.That(compileFailure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataModelCompilationFailed));
            Assert.That(compileFailure.Diagnostics, Is.Not.Empty);
            var unchanged = await harness.Service.GetFileAsync(harness.Project.ProjectId, harness.Version.Version, "OrderRow.cs");
            Assert.That(unchanged.Content, Does.Contain("public class OrderRow"));
            await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                    created.Revision, new[] { new AutomationProjectDataModelFile("OrderRow.cs", "namespace Sample {}") }));
            foreach (var invalidName in new[] { "..\\Outside.cs", "C:\\Outside.cs", "Nested/Model.cs", "Model.txt", "CON.cs", "Model .cs ", "Cafe\u0301.cs" })
            {
                var invalidNameFailure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                    await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                        created.Revision, new[] { new AutomationProjectDataModelFile(invalidName, "namespace Sample {}") }));
                Assert.That(invalidNameFailure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.InvalidDataModelFileName));
            }
            var missingUpdate = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.UpdateFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                    created.Revision, new[] { new AutomationProjectDataModelFile("Missing.cs", "namespace Sample {}") }));
            Assert.That(missingUpdate!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownDataModelFile));

            var current = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            var incompatible = new[]
            {
                new AutomationProjectDataModelFile("OrderRow.cs", "namespace Sample { public class OrderLine { public int Id { get; set; } } }"),
                new AutomationProjectDataModelFile("OrderEnvelope.cs", "namespace Sample { public class OrderEnvelope { public OrderLine Row { get; set; } } }")
            };
            var rejected = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.UpdateFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                    current.Revision, incompatible));
            Assert.That(rejected!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.BreakingDataModelChange), rejected.Message);
            Assert.That(rejected.DataModelImpact!.BreakingChanges, Is.Not.Empty);

            var accepted = await harness.Service.UpdateFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                current.Revision, incompatible, allowBreakingChanges: true);
            Assert.That(accepted.Impact.BreakingChanges, Is.Not.Empty);
            Assert.That(await harness.Service.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version,
                "Sample.OrderLine"), Is.Not.Null);
            await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                    current.Revision, new[] { new AutomationProjectDataModelFile("NewType.cs", "namespace Sample {}") }));
        }
        finally
        {
            harness.Dispose();
        }
    }

    [Test]
    public async Task PersistenceFailureRestoresLocalSourcesAndDoesNotReplaceCachedBuild()
    {
        var harness = CreateHarness();
        try
        {
            var listed = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version, listed.Revision,
                new[] { new AutomationProjectDataModelFile("StableType.cs", "namespace Sample { public class StableType {} }") });
            var before = await harness.Service.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version, "Sample.StableType");
            var current = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            harness.FailPersistence = true;

            var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.UpdateFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                    current.Revision, new[] { new AutomationProjectDataModelFile("StableType.cs", "namespace Sample { public class StableType { public int Value; } }") }));

            Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataModelPersistencePartialFailure), failure.Message);
            var after = await harness.Service.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version, "Sample.StableType");
            Assert.That(after, Is.Not.Null);
            Assert.That(after!.Assembly, Is.SameAs(before!.Assembly));
            var file = await harness.Service.GetFileAsync(harness.Project.ProjectId, harness.Version.Version, "StableType.cs");
            Assert.That(file.Content, Does.Not.Contain("public int Value"));
        }
        finally
        {
            harness.Dispose();
        }
    }

    [Test]
    public async Task ResolverWaitsForFailedWriteAndReadsOnlyTheRestoredSnapshot()
    {
        var harness = CreateHarness();
        try
        {
            var listing = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version, listing.Revision,
                new[] { new AutomationProjectDataModelFile("StableType.cs", "namespace Sample { public class StableType {} }") });
            var before = await harness.Service.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version, "Sample.StableType");
            var current = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            var sourcePath = Path.Combine(harness.InventoryDirectory, harness.Project.ProjectId, harness.Version.Version.ToString(),
                "DataModel", "StableType.cs");
            var originalBytes = await File.ReadAllBytesAsync(sourcePath);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var persistenceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.SetPersistenceGate(gate, persistenceStarted);
            harness.FailPersistence = true;

            var write = harness.Service.UpdateFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                current.Revision, new[] { new AutomationProjectDataModelFile("StableType.cs", "namespace Sample { public class StableType { public int Changed; } }") });
            await persistenceStarted.Task;
            var resolver = harness.Service.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version, "Sample.StableType");
            Assert.That(resolver.IsCompleted, Is.False, "A resolver must wait while the candidate is only partially persisted.");
            gate.SetResult();

            var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () => await write);
            Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataModelPersistencePartialFailure));
            var resolvedAfterRollback = await resolver;
            Assert.That(resolvedAfterRollback!.Assembly, Is.SameAs(before!.Assembly));
            Assert.That(await File.ReadAllBytesAsync(sourcePath), Is.EqualTo(originalBytes));
        }
        finally
        {
            harness.Dispose();
        }
    }

    [Test]
    public async Task OnlinePartialUploadIsQuarantinedAcrossRestartUntilExactBatchIsReconciled()
    {
        var harness = CreateHarness(online: true);
        try
        {
            var initial = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            var created = await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                initial.Revision, new[]
                {
                    new AutomationProjectDataModelFile("Stable.cs", "namespace Sample { public class Stable {} }")
                });
            var original = await harness.Service.GetFileAsync(harness.Project.ProjectId, harness.Version.Version, "Stable.cs");
            harness.FailUploadAt(2);

            var failed = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.UpdateFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                    original.Revision, new[]
                    {
                        new AutomationProjectDataModelFile("Stable.cs", "namespace Sample { public class Stable { public string Name { get; set; } } }"),
                        new AutomationProjectDataModelFile("Added.cs", "namespace Sample { public class Added : Stable {} }", Create: true)
                    }));
            Assert.That(failed!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataModelPersistencePartialFailure));
            var recoveryId = failed.EntityId;
            Assert.That(recoveryId, Is.Not.Empty);

            var restarted = harness.CreateFreshService();
            var quarantinedList = await restarted.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            Assert.That(quarantinedList.PendingRecoveryId, Is.EqualTo(recoveryId));
            Assert.That(quarantinedList.Warning, Does.Contain("reconcile_automation_data_model_files"));
            var stableReadback = await restarted.GetFileAsync(harness.Project.ProjectId, harness.Version.Version, "Stable.cs");
            Assert.That(stableReadback.Content, Is.EqualTo(original.Content));
            Assert.That(harness.RemoteFiles["Stable.cs"], Does.Contain("public string Name"),
                "The fake remote should contain the first accepted upload before recovery.");
            Assert.That(await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await restarted.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version, "Sample.Added")),
                Has.Property(nameof(AutomationProjectManagementException.Code))
                    .EqualTo(AutomationProjectManagementErrorCode.DataModelReconciliationRequired));

            harness.FailUploadAt(0);
            var recovered = await restarted.ReconcilePendingWriteAsync(harness.Project.ProjectId, harness.Version.Version,
                recoveryId!);
            Assert.That(recovered.Files, Is.EquivalentTo(new[] { "Stable.cs", "Added.cs" }));
            var finalReadback = await restarted.GetFileAsync(harness.Project.ProjectId, harness.Version.Version, "Stable.cs");
            Assert.That(finalReadback.Content, Does.Contain("public string Name"));
            Assert.That(await restarted.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version, "Sample.Added"), Is.Not.Null);
            Assert.That((await restarted.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version)).PendingRecoveryId, Is.Null);
        }
        finally
        {
            harness.Dispose();
        }
    }

    [Test]
    public async Task TypeResolutionLoadsAFileBackedCompilerReferenceFromTheProjectReferencesFolder()
    {
        var harness = CreateHarness();
        var scratchDirectory = Path.Combine(Path.GetTempPath(), "pixel-model-reference-" + Guid.NewGuid().ToString("N"));
        var projectReferencesDirectory = Path.Combine(harness.InventoryDirectory, harness.Project.ProjectId,
            harness.Version.Version.ToString(), "References");
        Directory.CreateDirectory(projectReferencesDirectory);
        Directory.CreateDirectory(scratchDirectory);
        try
        {
            var compiler = new WorkspaceManagerFactory().CreateCodeWorkspaceManager(scratchDirectory);
            try
            {
                var defaultReferences = Pixel.Automation.Reference.Manager.AssemblyReferences.DefaultReferences.GetReferences()
                    .Select(reference => reference.Display).Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
                compiler.WithAssemblyReferences(defaultReferences);
                compiler.AddProject("UnloadedExternalModel", "External", Array.Empty<string>());
                compiler.AddDocument("ExternalBase.cs", "UnloadedExternalModel",
                    "namespace External { public abstract class ExternalBase { public abstract string Name { get; } } }");
                using var result = compiler.CompileProject("UnloadedExternalModel", "UnloadedExternalModel");
                result.SaveAssemblyToDisk(projectReferencesDirectory);
            }
            finally
            {
                compiler.Dispose();
            }

            var referencePath = Path.Combine(projectReferencesDirectory, "UnloadedExternalModel.dll");
            Assert.That(AppDomain.CurrentDomain.GetAssemblies().Any(assembly =>
                string.Equals(assembly.GetName().Name, "UnloadedExternalModel", StringComparison.Ordinal)), Is.False);
            harness.References.EditorReferences.CommonEditorReferences.Add(referencePath);
            var listing = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version, listing.Revision,
                new[]
                {
                    new AutomationProjectDataModelFile("ExternalChild.cs", "namespace Sample { public class ExternalChild : External.ExternalBase { public override string Name => \"child\"; } }")
                });

            var resolved = await harness.Service.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version,
                "Sample.ExternalChild");
            Assert.That(resolved, Is.Not.Null);
            Assert.That(resolved!.BaseType!.FullName, Is.EqualTo("External.ExternalBase"));
            Assert.That(resolved.BaseType.Assembly.GetName().Name, Is.EqualTo("UnloadedExternalModel"));
            Assert.That(resolved.BaseType.Assembly.Location, Is.Empty,
                "The dependency should resolve from the isolated collectible context after being absent from the process initially.");
        }
        finally
        {
            harness.Dispose();
            if (Directory.Exists(scratchDirectory)) Directory.Delete(scratchDirectory, recursive: true);
        }
    }

    [Test]
    public async Task UpdateBatchCanAddAndUpdateTogetherAndRejectsWindowsFilenameAliases()
    {
        var harness = CreateHarness();
        try
        {
            var list = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            var created = await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                list.Revision, new[] { new AutomationProjectDataModelFile("OrderRow.cs", "namespace Sample { public class OrderRow { public int Id { get; set; } } }") });
            var updated = await harness.Service.UpdateFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                created.Revision, new[]
                {
                    new AutomationProjectDataModelFile("OrderRow.cs", "namespace Sample { public class OrderRow { public int Id { get; set; } public OrderTag Tag { get; set; } } }"),
                    new AutomationProjectDataModelFile("OrderTag.cs", "namespace Sample { public class OrderTag {} }", Create: true)
                });

            Assert.That(await harness.Service.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version,
                "Sample.OrderTag"), Is.Not.Null);
            var alias = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version, updated.Revision,
                    new[]
                    {
                        new AutomationProjectDataModelFile("Alias.cs", "namespace Sample {}"),
                        new AutomationProjectDataModelFile("alias.CS", "namespace Sample {}")
                    }));
            Assert.That(alias!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DuplicateDataModelFile));
        }
        finally
        {
            harness.Dispose();
        }
    }

    [Test]
    public async Task PublishedVersionRejectsDataModelWrites()
    {
        var harness = CreateHarness();
        try
        {
            harness.Version.IsActive = false;
            var listing = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version,
                    listing.Revision, new[] { new AutomationProjectDataModelFile("NewModel.cs", "namespace Sample {}") }));

            Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishedVersionNotEditable));
            Assert.That((await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version)).Files, Is.Empty);
        }
        finally
        {
            harness.Dispose();
        }
    }

    [Test]
    public async Task ClosedVersionTypeResolutionRebuildsAfterRestartAndReferenceChanges()
    {
        var harness = CreateHarness();
        try
        {
            var listing = await harness.Service.ListFilesAsync(harness.Project.ProjectId, harness.Version.Version);
            await harness.Service.AddFilesAsync(harness.Project.ProjectId, harness.Version.Version, listing.Revision,
                new[] { new AutomationProjectDataModelFile("OrderRow.cs", "namespace Sample { public class OrderRow {} }") });
            var firstType = await harness.Service.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version, "Sample.OrderRow");

            // A fresh service instance models Designer restart and has no in-memory assembly cache.
            var restartedService = harness.CreateFreshService();
            var restartedType = await restartedService.ResolveTypeAsync(harness.Project.ProjectId, harness.Version.Version, "Sample.OrderRow");
            Assert.That(restartedType, Is.Not.Null);
            Assert.That(restartedType!.Assembly, Is.Not.SameAs(firstType!.Assembly));

            harness.References.EditorReferences.CommonEditorReferences.Add(typeof(System.Xml.XmlDocument).Assembly.Location);
            var afterReferenceChange = await restartedService.ResolveTypeAsync(harness.Project.ProjectId,
                harness.Version.Version, "Sample.OrderRow");
            Assert.That(afterReferenceChange, Is.Not.Null);
            Assert.That(afterReferenceChange!.Assembly, Is.Not.SameAs(restartedType.Assembly));
        }
        finally
        {
            harness.Dispose();
        }
    }

    private static Harness CreateHarness(bool online = false)
    {
        var relativeDirectory = Path.Combine(".builds", "model-service-test-" + Guid.NewGuid().ToString("N"));
        var absoluteDirectory = Path.Combine(Environment.CurrentDirectory, relativeDirectory);
        var settings = new ApplicationSettings { AutomationDirectory = relativeDirectory, IsOfflineMode = !online };
        var version = new VersionInfo(new Version(1, 0));
        var project = new AutomationProject { ProjectId = "model-project", Name = "Model project", Namespace = "Sample" };
        project.AvailableVersions.Add(version);
        var catalog = Substitute.For<IAutomationProjectCatalog>();
        catalog.GetProjectVersion(project.ProjectId, version.Version).Returns(new AutomationProjectVersionDetail(
            new AutomationProjectSummary(project.ProjectId, project.Name, new[] { new AutomationProjectVersionSummary("1.0", true, false) }, "1.0"),
            new AutomationProjectVersionSummary("1.0", true, false), "revision"));
        var dataManager = Substitute.For<IProjectDataManager>();
        dataManager.GetProjectById(project.ProjectId).Returns(project);
        dataManager.GetProjectVersionRevision(project.ProjectId, version).Returns("local-revision");
        var references = new ProjectReferences();
        var remoteFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        dataManager.ReadProjectReferencesAsync(project, version).Returns(Task.FromResult(references));
        dataManager.DownloadDataModelFilesAsync(project, version).Returns(_ =>
        {
            if (online)
            {
                var dataModelDirectory = Path.Combine(absoluteDirectory, project.ProjectId, version.ToString(), "DataModel");
                if (Directory.Exists(dataModelDirectory)) Directory.Delete(dataModelDirectory, recursive: true);
                Directory.CreateDirectory(dataModelDirectory);
                foreach (var file in remoteFiles)
                    File.WriteAllText(Path.Combine(dataModelDirectory, file.Key), file.Value);
            }
            return Task.CompletedTask;
        });
        var failPersistence = false;
        var uploadNumber = 0;
        var failUploadNumber = 0;
        TaskCompletionSource? persistenceGate = null;
        TaskCompletionSource? persistenceStarted = null;
        dataManager.AddOrUpdateDataFileAsync(project, version, Arg.Any<string>(), Arg.Any<string>())
            .Returns(async _ =>
            {
                persistenceStarted?.TrySetResult();
                if (persistenceGate != null) await persistenceGate.Task;
                if (failPersistence) throw new IOException("simulated source persistence failure");
                if (online)
                {
                    uploadNumber++;
                    if (failUploadNumber > 0 && uploadNumber == failUploadNumber)
                        throw new IOException("simulated remote batch rejection");
                    var upload = _.ArgAt<string>(2);
                    remoteFiles[Path.GetFileName(upload)] = File.ReadAllText(upload);
                }
            });
        var coordinator = new AutomationProjectWriteCoordinator();
        IAutomationProjectDataModelService CreateService() => new AutomationProjectDataModelService(catalog, dataManager,
            new WorkspaceManagerFactory(), Substitute.For<IApplicationFileSystem>(), new JsonSerializer(),
            settings, coordinator);
        var service = CreateService();
        return new Harness(service, project, version, absoluteDirectory,
            value => failPersistence = value, value => persistenceGate = value,
            value => persistenceStarted = value, value =>
            {
                uploadNumber = 0;
                failUploadNumber = value;
            }, remoteFiles, references, CreateService);
    }

    private sealed class Harness : IDisposable
    {
        private readonly string directory;
        private readonly Action<bool> setFailPersistence;
        private readonly Action<TaskCompletionSource?> setPersistenceGate;
        private readonly Action<TaskCompletionSource?> setPersistenceStarted;
        private readonly Action<int> setFailUploadAt;
        private readonly Dictionary<string, string> remoteFiles;
        private readonly Func<IAutomationProjectDataModelService> createFreshService;

        public Harness(IAutomationProjectDataModelService service, AutomationProject project, VersionInfo version,
            string directory, Action<bool> setFailPersistence, Action<TaskCompletionSource?> setPersistenceGate,
            Action<TaskCompletionSource?> setPersistenceStarted, Action<int> setFailUploadAt,
            Dictionary<string, string> remoteFiles, ProjectReferences references,
            Func<IAutomationProjectDataModelService> createFreshService)
        {
            Service = service;
            Project = project;
            Version = version;
            this.directory = directory;
            this.setFailPersistence = setFailPersistence;
            this.setPersistenceGate = setPersistenceGate;
            this.setPersistenceStarted = setPersistenceStarted;
            this.setFailUploadAt = setFailUploadAt;
            this.remoteFiles = remoteFiles;
            References = references;
            this.createFreshService = createFreshService;
        }

        public IAutomationProjectDataModelService Service { get; }
        public AutomationProject Project { get; }
        public VersionInfo Version { get; }
        public ProjectReferences References { get; }
        public bool FailPersistence { set => setFailPersistence(value); }

        public string InventoryDirectory => directory;

        public IReadOnlyDictionary<string, string> RemoteFiles => remoteFiles;

        public void FailUploadAt(int uploadNumber) => setFailUploadAt(uploadNumber);

        public void SetPersistenceGate(TaskCompletionSource gate, TaskCompletionSource started)
        {
            setPersistenceGate(gate);
            setPersistenceStarted(started);
        }

        public IAutomationProjectDataModelService CreateFreshService() => createFreshService();

        public void Dispose()
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
