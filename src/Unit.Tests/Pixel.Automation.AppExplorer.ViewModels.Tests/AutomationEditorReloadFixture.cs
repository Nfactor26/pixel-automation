using Caliburn.Micro;
using GongSolutions.Wpf.DragDrop;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Designer.ViewModels;
using Pixel.Automation.Designer.ViewModels.AutomationBuilder;
using Pixel.Automation.Editor.Core.Interfaces;
using Pixel.Automation.Editor.Core;
using Pixel.Automation.Editor.Core.ViewModels;
using Pixel.Automation.Projects;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
public sealed class AutomationEditorReloadFixture
{
    [Test]
    public async Task ReloadRechecksDirtyStateAfterPersistedReadsFinishAndBeforeClosingEditors()
    {
        var projectManager = Substitute.For<IAutomationProjectManager>();
        var testExplorer = Substitute.For<ITestExplorer>();
        var testDataRepository = Substitute.For<ITestDataRepository>();
        var referencesRead = new TaskCompletionSource<ProjectReferences>(TaskCreationOptions.RunContinuationsAsynchronously);
        var referencesReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var isDirty = false;
        var project = new AutomationProject { ProjectId = "reload-project", Name = "Reload project" };
        var version = new VersionInfo(new Version(1, 0, 0, 0));
        project.AvailableVersions.Add(version);
        var references = new ProjectReferences();
        projectManager.ReadPersistedProjectReferencesAsync().Returns(_ =>
        {
            referencesReadStarted.SetResult();
            return referencesRead.Task;
        });
        projectManager.HasUnsavedProcessChanges.Returns(_ => false);
        testExplorer.HasUnsavedChanges.Returns(_ => isDirty);
        testExplorer.StageReloadFromDiskAsync(Arg.Any<ProjectReferences>()).Returns(
            new TestExplorerReloadSnapshot(Array.Empty<Pixel.Automation.Core.TestData.TestFixture>(),
                Array.Empty<Pixel.Automation.Core.TestData.TestCase>(), Array.Empty<string>(), Array.Empty<string>()));
        testDataRepository.StageReloadFromDiskAsync(Arg.Any<ProjectReferences>()).Returns(
            new TestDataExplorerReloadSnapshot(new Dictionary<string, IReadOnlyList<Pixel.Automation.Core.TestData.TestDataSource>>(),
                null, null));

        var editor = new AutomationEditorViewModel(Substitute.For<IServiceResolver>(), Substitute.For<IEventAggregator>(),
            Substitute.For<IWindowManager>(), Substitute.For<Notifications.Wpf.Core.INotificationManager>(),
            Substitute.For<ISerializer>(), Substitute.For<IEntityManager>(), testExplorer, testDataRepository, projectManager,
            Substitute.For<IComponentViewBuilder>(), Substitute.For<IScriptExtactor>(), new[] { Substitute.For<Pixel.Automation.Editor.Core.IAnchorable>() },
            Substitute.For<IVersionManagerFactory>(), Substitute.For<IDropTarget>(), new ApplicationSettings(),
            new AutomationProjectWriteCoordinator());
        SetPrivateProperty(editor, nameof(AutomationEditorViewModel.CurrentProject), project);
        SetPrivateProperty(editor, nameof(AutomationEditorViewModel.CurrentVersion), version);

        var reload = editor.ReloadFromPersistedStateAsync();
        await referencesReadStarted.Task;
        isDirty = true;
        referencesRead.SetResult(references);

        var conflict = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () => await reload);
        Assert.That(conflict!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DirtyReloadConflict));
        await testExplorer.DidNotReceive().CommitReloadFromDiskAsync(Arg.Any<TestExplorerReloadSnapshot>());
        projectManager.DidNotReceive().CommitPersistedProjectReferences(Arg.Any<ProjectReferences>());
    }

    [Test]
    public async Task CleanReferenceRefreshUsesStagedReloadWithoutSavingTheProcess()
    {
        var projectManager = Substitute.For<IAutomationProjectManager>();
        var testExplorer = Substitute.For<ITestExplorer>();
        var testDataRepository = Substitute.For<ITestDataRepository>();
        var entityManager = Substitute.For<IEntityManager>();
        entityManager.RootEntity.Returns(new Pixel.Automation.Core.Entity());
        var project = new AutomationProject { ProjectId = "reference-refresh-project", Name = "Reference refresh" };
        var version = new VersionInfo(new Version(1, 0, 0, 0));
        project.AvailableVersions.Add(version);
        var references = new ProjectReferences();
        var previousReferences = new EditorReferences { CodeEditorReferences = new List<string> { "old.dll" } };
        var referenceManager = Substitute.For<Pixel.Automation.Reference.Manager.Contracts.IReferenceManager>();
        referenceManager.GetEditorReferences().Returns(previousReferences);
        projectManager.GetReferenceManager().Returns(referenceManager);
        projectManager.ReadPersistedProjectReferencesAsync().Returns(Task.FromResult(references));
        projectManager.RefreshEditorReferencesAsync(references, Arg.Any<EditorReferences>()).Returns(Task.FromResult(true));
        projectManager.ReadPersistedProcess().Returns(new Pixel.Automation.Core.Entity());
        projectManager.HasUnsavedProcessChanges.Returns(false);
        testExplorer.HasUnsavedChanges.Returns(false);
        var testExplorerSnapshot = new TestExplorerReloadSnapshot(Array.Empty<Pixel.Automation.Core.TestData.TestFixture>(),
            Array.Empty<Pixel.Automation.Core.TestData.TestCase>(), Array.Empty<string>(), Array.Empty<string>());
        testExplorer.StageReloadFromDiskAsync(references).Returns(Task.FromResult(testExplorerSnapshot));
        testExplorer.CommitReloadFromDiskAsync(testExplorerSnapshot).Returns(Task.CompletedTask);
        testExplorer.ReopenAfterDiskRefreshAsync().Returns(Task.CompletedTask);
        var testDataSnapshot = new TestDataExplorerReloadSnapshot(
            new Dictionary<string, IReadOnlyList<Pixel.Automation.Core.TestData.TestDataSource>>(), null, null);
        testDataRepository.StageReloadFromDiskAsync(references).Returns(Task.FromResult(testDataSnapshot));

        var editor = new AutomationEditorViewModel(Substitute.For<IServiceResolver>(), Substitute.For<IEventAggregator>(),
            Substitute.For<IWindowManager>(), Substitute.For<Notifications.Wpf.Core.INotificationManager>(),
            Substitute.For<ISerializer>(), entityManager, testExplorer, testDataRepository, projectManager,
            Substitute.For<IComponentViewBuilder>(), Substitute.For<IScriptExtactor>(),
            new[] { Substitute.For<Pixel.Automation.Editor.Core.IAnchorable>() }, Substitute.For<IVersionManagerFactory>(),
            Substitute.For<IDropTarget>(), new ApplicationSettings(), new AutomationProjectWriteCoordinator());
        SetPrivateProperty(editor, nameof(AutomationEditorViewModel.CurrentProject), project);
        SetPrivateProperty(editor, nameof(AutomationEditorViewModel.CurrentVersion), version);

        await editor.RefreshReferencesAsync();

        await projectManager.Received(1).RefreshEditorReferencesAsync(references, Arg.Is<Pixel.Automation.Core.Models.EditorReferences>(value =>
            value.CodeEditorReferences.SequenceEqual(new[] { "old.dll" })));
        await testDataRepository.Received(1).StageReloadFromDiskAsync(references);
        await testExplorer.Received(1).StageReloadFromDiskAsync(references);
        await projectManager.DidNotReceive().Save();
        await testExplorer.Received(1).CommitReloadFromDiskAsync(testExplorerSnapshot);
        projectManager.Received(1).CommitReloadedProcess(Arg.Any<Pixel.Automation.Core.Entity>());
    }

    [Test]
    public async Task DirtyReferenceRefreshRejectsBeforeChangingTheEditor()
    {
        var projectManager = Substitute.For<IAutomationProjectManager>();
        projectManager.HasUnsavedProcessChanges.Returns(false);
        var testExplorer = Substitute.For<ITestExplorer>();
        testExplorer.HasUnsavedChanges.Returns(true);
        var editor = new AutomationEditorViewModel(Substitute.For<IServiceResolver>(), Substitute.For<IEventAggregator>(),
            Substitute.For<IWindowManager>(), Substitute.For<Notifications.Wpf.Core.INotificationManager>(),
            Substitute.For<ISerializer>(), Substitute.For<IEntityManager>(), testExplorer,
            Substitute.For<ITestDataRepository>(), projectManager, Substitute.For<IComponentViewBuilder>(),
            Substitute.For<IScriptExtactor>(), new[] { Substitute.For<Pixel.Automation.Editor.Core.IAnchorable>() },
            Substitute.For<IVersionManagerFactory>(), Substitute.For<IDropTarget>(), new ApplicationSettings(),
            new AutomationProjectWriteCoordinator());
        SetPrivateProperty(editor, nameof(AutomationEditorViewModel.CurrentProject),
            new AutomationProject { ProjectId = "dirty-reference-project", Name = "Dirty reference" });

        var conflict = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await editor.RefreshReferencesAsync());

        Assert.That(conflict!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DirtyReloadConflict));
        await projectManager.DidNotReceive().ReadPersistedProjectReferencesAsync();
        await projectManager.DidNotReceive().Save();
    }

    [Test]
    public async Task ControlReferenceRefreshAdoptsPersistedCacheWithoutRecompiling()
    {
        var projectManager = Substitute.For<IAutomationProjectManager>();
        var references = new ProjectReferences();
        projectManager.ReadPersistedProjectReferencesAsync().Returns(Task.FromResult(references));
        var editor = new AutomationEditorViewModel(Substitute.For<IServiceResolver>(), Substitute.For<IEventAggregator>(),
            Substitute.For<IWindowManager>(), Substitute.For<Notifications.Wpf.Core.INotificationManager>(),
            Substitute.For<ISerializer>(), Substitute.For<IEntityManager>(), Substitute.For<ITestExplorer>(),
            Substitute.For<ITestDataRepository>(), projectManager, Substitute.For<IComponentViewBuilder>(),
            Substitute.For<IScriptExtactor>(), new[] { Substitute.For<Pixel.Automation.Editor.Core.IAnchorable>() },
            Substitute.For<IVersionManagerFactory>(), Substitute.For<IDropTarget>(), new ApplicationSettings(),
            new AutomationProjectWriteCoordinator());

        await editor.ApplyControlReferencesAsync();

        projectManager.Received(1).CommitPersistedProjectReferences(references);
        await projectManager.DidNotReceive().RefreshEditorReferencesAsync(Arg.Any<ProjectReferences>(), Arg.Any<EditorReferences>());
        await projectManager.DidNotReceive().Save();
    }

    [Test]
    public async Task DeferredCandidateReferencesLeaveTheExistingEditorAndExplorerStateUntouched()
    {
        var projectManager = Substitute.For<IAutomationProjectManager>();
        var testExplorer = Substitute.For<ITestExplorer>();
        var testDataRepository = Substitute.For<ITestDataRepository>();
        var entityManager = Substitute.For<IEntityManager>();
        var originalRoot = new Pixel.Automation.Core.Entity { Name = "Existing root" };
        entityManager.RootEntity.Returns(originalRoot);
        var project = new AutomationProject { ProjectId = "deferred-reference-project", Name = "Deferred reference" };
        var version = new VersionInfo(new Version(1, 0, 0, 0));
        project.AvailableVersions.Add(version);
        var currentReferences = new ProjectReferences();
        currentReferences.EditorReferences.CodeEditorReferences.Add("old-model.dll");
        var candidateReferences = new ProjectReferences();
        candidateReferences.EditorReferences.CodeEditorReferences.Add("new-model.dll");
        var referenceManager = Substitute.For<Pixel.Automation.Reference.Manager.Contracts.IReferenceManager>();
        referenceManager.GetEditorReferences().Returns(currentReferences.EditorReferences);
        projectManager.GetReferenceManager().Returns(referenceManager);
        projectManager.ReadPersistedProjectReferencesAsync().Returns(Task.FromResult(candidateReferences));
        projectManager.RefreshEditorReferencesAsync(candidateReferences, Arg.Any<EditorReferences>()).Returns(Task.FromResult(false));
        projectManager.ReadPersistedProcess().Returns(new Pixel.Automation.Core.Entity { Name = "Persisted candidate" });
        projectManager.HasUnsavedProcessChanges.Returns(false);
        testExplorer.HasUnsavedChanges.Returns(false);
        var explorerSnapshot = new TestExplorerReloadSnapshot(Array.Empty<Pixel.Automation.Core.TestData.TestFixture>(),
            Array.Empty<Pixel.Automation.Core.TestData.TestCase>(), Array.Empty<string>(), Array.Empty<string>());
        testExplorer.StageReloadFromDiskAsync(candidateReferences).Returns(Task.FromResult(explorerSnapshot));
        var dataSnapshot = new TestDataExplorerReloadSnapshot(
            new Dictionary<string, IReadOnlyList<Pixel.Automation.Core.TestData.TestDataSource>>(), null, null);
        testDataRepository.StageReloadFromDiskAsync(candidateReferences).Returns(Task.FromResult(dataSnapshot));
        var editor = new AutomationEditorViewModel(Substitute.For<IServiceResolver>(), Substitute.For<IEventAggregator>(),
            Substitute.For<IWindowManager>(), Substitute.For<Notifications.Wpf.Core.INotificationManager>(),
            Substitute.For<ISerializer>(), entityManager, testExplorer, testDataRepository, projectManager,
            Substitute.For<IComponentViewBuilder>(), Substitute.For<IScriptExtactor>(),
            new[] { Substitute.For<Pixel.Automation.Editor.Core.IAnchorable>() }, Substitute.For<IVersionManagerFactory>(),
            Substitute.For<IDropTarget>(), new ApplicationSettings(), new AutomationProjectWriteCoordinator());
        SetPrivateProperty(editor, nameof(AutomationEditorViewModel.CurrentProject), project);
        SetPrivateProperty(editor, nameof(AutomationEditorViewModel.CurrentVersion), version);

        var refreshed = await editor.RefreshReferencesAsync();

        Assert.That(refreshed, Is.False);
        Assert.That(entityManager.RootEntity, Is.SameAs(originalRoot));
        await testDataRepository.Received(1).StageReloadFromDiskAsync(candidateReferences);
        await testExplorer.Received(1).StageReloadFromDiskAsync(candidateReferences);
        projectManager.DidNotReceive().CommitPersistedProjectReferences(Arg.Any<ProjectReferences>());
        projectManager.DidNotReceive().CommitReloadedProcess(Arg.Any<Pixel.Automation.Core.Entity>());
        await testExplorer.DidNotReceive().CommitReloadFromDiskAsync(Arg.Any<TestExplorerReloadSnapshot>());
        await testExplorer.DidNotReceive().ReopenAfterDiskRefreshAsync();
    }

    private static void SetPrivateProperty(object target, string propertyName, object value)
    {
        typeof(AutomationEditorViewModel).GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(target, value);
    }
}
