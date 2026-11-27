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

    private static void SetPrivateProperty(object target, string propertyName, object value)
    {
        typeof(AutomationEditorViewModel).GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(target, value);
    }
}
