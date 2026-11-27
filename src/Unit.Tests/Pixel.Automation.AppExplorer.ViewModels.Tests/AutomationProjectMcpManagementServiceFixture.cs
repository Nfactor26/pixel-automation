#nullable enable
using Caliburn.Micro;
using NSubstitute;
using NUnit.Framework;
using System.Collections.Generic;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core;
using Pixel.Automation.Designer.ViewModels;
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

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
public sealed class AutomationProjectMcpManagementServiceFixture
{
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
            var creationService = new AutomationProjectCreationService(catalog, serializer, dataManager, fileSystem, codeGenerator);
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
            platformProvider, new AutomationProjectWriteCoordinator());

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
            var creation = new AutomationProjectCreationService(catalog, serializer, persistence, fileSystem, codeGenerator);
            var home = Substitute.For<IHome>();
            var platform = Substitute.For<IPlatformProvider>();
            platform.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
            var registry = new DesignerAutomationProjectSessionRegistry();
            registry.Attach(() => Array.Empty<IAutomationEditor>());
            var management = new DesignerAutomationProjectManagementService(catalog, registry, creation, home, platform,
                new AutomationProjectWriteCoordinator());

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

    private static async Task<(AutomationProjectVersionDetail? Result, Exception? Error)> CaptureAsync(
        Task<AutomationProjectVersionDetail> task)
    {
        try { return (await task, null); }
        catch (Exception exception) { return (null, exception); }
    }

    private static (DesignerAutomationProjectManagementService Service, IProjectDataManager ProjectDataManager,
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
            platformProvider, writeCoordinator);
        return (service, projectDataManager, home, registry, creationService, writeCoordinator);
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
