#nullable enable
using Caliburn.Micro;
using NSubstitute;
using NUnit.Framework;
using System.Collections.Generic;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core;
using Pixel.Automation.Designer.ViewModels;
using Pixel.Automation.Designer.ViewModels.AutomationBuilder;
using Pixel.Automation.Designer.ViewModels.Mcp;
using Pixel.Automation.Editor.Core.Interfaces;
using Pixel.Automation.Projects;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Persistence.Services.Client;
using Pixel.Automation.RunTime.Serialization;
using System;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using Pixel.Automation.Reference.Manager.Contracts;
using Pixel.Automation.Reference.Manager;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.TestData;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
public sealed class AutomationProjectMcpManagementServiceFixture
{
    private string referenceAutomationDirectory = string.Empty;

    [SetUp]
    public void SetUp()
    {
        referenceAutomationDirectory = Path.Combine(Path.GetTempPath(), "pixel-reference-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(referenceAutomationDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(referenceAutomationDirectory)) Directory.Delete(referenceAutomationDirectory, recursive: true);
    }

    [Test]
    public async Task CreateUsesSharedCreationAndRefreshesHomeWithoutActivatingAnEditor()
    {
        var project = CreateProject("created-project");
        var dirtyEditor = CreateEditor(CreateProject("unrelated-dirty-project"), hasUnsavedChanges: true);
        var (service, projectDataManager, home, registry, creationService, _) = CreateService(project, new[] { dirtyEditor }, "create-revision");

        var created = await service.CreateProjectAsync("New Project");

        Assert.That(created.Project.ProjectId, Is.EqualTo("created-project"));
        Assert.That(created.RequestedVersion.Version, Is.EqualTo("1.0.0.0"));
        Assert.That(created.Revision, Is.EqualTo("create-revision"));
        await creationService.Received(1).CreateProjectAsync("New Project", Arg.Any<CancellationToken>());
        await home.Received(1).AddCreatedProjectAsync(project);
        projectDataManager.Received(1).GetProjectVersionRevision("created-project", Arg.Any<VersionInfo>());
        Assert.That(registry.Find(dirtyEditor.CurrentProject.ProjectId, dirtyEditor.CurrentVersion.Version), Is.SameAs(dirtyEditor));
        await dirtyEditor.DidNotReceive().SaveProjectAsync();
        await dirtyEditor.DidNotReceive().ReloadFromPersistedStateAsync();
    }

    [Test]
    public async Task DataModelWriteRejectsAnUnsavedTargetBufferBeforePersistence()
    {
        var project = CreateProject("dirty-model-project");
        var editor = CreateEditor(project, hasUnsavedChanges: false);
        editor.HasUnsavedDataModelChangesAsync().Returns(Task.FromResult(true));
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => new[] { editor });
        var projectDataManager = Substitute.For<IProjectDataManager>();
        projectDataManager.GetProjectById(project.ProjectId).Returns(project);
        var catalog = new AutomationProjectCatalog(projectDataManager);
        var platformProvider = Substitute.For<IPlatformProvider>();
        platformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        var dataModelService = Substitute.For<IAutomationProjectDataModelService>();
        var candidateResult = new AutomationProjectDataModelWriteResult(project.ProjectId,
            project.LatestActiveVersion.Version.ToString(), "new-revision", new[] { "Row.cs" },
            new AutomationProjectDataModelImpact(Array.Empty<string>(), Array.Empty<string>(),
                Array.Empty<string>(), Array.Empty<string>()));
        dataModelService.AddFilesAsync(project.ProjectId, project.LatestActiveVersion.Version, "revision",
            Arg.Any<IReadOnlyList<AutomationProjectDataModelFile>>(), false, Arg.Any<CancellationToken>(), Arg.Any<Func<Task>>())
            .Returns(async call =>
            {
                await call.Arg<Func<Task>>()();
                return candidateResult;
            });
        var managementService = new DesignerAutomationProjectManagementService(catalog, registry,
            Substitute.For<IAutomationProjectCreationService>(), Substitute.For<IHome>(), platformProvider,
            new AutomationProjectWriteCoordinator(), Substitute.For<IAutomationProjectReferenceService>(),
            Substitute.For<IAutomationProjectFixtureService>(), dataModelService: dataModelService);

        var conflict = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await managementService.AddDataModelFilesAsync(project.ProjectId, project.LatestActiveVersion.Version,
                "revision", new[] { new AutomationProjectDataModelFile("Row.cs", "namespace Example {}") }));

        Assert.That(conflict!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DirtyDataModelBuffer));
        await editor.DidNotReceive().ReloadFromPersistedStateAsync();
    }

    [Test]
    public async Task PublishRejectsAnUnsavedExactTargetEditorBeforeCallingThePublishOperation()
    {
        var project = CreateProject("dirty-publish-project");
        var version = project.LatestActiveVersion.Version;
        var editor = CreateEditor(project, hasUnsavedChanges: true);
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => new[] { editor });
        var projectDataManager = Substitute.For<IProjectDataManager>();
        projectDataManager.GetProjectById(project.ProjectId).Returns(project);
        var platformProvider = Substitute.For<IPlatformProvider>();
        platformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        var publishService = Substitute.For<IAutomationProjectPublishService>();
        publishService.PublishAsync(project.ProjectId, version, "revision", Arg.Any<CancellationToken>(),
            Arg.Any<Func<Task>>()).Returns(async call =>
        {
            await call.Arg<Func<Task>>()();
            return new AutomationProjectPublishResult(project.ProjectId, version.ToString(), "new-revision",
                "Sample.v1.0", true, null, Array.Empty<string>());
        });
        var managementService = new DesignerAutomationProjectManagementService(new AutomationProjectCatalog(projectDataManager),
            registry, Substitute.For<IAutomationProjectCreationService>(), Substitute.For<IHome>(), platformProvider,
            new AutomationProjectWriteCoordinator(), Substitute.For<IAutomationProjectReferenceService>(),
            Substitute.For<IAutomationProjectFixtureService>(), publishService: publishService);

        var conflict = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await managementService.PublishProjectAsync(project.ProjectId, version, "revision"));

        Assert.That(conflict!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DirtyPublishConflict));
        await editor.DidNotReceive().ReloadFromPersistedStateAsync();
        await publishService.Received(1).PublishAsync(project.ProjectId, version, "revision",
            Arg.Any<CancellationToken>(), Arg.Any<Func<Task>>());
    }

    [Test]
    public async Task DataModelWriteReportsDeferredOpenEditorActivationWithoutRunningReload()
    {
        var project = CreateProject("deferred-model-project");
        var editor = CreateEditor(project, hasUnsavedChanges: false);
        editor.HasUnsavedDataModelChangesAsync().Returns(Task.FromResult(false));
        editor.RefreshDataModelAfterPersistedWriteAsync().Returns(Task.FromResult(
            "Committed model activation is deferred; reopen the project version."));
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => new[] { editor });
        var projectDataManager = Substitute.For<IProjectDataManager>();
        projectDataManager.GetProjectById(project.ProjectId).Returns(project);
        var catalog = new AutomationProjectCatalog(projectDataManager);
        var platformProvider = Substitute.For<IPlatformProvider>();
        platformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        var dataModelService = Substitute.For<IAutomationProjectDataModelService>();
        var writeResult = new AutomationProjectDataModelWriteResult(project.ProjectId,
            project.LatestActiveVersion.Version.ToString(), "committed-revision", new[] { "Row.cs" },
            new AutomationProjectDataModelImpact(Array.Empty<string>(), Array.Empty<string>(),
                Array.Empty<string>(), Array.Empty<string>()));
        dataModelService.AddFilesAsync(project.ProjectId, project.LatestActiveVersion.Version, "revision",
            Arg.Any<IReadOnlyList<AutomationProjectDataModelFile>>(), false, Arg.Any<CancellationToken>(), Arg.Any<Func<Task>>())
            .Returns(async call =>
            {
                await call.Arg<Func<Task>>()();
                return writeResult;
            });
        var managementService = new DesignerAutomationProjectManagementService(catalog, registry,
            Substitute.For<IAutomationProjectCreationService>(), Substitute.For<IHome>(), platformProvider,
            new AutomationProjectWriteCoordinator(), Substitute.For<IAutomationProjectReferenceService>(),
            Substitute.For<IAutomationProjectFixtureService>(), dataModelService: dataModelService);

        var result = await managementService.AddDataModelFilesAsync(project.ProjectId,
            project.LatestActiveVersion.Version, "revision",
            new[] { new AutomationProjectDataModelFile("Row.cs", "namespace Example {}") });

        Assert.That(result.Revision, Is.EqualTo("committed-revision"));
        Assert.That(result.Warning, Does.Contain("reopen the project version"));
        await editor.DidNotReceive().ReloadFromPersistedStateAsync();
        await editor.DidNotReceive().SaveProjectAsync();
    }

    [Test]
    public async Task ClosedDataSourceWriteLeavesAnotherDirtyEditorUntouched()
    {
        var project = CreateProject("closed-data-source-project");
        var unrelatedProject = CreateProject("dirty-unrelated-project");
        var dirtyEditor = CreateEditor(unrelatedProject, hasUnsavedChanges: true);
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => new[] { dirtyEditor });
        var projectDataManager = Substitute.For<IProjectDataManager>();
        projectDataManager.GetProjectById(project.ProjectId).Returns(project);
        projectDataManager.GetProjectVersionRevision(project.ProjectId, project.LatestActiveVersion).Returns("revision");
        var dataSourceService = Substitute.For<IAutomationProjectDataSourceService>();
        var created = new AutomationProjectDataSourceDetail(project.ProjectId, "1.0.0.0", "next-revision",
            "source-1", "Orders", "Group-1", DataSource.CsvFile, "Example.OrderRow", "TestData/source-1.csx",
            "return Enumerable.Empty<Example.OrderRow>();", "orders.csv", "Id\n42", true, ',', false);
        dataSourceService.CreateDataSourceAsync(project.ProjectId, project.LatestActiveVersion.Version, "revision",
            Arg.Any<AutomationProjectDataSourceCreateRequest>(), Arg.Any<CancellationToken>()).Returns(created);
        dataSourceService.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version,
            Arg.Any<CancellationToken>()).Returns(Task.FromResult(new ProjectReferences()));
        var platformProvider = Substitute.For<IPlatformProvider>();
        platformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        var service = new DesignerAutomationProjectManagementService(new AutomationProjectCatalog(projectDataManager),
            registry, Substitute.For<IAutomationProjectCreationService>(), Substitute.For<IHome>(), platformProvider,
            new AutomationProjectWriteCoordinator(), Substitute.For<IAutomationProjectReferenceService>(),
            Substitute.For<IAutomationProjectFixtureService>(), dataSourceService: dataSourceService);

        var result = await service.CreateDataSourceAsync(project.ProjectId, project.LatestActiveVersion.Version,
            "revision", new AutomationProjectDataSourceCreateRequest("Orders", DataSource.CsvFile, "Example.OrderRow"));

        Assert.That(result.DataSourceId, Is.EqualTo("source-1"));
        Assert.That(dirtyEditor.HasUnsavedChanges, Is.True);
        await dirtyEditor.DidNotReceive().SaveProjectAsync();
        await dirtyEditor.DidNotReceive().ReloadFromPersistedStateAsync();
        Assert.That(registry.Find(unrelatedProject.ProjectId, unrelatedProject.LatestActiveVersion.Version), Is.SameAs(dirtyEditor));
    }

    [Test]
    public async Task StandardProjectCreationPersistsAReadableInitialVersion()
    {
        var inventoryRoot = Path.Combine(Path.GetTempPath(), "Pixel.Automation.ProjectCreate.Tests", Guid.NewGuid().ToString("N"));
        var automationDirectory = Path.Combine(inventoryRoot, "Automations");
        Directory.CreateDirectory(automationDirectory);
        try
        {
            var settings = new ApplicationSettings { AutomationDirectory = automationDirectory, IsOfflineMode = true };
            var fileSystem = new ApplicationFileSystem(settings);
            var serializer = new JsonSerializer();
            var dataManager = new ProjectDataManager(serializer,
                Substitute.For<IAutomationsRepositoryClient>(),
                Substitute.For<IReferencesRepositoryClient>(),
                Substitute.For<IProjectFilesRepositoryClient>(), fileSystem, settings);
            var catalog = new AutomationProjectCatalog(dataManager);
            var codeGenerator = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.ICodeGenerator>();
            var classGenerator = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.IClassGenerator>();
            classGenerator.GetGeneratedCode().Returns("namespace Pixel.Automation.Persisted.Project { public class ProcessDataModel { } }");
            codeGenerator.CreateClassGenerator(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IEnumerable<string>>()).Returns(classGenerator);
            var creationService = new AutomationProjectCreationService(catalog, serializer, dataManager, fileSystem, codeGenerator,
                new ReferenceManagerFactory(settings, Substitute.For<IReferencesRepositoryClient>()), settings);
            var createdProject = await creationService.CreateProjectAsync("Persisted Project");
            var reopenedCatalog = new AutomationProjectCatalog(new ProjectDataManager(serializer,
                Substitute.For<IAutomationsRepositoryClient>(), Substitute.For<IReferencesRepositoryClient>(),
                Substitute.For<IProjectFilesRepositoryClient>(), fileSystem, settings));
            var reopenedVersion = reopenedCatalog.GetProjectVersion(createdProject.ProjectId, new Version(1, 0, 0, 0));

            Assert.That(reopenedVersion.Project.Name, Is.EqualTo("Persisted Project"));
            Assert.That(reopenedVersion.RequestedVersion.Version, Is.EqualTo("1.0.0.0"));
            Assert.That(reopenedVersion.Revision, Is.Not.Empty);
        }
        finally
        {
            if (Directory.Exists(inventoryRoot))
            {
                Directory.Delete(inventoryRoot, recursive: true);
            }
        }
    }

    [Test]
    public async Task SaveFlushesTheExactOpenVersionAndReturnsItsNewRevision()
    {
        var project = CreateProject("save-project");
        var editor = CreateEditor(project, hasUnsavedChanges: true);
        var (service, projectDataManager, _, _, _, _) = CreateService(project, new[] { editor }, "before-save", "after-save");

        var saved = await service.SaveProjectAsync(project.ProjectId, project.LatestActiveVersion.Version, "before-save");

        Assert.That(saved.Revision, Is.EqualTo("after-save"));
        await editor.Received(1).SaveProjectAsync();
        await editor.DidNotReceive().ReloadFromPersistedStateAsync();
        projectDataManager.Received(2).GetProjectVersionRevision(project.ProjectId, Arg.Any<VersionInfo>());
    }

    [Test]
    public async Task SaveDispatchesToUiAfterSuspendedScaffoldRecoveryCompletes()
    {
        var project = CreateProject("suspended-recovery-project");
        var projectDataManager = Substitute.For<IProjectDataManager>();
        projectDataManager.GetProjectById(project.ProjectId).Returns(project);
        projectDataManager.GetProjectVersionRevision(project.ProjectId, Arg.Any<VersionInfo>()).Returns("revision");
        var catalog = new AutomationProjectCatalog(projectDataManager);
        var editor = CreateEditor(project, hasUnsavedChanges: false);
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => new[] { editor });
        var creationService = Substitute.For<IAutomationProjectCreationService>();
        var recoveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRecovery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        creationService.RecoverInitialScaffoldAsync(project.ProjectId, project.LatestActiveVersion.Version,
            Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            recoveryStarted.SetResult();
            await releaseRecovery.Task;
            return true;
        });
        var isOnUiDispatcher = false;
        var platformProvider = Substitute.For<IPlatformProvider>();
        platformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call =>
        {
            isOnUiDispatcher = true;
            var dispatchedTask = call.Arg<Func<Task>>()();
            if (!dispatchedTask.IsCompleted) isOnUiDispatcher = false;
            else isOnUiDispatcher = false;
            return dispatchedTask;
        });
        editor.SaveProjectAsync().Returns(_ =>
        {
            Assert.That(isOnUiDispatcher, Is.True, "Editor save must start inside the UI dispatcher callback.");
            return Task.CompletedTask;
        });
        var home = Substitute.For<IHome>();
        var service = new DesignerAutomationProjectManagementService(catalog, registry, creationService, home,
            platformProvider, new AutomationProjectWriteCoordinator(), Substitute.For<IAutomationProjectReferenceService>(),
            Substitute.For<IAutomationProjectFixtureService>());

        var save = service.SaveProjectAsync(project.ProjectId, project.LatestActiveVersion.Version, "revision");
        await recoveryStarted.Task;
        Assert.That(save.IsCompleted, Is.False, "The version operation must remain coordinated while recovery is pending.");
        releaseRecovery.SetResult();
        await save;

        await editor.Received(1).SaveProjectAsync();
        await platformProvider.Received(1).OnUIThreadAsync(Arg.Any<Func<Task>>());
    }

    [Test]
    public async Task ReloadRejectsDirtyTargetAndStaleRevision()
    {
        var project = CreateProject("reload-project");
        var editor = CreateEditor(project, hasUnsavedChanges: true);
        var (service, _, _, _, _, _) = CreateService(project, new[] { editor }, "current-revision");

        var dirtyReload = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await service.ReloadProjectAsync(project.ProjectId, project.LatestActiveVersion.Version, "current-revision"));
        Assert.That(dirtyReload!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DirtyReloadConflict));
        await editor.DidNotReceive().ReloadFromPersistedStateAsync();

        var staleReload = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await service.ReloadProjectAsync(project.ProjectId, project.LatestActiveVersion.Version, "old-revision"));
        Assert.That(staleReload!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));
    }

    [Test]
    public async Task SaveReturnsPersistenceFailureToTheCaller()
    {
        var project = CreateProject("failing-save-project");
        var editor = CreateEditor(project, hasUnsavedChanges: true);
        editor.SaveProjectAsync().Returns<Task>(_ => throw new IOException("Fixture persistence failed."));
        var (service, _, _, _, _, _) = CreateService(project, new[] { editor }, "current-revision");

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await service.SaveProjectAsync(project.ProjectId, project.LatestActiveVersion.Version, "current-revision"));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PersistenceFailure));
        Assert.That(failure.Message, Does.Contain("Fixture persistence failed."));
    }

    [Test]
    public async Task ClosedProjectOperationsLeaveOtherOpenProjectWithPendingEditsUntouched()
    {
        var closedProject = CreateProject("closed-project");
        var otherProject = CreateProject("other-project");
        var otherEditor = CreateEditor(otherProject, hasUnsavedChanges: true);
        var (service, projectDataManager, _, registry, creationService, _) = CreateService(closedProject, new[] { otherEditor }, "closed-revision", "closed-revision");

        var saved = await service.SaveProjectAsync(closedProject.ProjectId,
            closedProject.LatestActiveVersion.Version, "closed-revision");
        var reloaded = await service.ReloadProjectAsync(closedProject.ProjectId,
            closedProject.LatestActiveVersion.Version, "closed-revision");

        Assert.That(saved.Revision, Is.EqualTo("closed-revision"));
        Assert.That(reloaded.Revision, Is.EqualTo("closed-revision"));
        await creationService.Received(1).RecoverInitialScaffoldAsync(closedProject.ProjectId,
            closedProject.LatestActiveVersion.Version);
        Assert.That(registry.Find(otherProject.ProjectId, otherProject.LatestActiveVersion.Version), Is.SameAs(otherEditor));
        await otherEditor.DidNotReceive().SaveProjectAsync();
        await otherEditor.DidNotReceive().ReloadFromPersistedStateAsync();
    }

    [Test]
    public async Task WriteCoordinatorSerializesMutationsForTheSameVersion()
    {
        var coordinator = new AutomationProjectWriteCoordinator();
        var version = new Version(1, 0, 0, 0);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = false;
        var firstWrite = coordinator.ExecuteAsync("project", version, async () =>
        {
            firstEntered.SetResult();
            await releaseFirst.Task;
        });
        await firstEntered.Task;
        var secondWrite = coordinator.ExecuteAsync("project", version, () =>
        {
            secondEntered = true;
            return Task.CompletedTask;
        });

        Assert.That(secondEntered, Is.False);
        releaseFirst.SetResult();
        await Task.WhenAll(firstWrite, secondWrite);
        Assert.That(secondEntered, Is.True);
    }

    [Test]
    public async Task UiAndMcpCreationSerializeSameNameThroughTheSharedCreationService()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-project-shared-create-" + Guid.NewGuid().ToString("N"));
        var automationDirectory = Path.Combine(root, "Automations");
        Directory.CreateDirectory(automationDirectory);
        try
        {
            var settings = new ApplicationSettings { AutomationDirectory = automationDirectory, IsOfflineMode = true };
            var fileSystem = new ApplicationFileSystem(settings);
            var serializer = new JsonSerializer();
            var persistence = new ProjectDataManager(serializer, Substitute.For<IAutomationsRepositoryClient>(),
                Substitute.For<IReferencesRepositoryClient>(), Substitute.For<IProjectFilesRepositoryClient>(), fileSystem, settings);
            var catalog = new AutomationProjectCatalog(persistence);
            var codeGenerator = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.ICodeGenerator>();
            var generatedClass = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.IClassGenerator>();
            generatedClass.GetGeneratedCode().Returns("public class ProcessDataModel { }");
            codeGenerator.CreateClassGenerator(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IEnumerable<string>>()).Returns(generatedClass);
            var creation = new AutomationProjectCreationService(catalog, serializer, persistence, fileSystem, codeGenerator,
                new ReferenceManagerFactory(settings, Substitute.For<IReferencesRepositoryClient>()), settings);
            var home = Substitute.For<IHome>();
            var platform = Substitute.For<IPlatformProvider>();
            platform.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
            var registry = new DesignerAutomationProjectSessionRegistry();
            registry.Attach(() => Array.Empty<IAutomationEditor>());
            var management = new DesignerAutomationProjectManagementService(catalog, registry, creation, home, platform,
                new AutomationProjectWriteCoordinator(), Substitute.For<IAutomationProjectReferenceService>(),
                Substitute.For<IAutomationProjectFixtureService>());

            var dialog = new NewProjectViewModel(creation);
            dialog.Name = "Shared Project";
            var uiCreation = dialog.CreateNewProject();
            var mcpCreation = management.CreateProjectAsync("Shared Project");
            await uiCreation;
            var mcpOutcome = await CaptureAsync(mcpCreation);

            Assert.That(mcpOutcome.Error == null || mcpOutcome.Error is AutomationProjectManagementException, Is.True);
            Assert.That(catalog.ListProjects().Count(project => project.Name == "Shared Project"), Is.EqualTo(1));
            Assert.That(home.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IHome.AddCreatedProjectAsync)),
                Is.LessThanOrEqualTo(1));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task UiAndMcpSavesShareTheSameVersionCoordinator()
    {
        var project = CreateProject("shared-write-project");
        var editor = CreateEditor(project, hasUnsavedChanges: false);
        var (service, _, _, _, _, sharedCoordinator) = CreateService(project, new[] { editor }, "revision", "revision", "revision");
        var uiWriteEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseUiWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saveCount = 0;
        editor.SaveProjectAsync().Returns(async _ =>
        {
            if (Interlocked.Increment(ref saveCount) == 1)
            {
                uiWriteEntered.SetResult();
                await releaseUiWrite.Task;
            }
        });
        var uiSave = sharedCoordinator.ExecuteAsync(project.ProjectId, project.LatestActiveVersion.Version,
            () => editor.SaveProjectAsync());
        await uiWriteEntered.Task;
        var mcpSave = service.SaveProjectAsync(project.ProjectId, project.LatestActiveVersion.Version, "revision");
        await Task.Yield();
        Assert.That(saveCount, Is.EqualTo(1), "MCP must wait while the UI owns the shared version lock.");

        releaseUiWrite.SetResult();
        await Task.WhenAll(uiSave, mcpSave);
        Assert.That(saveCount, Is.EqualTo(2));
    }

    [Test]
    public async Task PartialReferenceUpdateRetainsOmittedCollectionsAndClosedWriteLeavesOtherDirtyEditorAlone()
    {
        var project = CreateProject("reference-update-project");
        var unrelatedProject = CreateProject("dirty-reference-project");
        var unrelatedEditor = CreateEditor(unrelatedProject, hasUnsavedChanges: true);
        var references = CreateReferences();
        var (service, projectDataManager, referenceManager, _, registry) =
            CreateReferenceService(project, references, "references-revision", new[] { unrelatedEditor });
        var current = await service.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version);

        var updated = await service.UpdateProjectReferencesAsync(project.ProjectId,
            project.LatestActiveVersion.Version, current.Revision,
            new EditorReferencesUpdate(ScriptImports: Array.Empty<string>()));

        Assert.That(updated.Revision, Is.EqualTo(current.Revision));
        await referenceManager.Received(1).SetEditorReferencesAsync(Arg.Is<EditorReferences>(editorReferences =>
            editorReferences.CommonEditorReferences.SequenceEqual(new[] { "common.dll" }) &&
            editorReferences.CodeEditorReferences.SequenceEqual(new[] { "model.dll" }) &&
            editorReferences.ScriptImports.Count == 0 &&
            editorReferences.WhiteListedReferences.SequenceEqual(new[] { "allowed" })));
        referenceManager.Received(1).SetProjectReferences(Arg.Is<ProjectReferences>(updatedReferences =>
            updatedReferences.Fixtures.SequenceEqual(new[] { "fixture-1" }) &&
            updatedReferences.TestDataSources["Group-1"].Collection.SequenceEqual(new[] { "source-1" }) &&
            updatedReferences.PrefabReferences.Single().PrefabId == "prefab-1" &&
            updatedReferences.ControlReferences.Count == 1 &&
            updatedReferences.ControlReferences.Any(reference => reference.ControlId == "other-control")));
        Assert.That(registry.Find(unrelatedProject.ProjectId, unrelatedProject.LatestActiveVersion.Version),
            Is.SameAs(unrelatedEditor));
        await unrelatedEditor.DidNotReceive().SaveProjectAsync();
        await unrelatedEditor.DidNotReceive().RefreshReferencesAsync();
        await projectDataManager.Received(3).ReadProjectReferencesAsync(project, project.LatestActiveVersion);
    }

    [Test]
    public async Task ExplicitlyEmptyReferenceCollectionClearsItAndStaleRevisionWritesNothing()
    {
        var project = CreateProject("reference-clear-project");
        var (service, _, referenceManager, _, _) = CreateReferenceService(project, CreateReferences(), "current");
        var current = await service.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version);
        await service.UpdateProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version, current.Revision,
            new EditorReferencesUpdate(CodeEditorReferences: Array.Empty<string>()));
        await referenceManager.Received(1).SetEditorReferencesAsync(Arg.Is<EditorReferences>(references =>
            references.CodeEditorReferences.Count == 0 && references.CommonEditorReferences.Contains("common.dll")));

        var stale = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await service.UpdateProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version, "old",
                new EditorReferencesUpdate(CommonEditorReferences: Array.Empty<string>())));
        Assert.That(stale!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));
        await referenceManager.Received(1).SetEditorReferencesAsync(Arg.Any<EditorReferences>());
    }

    [Test]
    public async Task ReferenceUpdateRejectsPublishedVersionBeforeWriting()
    {
        var project = CreateProject("published-reference-project");
        var version = project.LatestActiveVersion.Version;
        var (service, _, referenceManager, _, _) = CreateReferenceService(project, CreateReferences(), "published-revision");
        project.AvailableVersions.Single().IsActive = false;

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await service.UpdateProjectReferencesAsync(project.ProjectId, version,
                "published-revision", new EditorReferencesUpdate(ScriptImports: Array.Empty<string>())));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishedVersionNotEditable));
        await referenceManager.DidNotReceive().SetEditorReferencesAsync(Arg.Any<EditorReferences>());
    }

    [Test]
    public async Task ReferenceUpdateRefreshesOnlyTheExactOpenProjectVersion()
    {
        var project = CreateProject("open-reference-project");
        var unrelatedProject = CreateProject("other-open-reference-project");
        var targetEditor = CreateEditor(project, hasUnsavedChanges: false);
        var unrelatedEditor = CreateEditor(unrelatedProject, hasUnsavedChanges: true);
        var (service, _, _, _, _) = CreateReferenceService(project, CreateReferences(), "open-reference-revision",
            new[] { targetEditor, unrelatedEditor });
        var current = await service.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version);

        await service.UpdateProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version,
            current.Revision, new EditorReferencesUpdate(CodeEditorReferences: new[] { "updated-model.dll" }));

        await targetEditor.Received(1).RefreshReferencesAsync();
        await unrelatedEditor.DidNotReceive().RefreshReferencesAsync();
        await unrelatedEditor.DidNotReceive().SaveProjectAsync();
    }

    [Test]
    public async Task PersistedReferenceUpdateReturnsWarningInsteadOfRefreshingDirtyOpenEditor()
    {
        var project = CreateProject("dirty-reference-refresh-project");
        var editor = CreateEditor(project, hasUnsavedChanges: true);
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => new[] { editor });
        var platform = Substitute.For<IPlatformProvider>();
        platform.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        var referenceService = Substitute.For<IAutomationProjectReferenceService>();
        referenceService.UpdateEditorReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version, "revision",
            Arg.Any<EditorReferencesUpdate>(), Arg.Any<CancellationToken>()).Returns(new AutomationProjectReferencesDetail(
                project.ProjectId, "1.0.0.0", "committed-revision", Array.Empty<string>(), new[] { "new.dll" },
                Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()));
        var service = new DesignerAutomationProjectManagementService(new AutomationProjectCatalog(
            Substitute.For<IProjectDataManager>()), registry, Substitute.For<IAutomationProjectCreationService>(),
            Substitute.For<IHome>(), platform, new AutomationProjectWriteCoordinator(), referenceService,
            Substitute.For<IAutomationProjectFixtureService>());

        var result = await service.UpdateProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version,
            "revision", new EditorReferencesUpdate(CodeEditorReferences: new[] { "new.dll" }));

        Assert.That(result.Revision, Is.EqualTo("committed-revision"));
        Assert.That(result.Warning, Does.Contain("saved").And.Contain("unsaved edits"));
        await referenceService.Received(1).UpdateEditorReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version,
            "revision", Arg.Any<EditorReferencesUpdate>(), Arg.Any<CancellationToken>());
        await editor.DidNotReceive().RefreshReferencesAsync();
        await editor.DidNotReceive().SaveProjectAsync();
    }

    [Test]
    public async Task ClosedReferenceUpdateIsPersistedForFutureDraftCompilationInputs()
    {
        var settings = new ApplicationSettings { AutomationDirectory = referenceAutomationDirectory, IsOfflineMode = true };
        var fileSystem = new ApplicationFileSystem(settings);
        var serializer = new JsonSerializer();
        var projectDataManager = new ProjectDataManager(serializer, Substitute.For<IAutomationsRepositoryClient>(),
            Substitute.For<IReferencesRepositoryClient>(), Substitute.For<IProjectFilesRepositoryClient>(), fileSystem, settings);
        var project = CreateProject("persisted-reference-project");
        Directory.CreateDirectory(fileSystem.GetAutomationProjectDirectory(project));
        serializer.Serialize(fileSystem.GetAutomationProjectFile(project), project);
        var projectFileSystem = new ProjectFileSystem(serializer, settings);
        projectFileSystem.Initialize(project, project.LatestActiveVersion);
        var originalReferences = CreateReferences();
        serializer.Serialize(projectFileSystem.ReferencesFile, originalReferences);
        var catalog = new AutomationProjectCatalog(projectDataManager);
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => Array.Empty<IAutomationEditor>());
        var platformProvider = Substitute.For<IPlatformProvider>();
        platformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        var coordinator = new AutomationProjectWriteCoordinator();
        var referenceService = new AutomationProjectReferenceService(catalog, projectDataManager,
            new ReferenceManagerFactory(settings, Substitute.For<IReferencesRepositoryClient>()),
            Substitute.For<IAutomationControlVersionCatalog>(), coordinator, serializer, settings);
        var service = new DesignerAutomationProjectManagementService(catalog, registry,
            Substitute.For<IAutomationProjectCreationService>(), Substitute.For<IHome>(), platformProvider,
            coordinator, referenceService, Substitute.For<IAutomationProjectFixtureService>());
        var initialRevision = (await service.GetProjectReferencesAsync(project.ProjectId,
            project.LatestActiveVersion.Version)).Revision;

        var updated = await service.UpdateProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version,
            initialRevision, new EditorReferencesUpdate(CodeEditorReferences: new[] { "./References/CompilerInput.dll" }));
        var persistedReferences = await projectDataManager.ReadProjectReferencesAsync(project, project.LatestActiveVersion);

        Assert.That(updated.Revision, Is.Not.EqualTo(initialRevision));
        Assert.That(persistedReferences.EditorReferences.CodeEditorReferences,
            Is.EqualTo(new[] { "./References/CompilerInput.dll" }));
        Assert.That(persistedReferences.EditorReferences.CommonEditorReferences, Is.EqualTo(new[] { "common.dll" }));
    }

    [Test]
    public async Task ControlReferenceVersionUpdateValidatesAndPreservesOtherReferenceMembership()
    {
        var project = CreateProject("control-reference-project");
        var references = CreateReferences();
        references.ControlReferences.Add(new ControlReference("application-1", "target-control", new Version(1, 0)));
        var (service, _, referenceManager, applicationDataManager, _) = CreateReferenceService(project, references, "control-revision");
        var appDetails = Substitute.For<Pixel.Automation.Core.Interfaces.IApplication>();
        applicationDataManager.GetSavedApplication("application-1").Returns(new ApplicationDescription(appDetails));
        applicationDataManager.GetAllVersionsOfControl("application-1", "target-control").Returns(new[]
        {
            new ControlDescription { ApplicationId = "application-1", ControlId = "target-control", Version = new Version(1, 0) },
            new ControlDescription { ApplicationId = "application-1", ControlId = "target-control", Version = new Version(2, 0) }
        });
        var current = await service.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version);

        var updated = await service.SetControlReferenceVersionAsync(project.ProjectId, project.LatestActiveVersion.Version,
            current.Revision, "application-1", "target-control", new Version(2, 0));

        Assert.That(updated.Revision, Is.EqualTo(current.Revision));
        await referenceManager.Received(1).UpdateControlReferenceAsync(Arg.Is<ControlReference>(reference =>
            reference.ApplicationId == "application-1" && reference.ControlId == "target-control" &&
            reference.Version == new Version(2, 0)));
        referenceManager.Received(1).SetProjectReferences(Arg.Is<ProjectReferences>(savedReferences =>
            savedReferences.ControlReferences.Count == 2 &&
            savedReferences.ControlReferences.Single(reference => reference.ControlId == "other-control").Version == new Version(2, 0) &&
            savedReferences.Fixtures.Contains("fixture-1") && savedReferences.PrefabReferences.Single().PrefabId == "prefab-1"));

        var invalid = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await service.SetControlReferenceVersionAsync(project.ProjectId, project.LatestActiveVersion.Version,
                updated.Revision, "application-1", "target-control", new Version(9, 9)));
        Assert.That(invalid!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownControlVersion));

        var unknownApplication = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await service.SetControlReferenceVersionAsync(project.ProjectId, project.LatestActiveVersion.Version,
                updated.Revision, "missing-application", "target-control", new Version(2, 0)));
        Assert.That(unknownApplication!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownApplication));

        applicationDataManager.GetAllVersionsOfControl("application-1", "missing-control")
            .Returns(Array.Empty<ControlDescription>());
        var unknownControl = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await service.SetControlReferenceVersionAsync(project.ProjectId, project.LatestActiveVersion.Version,
                updated.Revision, "application-1", "missing-control", new Version(2, 0)));
        Assert.That(unknownControl!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownControl));
        await referenceManager.Received(1).UpdateControlReferenceAsync(Arg.Any<ControlReference>());
    }

    [Test]
    public async Task OnlineReferenceSnapshotChangeRejectsThePreviouslyReadRevision()
    {
        var inventory = Path.Combine(Path.GetTempPath(), "Pixel.Online.Reference.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(inventory);
        try
        {
            var settings = new ApplicationSettings { AutomationDirectory = inventory, IsOfflineMode = false };
            var fileSystem = new ApplicationFileSystem(settings);
            var serializer = new JsonSerializer();
            var project = CreateProject("online-reference-conflict-project");
            Directory.CreateDirectory(fileSystem.GetAutomationProjectDirectory(project));
            serializer.Serialize(fileSystem.GetAutomationProjectFile(project), project);
            var projectFileSystem = new ProjectFileSystem(serializer, settings);
            projectFileSystem.Initialize(project, project.LatestActiveVersion);
            serializer.Serialize(projectFileSystem.ReferencesFile, CreateReferences());

            var remoteSnapshot = CreateReferences();
            var referencesRepository = Substitute.For<IReferencesRepositoryClient>();
            referencesRepository.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.ToString())
                .Returns(_ => Task.FromResult(remoteSnapshot));
            var projectDataManager = new ProjectDataManager(serializer, Substitute.For<IAutomationsRepositoryClient>(),
                referencesRepository, Substitute.For<IProjectFilesRepositoryClient>(), fileSystem, settings);
            var catalog = new AutomationProjectCatalog(projectDataManager);
            var coordinator = new AutomationProjectWriteCoordinator();
            var referenceService = new AutomationProjectReferenceService(catalog, projectDataManager,
                new ReferenceManagerFactory(settings, referencesRepository), Substitute.For<IAutomationControlVersionCatalog>(),
                coordinator, serializer, settings);
            var previouslyRead = await referenceService.GetReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version);
            var unchangedLocalRevision = projectDataManager.GetProjectVersionRevision(project.ProjectId, project.LatestActiveVersion);
            remoteSnapshot = CreateReferences();
            remoteSnapshot.EditorReferences.ScriptImports = new List<string> { "Changed.Remotely" };

            var conflict = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await referenceService.UpdateEditorReferencesAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    previouslyRead.Revision, new EditorReferencesUpdate(CodeEditorReferences: Array.Empty<string>())));

            Assert.That(projectDataManager.GetProjectVersionRevision(project.ProjectId, project.LatestActiveVersion),
                Is.EqualTo(unchangedLocalRevision));
            Assert.That(conflict!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));
            await referencesRepository.DidNotReceive().SetEditorReferencesAsync(Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<EditorReferences>());
        }
        finally
        {
            if (Directory.Exists(inventory)) Directory.Delete(inventory, recursive: true);
        }
    }

    [Test]
    public async Task CodeReferenceChangesAreDeferredBeforeTheLiveWorkspaceIsTouched()
    {
        var codeEditorFactory = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.ICodeEditorFactory>();
        var scriptEditorFactory = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.IScriptEditorFactory>();
        var scriptEngineFactory = Substitute.For<Pixel.Automation.Core.IScriptEngineFactory>();
        var projectManager = CreateConcreteProjectManager(codeEditorFactory, scriptEditorFactory, scriptEngineFactory);
        var existing = new EditorReferences { CodeEditorReferences = new List<string> { "old-model.dll" } };
        var candidate = (EditorReferences)existing.Clone();
        candidate.CodeEditorReferences = new List<string> { "new-model.dll" };

        var refreshed = await projectManager.RefreshEditorReferencesAsync(
            new ProjectReferences { EditorReferences = candidate }, existing);

        Assert.That(refreshed, Is.False);
        codeEditorFactory.DidNotReceive().RemoveProject(Arg.Any<string>());
        codeEditorFactory.DidNotReceive().RemoveAssemblyReferences(Arg.Any<string[]>());
        scriptEditorFactory.DidNotReceive().RemoveAssemblyReferences(Arg.Any<string[]>());
        scriptEngineFactory.DidNotReceive().RemoveReferences(Arg.Any<string[]>());
    }

    [Test]
    public async Task InvalidScriptReferenceIsDeferredBeforeAnyLiveWorkspaceMutation()
    {
        var codeEditorFactory = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.ICodeEditorFactory>();
        var scriptEditorFactory = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.IScriptEditorFactory>();
        var scriptEngineFactory = Substitute.For<Pixel.Automation.Core.IScriptEngineFactory>();
        var projectManager = CreateConcreteProjectManager(codeEditorFactory, scriptEditorFactory, scriptEngineFactory);
        var existing = new EditorReferences();
        var candidate = (EditorReferences)existing.Clone();
        candidate.ScriptEditorReferences = new List<string> { "missing-candidate-reference.dll" };

        var refreshed = await projectManager.RefreshEditorReferencesAsync(
            new ProjectReferences { EditorReferences = candidate }, existing);

        Assert.That(refreshed, Is.False);
        scriptEditorFactory.DidNotReceive().RemoveAssemblyReferences(Arg.Any<string[]>());
        scriptEditorFactory.DidNotReceive().AddAssemblyReferences(Arg.Any<string[]>());
        scriptEngineFactory.DidNotReceive().ReplaceWhiteListedReferences(Arg.Any<IEnumerable<string>>());
        codeEditorFactory.DidNotReceive().RemoveProject(Arg.Any<string>());
    }

    [Test]
    public async Task ClearingWhitelistReplacesAllSavedProjectEntries()
    {
        var codeEditorFactory = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.ICodeEditorFactory>();
        var scriptEditorFactory = Substitute.For<Pixel.Scripting.Editor.Core.Contracts.IScriptEditorFactory>();
        var scriptEngineFactory = Substitute.For<Pixel.Automation.Core.IScriptEngineFactory>();
        var projectManager = CreateConcreteProjectManager(codeEditorFactory, scriptEditorFactory, scriptEngineFactory);
        var referenceManager = Substitute.For<IReferenceManager>();
        typeof(Pixel.Automation.Designer.ViewModels.AutomationBuilder.ProjectManager)
            .GetField("referenceManager", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(projectManager, referenceManager);
        var previous = new EditorReferences { WhiteListedReferences = new List<string> { "old-project-reference" } };
        var updated = (EditorReferences)previous.Clone();
        updated.WhiteListedReferences = new List<string>();
        var projectReferences = new ProjectReferences { EditorReferences = updated };

        var refreshed = await projectManager.RefreshEditorReferencesAsync(projectReferences, previous);

        Assert.That(refreshed, Is.True);
        scriptEngineFactory.Received(1).ReplaceWhiteListedReferences(Arg.Is<IEnumerable<string>>(entries => !entries.Any()));
        referenceManager.Received(1).SetProjectReferences(projectReferences);
        codeEditorFactory.DidNotReceive().RemoveProject(Arg.Any<string>());
    }

    private static ProjectReferences CreateReferences()
    {
        var references = new ProjectReferences
        {
            EditorReferences = new EditorReferences
            {
                CommonEditorReferences = new List<string> { "common.dll" },
                CodeEditorReferences = new List<string> { "model.dll" },
                ScriptEditorReferences = new List<string> { "script-editor.dll" },
                ScriptEngineReferences = new List<string> { "script-engine.dll" },
                ScriptImports = new List<string> { "System" },
                WhiteListedReferences = new List<string> { "allowed" }
            },
            Fixtures = new List<string> { "fixture-1" }
        };
        references.TestDataSources.Add(new KeyCollectionPair<string>("Group-1") { Collection = { "source-1" } });
        references.PrefabReferences.Add(new PrefabReference("prefab-app", "prefab-1", new VersionInfo(new Version(1, 0))));
        references.ControlReferences.Add(new ControlReference("application-2", "other-control", new Version(2, 0)));
        return references;
    }

    private static AutomationProjectManager CreateConcreteProjectManager(
        Pixel.Scripting.Editor.Core.Contracts.ICodeEditorFactory codeEditorFactory,
        Pixel.Scripting.Editor.Core.Contracts.IScriptEditorFactory scriptEditorFactory,
        Pixel.Automation.Core.IScriptEngineFactory scriptEngineFactory) => new(
        Substitute.For<Pixel.Automation.Core.Interfaces.ISerializer>(), Substitute.For<IEntityManager>(),
        Substitute.For<Pixel.Automation.Core.Interfaces.IProjectFileSystem>(), Substitute.For<Pixel.Automation.Core.Interfaces.ITypeProvider>(),
        Substitute.For<Pixel.Automation.Editor.Core.Interfaces.IArgumentTypeProvider>(), codeEditorFactory, scriptEditorFactory,
        scriptEngineFactory, Substitute.For<Pixel.Scripting.Editor.Core.Contracts.ICodeGenerator>(),
        Substitute.For<IApplicationDataManager>(), Substitute.For<IReferenceManagerFactory>(),
        Substitute.For<IProjectDataManager>(), Substitute.For<IPrefabDataManager>(), Substitute.For<IProjectAssetsDataManager>());

    private (DesignerAutomationProjectManagementService Service, IProjectDataManager ProjectDataManager,
        IReferenceManager ReferenceManager, IApplicationDataManager ApplicationDataManager,
        DesignerAutomationProjectSessionRegistry Registry) CreateReferenceService(AutomationProject project,
        ProjectReferences references, string revision, IAutomationEditor[]? editors = null)
    {
        var projectDataManager = Substitute.For<IProjectDataManager>();
        projectDataManager.GetProjectById(project.ProjectId).Returns(project);
        projectDataManager.GetProjectVersionRevision(project.ProjectId, Arg.Any<VersionInfo>()).Returns(revision);
        projectDataManager.ReadProjectReferencesAsync(project, project.LatestActiveVersion).Returns(references);
        var catalog = new AutomationProjectCatalog(projectDataManager);
        var referenceManager = Substitute.For<IReferenceManager>();
        var referenceManagerFactory = Substitute.For<IReferenceManagerFactory>();
        referenceManagerFactory.CreateReferenceManager(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IFileSystem>())
            .Returns(referenceManager);
        var applicationDataManager = Substitute.For<IApplicationDataManager>();
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => editors ?? Array.Empty<IAutomationEditor>());
        var platformProvider = Substitute.For<IPlatformProvider>();
        platformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        var creationService = Substitute.For<IAutomationProjectCreationService>();
        var settings = new ApplicationSettings { AutomationDirectory = referenceAutomationDirectory, IsOfflineMode = true };
        var coordinator = new AutomationProjectWriteCoordinator();
        var referenceService = new AutomationProjectReferenceService(catalog, projectDataManager, referenceManagerFactory,
            CreateControlVersionCatalog(applicationDataManager), coordinator, new JsonSerializer(), settings);
        var service = new DesignerAutomationProjectManagementService(catalog, registry, creationService,
            Substitute.For<IHome>(), platformProvider, coordinator, referenceService,
            Substitute.For<IAutomationProjectFixtureService>());
        return (service, projectDataManager, referenceManager, applicationDataManager, registry);
    }

    private static async Task<(AutomationProjectVersionDetail? Result, Exception? Error)> CaptureAsync(
        Task<AutomationProjectVersionDetail> task)
    {
        try { return (await task, null); }
        catch (Exception exception) { return (null, exception); }
    }

    private (DesignerAutomationProjectManagementService Service, IProjectDataManager ProjectDataManager,
        IHome Home, DesignerAutomationProjectSessionRegistry Registry, IAutomationProjectCreationService CreationService,
        IAutomationProjectWriteCoordinator WriteCoordinator) CreateService(AutomationProject project,
        IAutomationEditor[] editors, params string[] revisions)
    {
        var projectDataManager = Substitute.For<IProjectDataManager>();
        projectDataManager.GetProjectById(project.ProjectId).Returns(project);
        var revisionsQueue = new Queue<string>(revisions);
        var lastRevision = revisions.LastOrDefault();
        projectDataManager.GetProjectVersionRevision(project.ProjectId, Arg.Any<VersionInfo>())
            .Returns(_ => revisionsQueue.Count > 1 ? revisionsQueue.Dequeue() : lastRevision);

        var catalog = new AutomationProjectCatalog(projectDataManager);
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => editors);
        var home = Substitute.For<IHome>();
        var creationService = Substitute.For<IAutomationProjectCreationService>();
        creationService.CreateProjectAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(project);
        creationService.RecoverInitialScaffoldAsync(project.ProjectId, Arg.Any<Version>(), Arg.Any<CancellationToken>()).Returns(false);
        var platformProvider = Substitute.For<IPlatformProvider>();
        platformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>())
            .Returns(call => call.Arg<Func<Task>>()());
        var writeCoordinator = new AutomationProjectWriteCoordinator();
        var service = new DesignerAutomationProjectManagementService(catalog, registry, creationService, home,
            platformProvider, writeCoordinator, Substitute.For<IAutomationProjectReferenceService>(),
            Substitute.For<IAutomationProjectFixtureService>());
        return (service, projectDataManager, home, registry, creationService, writeCoordinator);
    }

    private static IAutomationControlVersionCatalog CreateControlVersionCatalog(IApplicationDataManager applicationDataManager)
    {
        var catalog = Substitute.For<IAutomationControlVersionCatalog>();
        catalog.GetControlVersions(Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
        {
            var applicationId = call.ArgAt<string>(0);
            var controlId = call.ArgAt<string>(1);
            var application = applicationDataManager.GetSavedApplication(applicationId);
            if (application == null || application.IsDeleted) return null;
            try
            {
                var versions = applicationDataManager.GetAllVersionsOfControl(applicationId, controlId)
                    .Where(control => !control.IsDeleted && control.Version != null)
                    .Select(control => control.Version).ToArray();
                return new AutomationControlVersionCatalogEntry(true, versions);
            }
            catch (DirectoryNotFoundException)
            {
                return new AutomationControlVersionCatalogEntry(true, Array.Empty<Version>());
            }
        });
        return catalog;
    }

    private static IAutomationEditor CreateEditor(AutomationProject project, bool hasUnsavedChanges)
    {
        var editor = Substitute.For<IAutomationEditor>();
        editor.CurrentProject.Returns(project);
        editor.CurrentVersion.Returns(project.LatestActiveVersion);
        editor.HasUnsavedChanges.Returns(hasUnsavedChanges);
        editor.SaveProjectAsync().Returns(Task.CompletedTask);
        editor.ReloadFromPersistedStateAsync().Returns(Task.CompletedTask);
        return editor;
    }

    private static AutomationProject CreateProject(string projectId)
    {
        var project = new AutomationProject
        {
            ProjectId = projectId,
            Name = projectId,
            Namespace = $"Pixel.Automation.{projectId}"
        };
        project.AvailableVersions.Add(new VersionInfo(new Version(1, 0, 0, 0)) { IsActive = true });
        return project;
    }
}
