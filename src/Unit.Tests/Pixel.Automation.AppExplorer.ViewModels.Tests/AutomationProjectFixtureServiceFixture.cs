#nullable enable
using Caliburn.Micro;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Components.TestCase;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Designer.ViewModels;
using Pixel.Automation.Designer.ViewModels.Mcp;
using Pixel.Automation.Editor.Core.Interfaces;
using Pixel.Automation.Projects;
using Pixel.Automation.Reference.Manager;
using Pixel.Automation.Reference.Manager.Contracts;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Persistence.Services.Client.Models;
using Pixel.Scripting.Editor.Core.Contracts;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
[NonParallelizable]
public sealed class AutomationProjectFixtureServiceFixture
{
    [Test]
    public async Task FixtureCreationFreshReadbackValidationAndMetadataUpdatePreserveOwnedState()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-service-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            var initialRevision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);
            var created = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                initialRevision, new AutomationProjectFixtureCreateRequest(DisplayName: "Smoke fixture", Tags:
                    new Dictionary<string, string> { ["suite"] = "smoke" }));

            Assert.That(created.Category, Is.EqualTo("Default"));
            Assert.That(created.PostDelay, Is.EqualTo(harness.Settings.PostDelay));
            Assert.That(created.DelayFactor, Is.EqualTo(harness.Settings.DelayFactor));
            Assert.That(created.IsMuted, Is.False);
            Assert.That(created.Order, Is.EqualTo(1));
            var versionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion);
            var fixtureDirectory = Path.Combine(versionDirectory, Constants.TestCasesDirectory, created.FixtureId);
            Assert.That(File.Exists(Path.Combine(fixtureDirectory, $"{created.FixtureId}.fixture")), Is.True);
            Assert.That(File.Exists(Path.Combine(fixtureDirectory, $"{created.FixtureId}.proc")), Is.True);
            Assert.That(File.Exists(Path.Combine(fixtureDirectory, $"{created.FixtureId}.csx")), Is.True);
            Assert.That(await File.ReadAllTextAsync(Path.Combine(fixtureDirectory, $"{created.FixtureId}.csx")), Is.Empty);

            var freshRead = await harness.Service.GetFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                created.FixtureId);
            Assert.That(freshRead.DisplayName, Is.EqualTo("Smoke fixture"));
            Assert.That((await harness.Service.ListFixturesAsync(project.ProjectId, project.LatestActiveVersion.Version)).Items,
                Has.Count.EqualTo(1));

            var savedFixturePath = Path.Combine(fixtureDirectory, $"{created.FixtureId}.fixture");
            var persistedFixture = harness.Serializer.Deserialize<TestFixture>(savedFixturePath);
            persistedFixture.TestCases.Add("owned-case");
            persistedFixture.ControlsUsed.Add(new ControlUsage { ControlId = "control-a", Count = 2 });
            persistedFixture.PrefabsUsed.Add(new PrefabUsage { PrefabId = "prefab-a", Count = 1 });
            harness.Serializer.Serialize(savedFixturePath, persistedFixture);
            var processPath = Path.Combine(fixtureDirectory, $"{created.FixtureId}.proc");
            var process = new Entity("preserved process", "fixture-process");
            process.Components.Add(new Entity("setup marker", "setup"));
            harness.Serializer.Serialize(processPath, process);
            var processBytes = await File.ReadAllBytesAsync(processPath);
            await File.WriteAllTextAsync(Path.Combine(fixtureDirectory, $"{created.FixtureId}.csx"), "// keep this script");
            var projectRevisionBeforeUpdate = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);
            var fixtureRevisionBeforeUpdate = (await harness.Service.GetFixtureAsync(project.ProjectId,
                project.LatestActiveVersion.Version, created.FixtureId)).Revision;

            var stale = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.UpdateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    freshRead.Revision, created.FixtureId, new AutomationProjectFixtureUpdateRequest(Description: "stale")));
            Assert.That(stale!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));

            var duplicate = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    projectRevisionBeforeUpdate, new AutomationProjectFixtureCreateRequest(DisplayName: "Smoke fixture")));
            Assert.That(duplicate!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DuplicateFixtureName));

            var updated = await harness.Service.UpdateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                fixtureRevisionBeforeUpdate, created.FixtureId,
                new AutomationProjectFixtureUpdateRequest(Description: "metadata only", IsMuted: true));
            Assert.That(updated.Description, Is.EqualTo("metadata only"));
            Assert.That(updated.IsMuted, Is.True);
            Assert.That(updated.TestCaseIds, Is.EqualTo(new[] { "owned-case" }));
            Assert.That(updated.Tags["suite"], Is.EqualTo("smoke"));
            var updatedFixture = harness.Serializer.Deserialize<TestFixture>(savedFixturePath);
            Assert.That(updatedFixture.ControlsUsed.Single().ControlId, Is.EqualTo("control-a"));
            Assert.That(updatedFixture.PrefabsUsed.Single().PrefabId, Is.EqualTo("prefab-a"));
            Assert.That(await File.ReadAllBytesAsync(processPath), Is.EqualTo(processBytes));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(fixtureDirectory, $"{created.FixtureId}.csx")),
                Is.EqualTo("// keep this script"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task TestCaseCreationUpdateAndDeletePreserveIdentityWorkflowSourceAndEnforceParentRevision()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-case-service-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0]; var version = project.LatestActiveVersion.Version;
            var fixture = await harness.Service.CreateFixtureAsync(project.ProjectId, version,
                await GetRevisionAsync(harness, project, version), new AutomationProjectFixtureCreateRequest("Case parent"));
            var list = await harness.TestCaseService.ListCasesAsync(project.ProjectId, version, fixture.FixtureId);
            var fixtureSnapshot = await harness.Service.GetFixtureAsync(project.ProjectId, version, fixture.FixtureId);
            Assert.That(list.Revision, Is.EqualTo(fixtureSnapshot.Revision),
                "The fixture revision is a valid create token for cases under that fixture.");
            var created = await harness.TestCaseService.CreateCaseAsync(project.ProjectId, version, fixture.FixtureId,
                list.Revision, new AutomationProjectTestCaseCreateRequest(DisplayName: "Smoke case"));
            Assert.That(created.TestDataId, Is.Null, "A case can be created before a data source is assigned.");
            var currentList = await harness.TestCaseService.ListCasesAsync(project.ProjectId, version, fixture.FixtureId);
            var duplicate = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.CreateCaseAsync(project.ProjectId, version, fixture.FixtureId,
                    currentList.Revision, new AutomationProjectTestCaseCreateRequest(DisplayName: "Smoke case")));
            Assert.That(duplicate!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DuplicateTestCaseName));

            var secondFixture = await harness.Service.CreateFixtureAsync(project.ProjectId, version,
                await GetRevisionAsync(harness, project, version), new AutomationProjectFixtureCreateRequest("Other parent"));
            var wrongParent = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.GetCaseAsync(project.ProjectId, version, secondFixture.FixtureId, created.TestCaseId));
            Assert.That(wrongParent!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownTestCase));
            var otherVersion = new VersionInfo(new Version(2, 0)) { IsActive = false };
            project.AvailableVersions.Add(otherVersion);
            harness.Serializer.Serialize(Path.Combine(harness.Settings.AutomationDirectory, project.ProjectId, $"{project.ProjectId}.atm"), project);
            var otherVersionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, otherVersion);
            Directory.CreateDirectory(otherVersionDirectory);
            harness.Serializer.Serialize(Path.Combine(otherVersionDirectory, Constants.ReferencesFileName), new ProjectReferences());
            var crossVersion = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.GetCaseAsync(project.ProjectId, otherVersion.Version, fixture.FixtureId, created.TestCaseId));
            Assert.That(crossVersion!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownFixture));

            var directory = Path.Combine(harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion),
                Constants.TestCasesDirectory, fixture.FixtureId, created.TestCaseId);
            Assert.That(File.Exists(Path.Combine(directory, $"{created.TestCaseId}.test")), Is.True);
            Assert.That(File.Exists(Path.Combine(directory, $"{created.TestCaseId}.proc")), Is.True);
            Assert.That(File.Exists(Path.Combine(directory, $"{created.TestCaseId}.csx")), Is.True);
            var metadataPath = Path.Combine(directory, $"{created.TestCaseId}.test");
            var saved = harness.Serializer.Deserialize<TestCase>(metadataPath);
            saved.TestDataId = "retained-source";
            saved.ControlsUsed.Add(new ControlUsage { ControlId = "case-control", Count = 3 });
            saved.PrefabsUsed.Add(new PrefabUsage { PrefabId = "case-prefab", Count = 2 });
            harness.Serializer.Serialize(metadataPath, saved);
            var processPath = Path.Combine(directory, $"{created.TestCaseId}.proc");
            var process = new Entity("workflow marker", "case-process");
            harness.Serializer.Serialize(processPath, process);
            var processBytes = await File.ReadAllBytesAsync(processPath);
            await File.WriteAllTextAsync(Path.Combine(directory, $"{created.TestCaseId}.csx"), "// preserve script");

            var readback = await harness.TestCaseService.GetCaseAsync(project.ProjectId, version, fixture.FixtureId, created.TestCaseId);
            var updated = await harness.TestCaseService.UpdateCaseAsync(project.ProjectId, version, fixture.FixtureId,
                created.TestCaseId, readback.Revision, new AutomationProjectTestCaseUpdateRequest(Description: "edited metadata"));
            Assert.That(updated.Description, Is.EqualTo("edited metadata"));
            var persistedCase = harness.Serializer.Deserialize<TestCase>(metadataPath);
            Assert.That(persistedCase.TestDataId, Is.EqualTo("retained-source"));
            Assert.That(persistedCase.ControlsUsed.Single().ControlId, Is.EqualTo("case-control"));
            Assert.That(persistedCase.PrefabsUsed.Single().PrefabId, Is.EqualTo("case-prefab"));
            Assert.That(await File.ReadAllBytesAsync(processPath), Is.EqualTo(processBytes));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(directory, $"{created.TestCaseId}.csx")), Is.EqualTo("// preserve script"));

            var stale = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.DeleteCaseAsync(project.ProjectId, version, fixture.FixtureId,
                    created.TestCaseId, readback.Revision));
            Assert.That(stale!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));
            var current = await harness.TestCaseService.GetCaseAsync(project.ProjectId, version, fixture.FixtureId, created.TestCaseId);
            await harness.TestCaseService.DeleteCaseAsync(project.ProjectId, version, fixture.FixtureId,
                created.TestCaseId, current.Revision);
            var casesAfterDelete = await harness.TestCaseService.ListCasesAsync(project.ProjectId, version, fixture.FixtureId);
            Assert.That(casesAfterDelete.Items, Is.Empty);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task DataSourceAssignmentUsesCaseRevisionAndPreservesTheSavedCase()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-case-assignment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root, projectCount: 2);
            var project = harness.Projects[0];
            var unrelatedProject = harness.Projects[1];
            var version = project.LatestActiveVersion.Version;
            var fixture = await harness.Service.CreateFixtureAsync(project.ProjectId, version,
                await GetRevisionAsync(harness, project, version), new AutomationProjectFixtureCreateRequest("Assignment parent"));
            var caseList = await harness.TestCaseService.ListCasesAsync(project.ProjectId, version, fixture.FixtureId);
            var created = await harness.TestCaseService.CreateCaseAsync(project.ProjectId, version, fixture.FixtureId,
                caseList.Revision, new AutomationProjectTestCaseCreateRequest("Assignment case"));
            var casePath = Path.Combine(harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion),
                Constants.TestCasesDirectory, fixture.FixtureId, created.TestCaseId, $"{created.TestCaseId}.test");
            var saved = harness.Serializer.Deserialize<TestCase>(casePath);
            saved.ControlsUsed.Add(new ControlUsage { ControlId = "preserved-control", Count = 3 });
            saved.PrefabsUsed.Add(new PrefabUsage { PrefabId = "preserved-prefab", Count = 2 });
            var processPath = Path.Combine(Path.GetDirectoryName(casePath)!, $"{created.TestCaseId}.proc");
            harness.Serializer.Serialize(processPath, new Entity("workflow", "preserved-root"));
            var processBytes = await File.ReadAllBytesAsync(processPath);
            harness.Serializer.Serialize(casePath, saved);
            SaveAssignableSources(harness, project, "source-a", "empty-source");
            var current = await harness.TestCaseService.GetCaseAsync(project.ProjectId, version, fixture.FixtureId, created.TestCaseId);
            var stale = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.AssignDataSourceAsync(project.ProjectId, version, fixture.FixtureId,
                    created.TestCaseId, current.Revision + "stale", "source-a"));
            Assert.That(stale!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));

            var dirtyUnrelatedEditor = Substitute.For<IAutomationEditor>();
            dirtyUnrelatedEditor.CurrentProject.Returns(unrelatedProject);
            dirtyUnrelatedEditor.CurrentVersion.Returns(unrelatedProject.LatestActiveVersion);
            dirtyUnrelatedEditor.HasUnsavedChanges.Returns(true);
            var management = CreateManagementService(harness, dirtyUnrelatedEditor);
            var assigned = await management.AssignTestCaseDataSourceAsync(project.ProjectId, version, fixture.FixtureId,
                created.TestCaseId, "source-a", current.Revision);
            Assert.That(assigned.TestDataId, Is.EqualTo("source-a"));
            var persisted = harness.Serializer.Deserialize<TestCase>(casePath);
            Assert.That(persisted.TestDataId, Is.EqualTo("source-a"));
            Assert.That(persisted.TestCaseId, Is.EqualTo(created.TestCaseId));
            Assert.That(persisted.FixtureId, Is.EqualTo(fixture.FixtureId));
            Assert.That(persisted.ControlsUsed.Single().ControlId, Is.EqualTo("preserved-control"));
            Assert.That(persisted.PrefabsUsed.Single().PrefabId, Is.EqualTo("preserved-prefab"));
            Assert.That(await File.ReadAllBytesAsync(processPath), Is.EqualTo(processBytes));
            Assert.That(dirtyUnrelatedEditor.HasUnsavedChanges, Is.True);
            await dirtyUnrelatedEditor.DidNotReceive().SaveProjectAsync();

            var reassignmentRevision = (await harness.TestCaseService.GetCaseAsync(project.ProjectId, version,
                fixture.FixtureId, created.TestCaseId)).Revision;
            var reassigned = await management.AssignTestCaseDataSourceAsync(project.ProjectId, version,
                fixture.FixtureId, created.TestCaseId, "empty-source", reassignmentRevision);
            Assert.That(reassigned.TestDataId, Is.EqualTo("empty-source"));
            var readbackAfterReload = await harness.TestCaseService.GetCaseAsync(project.ProjectId, version,
                fixture.FixtureId, created.TestCaseId);
            Assert.That(readbackAfterReload.TestDataId, Is.EqualTo("empty-source"));

            var unregisteredSource = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.AssignDataSourceAsync(project.ProjectId, version, fixture.FixtureId,
                    created.TestCaseId, readbackAfterReload.Revision, "unregistered-source"));
            Assert.That(unregisteredSource!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownDataSource));

            var pendingPath = Path.Combine(harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion),
                ".datasource-create-source-a.pending");
            await File.WriteAllTextAsync(pendingPath, "pending");
            var pendingSource = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.AssignDataSourceAsync(project.ProjectId, version, fixture.FixtureId,
                    created.TestCaseId, readbackAfterReload.Revision, "source-a"));
            Assert.That(pendingSource!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataSourceRecoveryRequired));
            File.Delete(pendingPath);

            var wrongParent = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.AssignDataSourceAsync(project.ProjectId, version, "other-fixture",
                    created.TestCaseId, readbackAfterReload.Revision, "source-a"));
            Assert.That(wrongParent!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownFixture));

            project.LatestActiveVersion.IsActive = false;
            harness.Serializer.Serialize(Path.Combine(harness.Settings.AutomationDirectory, project.ProjectId,
                $"{project.ProjectId}.atm"), project);
            var published = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.AssignDataSourceAsync(project.ProjectId, version, fixture.FixtureId,
                    created.TestCaseId, readbackAfterReload.Revision, "source-a"));
            Assert.That(published!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishedVersionNotEditable));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task DataSourceAssignmentRejectsTheExactCaseWhenOpenAndPreservesItsSavedValue()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-case-assignment-open-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            var version = project.LatestActiveVersion.Version;
            var fixture = await harness.Service.CreateFixtureAsync(project.ProjectId, version,
                await GetRevisionAsync(harness, project, version), new AutomationProjectFixtureCreateRequest("Open assignment parent"));
            var cases = await harness.TestCaseService.ListCasesAsync(project.ProjectId, version, fixture.FixtureId);
            var created = await harness.TestCaseService.CreateCaseAsync(project.ProjectId, version, fixture.FixtureId,
                cases.Revision, new AutomationProjectTestCaseCreateRequest("Open assignment case"));
            SaveAssignableSources(harness, project, "source-a");
            var editor = Substitute.For<IAutomationEditor>();
            editor.CurrentProject.Returns(project);
            editor.CurrentVersion.Returns(project.LatestActiveVersion);
            editor.HasUnsavedTestCaseChanges(fixture.FixtureId, created.TestCaseId).Returns(true);
            var management = CreateManagementService(harness, editor);
            var current = await harness.TestCaseService.GetCaseAsync(project.ProjectId, version, fixture.FixtureId,
                created.TestCaseId);

            var conflict = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await management.AssignTestCaseDataSourceAsync(project.ProjectId, version, fixture.FixtureId,
                    created.TestCaseId, "source-a", current.Revision));

            Assert.That(conflict!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnsavedTestCaseConflict));
            Assert.That((await harness.TestCaseService.GetCaseAsync(project.ProjectId, version, fixture.FixtureId,
                created.TestCaseId)).TestDataId, Is.Null);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task AssignmentPersistenceFailureKeepsTheSavedCaseAndSkipsDesignerRefresh()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-case-assignment-failure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string? casePath = null;
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            var version = project.LatestActiveVersion.Version;
            var fixture = await harness.Service.CreateFixtureAsync(project.ProjectId, version,
                await GetRevisionAsync(harness, project, version), new AutomationProjectFixtureCreateRequest("Failure parent"));
            var list = await harness.TestCaseService.ListCasesAsync(project.ProjectId, version, fixture.FixtureId);
            var created = await harness.TestCaseService.CreateCaseAsync(project.ProjectId, version, fixture.FixtureId,
                list.Revision, new AutomationProjectTestCaseCreateRequest("Failure case"));
            casePath = Path.Combine(harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion),
                Constants.TestCasesDirectory, fixture.FixtureId, created.TestCaseId, $"{created.TestCaseId}.test");
            var saved = harness.Serializer.Deserialize<TestCase>(casePath);
            saved.TestDataId = "old-source";
            harness.Serializer.Serialize(casePath, saved);
            SaveAssignableSources(harness, project, "new-source");
            var originalBytes = await File.ReadAllBytesAsync(casePath);
            var revision = (await harness.TestCaseService.GetCaseAsync(project.ProjectId, version,
                fixture.FixtureId, created.TestCaseId)).Revision;
            var editor = Substitute.For<IAutomationEditor>();
            editor.CurrentProject.Returns(project);
            editor.CurrentVersion.Returns(project.LatestActiveVersion);
            var management = CreateManagementService(harness, editor);
            File.SetAttributes(casePath, FileAttributes.ReadOnly);

            var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await management.AssignTestCaseDataSourceAsync(project.ProjectId, version, fixture.FixtureId,
                    created.TestCaseId, "new-source", revision));

            Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PersistenceFailure));
            Assert.That(await File.ReadAllBytesAsync(casePath), Is.EqualTo(originalBytes));
            Assert.That(harness.Serializer.Deserialize<TestCase>(casePath).TestDataId, Is.EqualTo("old-source"));
            await editor.DidNotReceive().ApplyPersistedTestCaseChangesAsync(Arg.Any<TestFixture>(),
                Arg.Any<IReadOnlyList<TestCase>>(), Arg.Any<ProjectReferences>());
        }
        finally
        {
            if (casePath != null && File.Exists(casePath)) File.SetAttributes(casePath, FileAttributes.Normal);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task ClosedProjectCaseWriteDoesNotTouchAnotherDirtyEditor()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-case-closed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root, projectCount: 2);
            var target = harness.Projects[0]; var unrelated = harness.Projects[1];
            var version = target.LatestActiveVersion.Version;
            var fixture = await harness.Service.CreateFixtureAsync(target.ProjectId, version,
                await GetRevisionAsync(harness, target, version), new AutomationProjectFixtureCreateRequest("Closed target"));
            var caseList = await harness.TestCaseService.ListCasesAsync(target.ProjectId, version, fixture.FixtureId);
            var dirtyEditor = Substitute.For<IAutomationEditor>();
            dirtyEditor.CurrentProject.Returns(unrelated);
            dirtyEditor.CurrentVersion.Returns(unrelated.LatestActiveVersion);
            dirtyEditor.HasUnsavedChanges.Returns(true);
            var management = CreateManagementService(harness, dirtyEditor);

            var created = await management.CreateTestCaseAsync(target.ProjectId, version, fixture.FixtureId,
                caseList.Revision, new AutomationProjectTestCaseCreateRequest("Background case"));

            Assert.That(created.DisplayName, Is.EqualTo("Background case"));
            Assert.That(dirtyEditor.HasUnsavedChanges, Is.True);
            await dirtyEditor.DidNotReceive().SaveProjectAsync();
            Assert.That((await harness.TestCaseService.ListCasesAsync(target.ProjectId, version, fixture.FixtureId)).Items,
                Has.Count.EqualTo(1));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task PartialCaseCreateRecoversByExactCaseIdAndRepairsFixtureMembership()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-case-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0]; var version = project.LatestActiveVersion.Version;
            var fixture = await harness.Service.CreateFixtureAsync(project.ProjectId, version,
                await GetRevisionAsync(harness, project, version), new AutomationProjectFixtureCreateRequest("Recovery parent"));
            var fixturePath = Path.Combine(harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion),
                Constants.TestCasesDirectory, fixture.FixtureId, $"{fixture.FixtureId}.fixture");
            var assets = Substitute.For<IProjectAssetsDataManager>();
            var factory = Substitute.For<IDataManagerFactory>();
            factory.CreateProjectAssetsDataManager(Arg.Any<AutomationProject>(), Arg.Any<VersionInfo>(), Arg.Any<IProjectFileSystem>()).Returns(assets);
            var remoteCases = new List<TestCase>();
            assets.GetTestFixtureAsync(fixture.FixtureId).Returns(_ => Task.FromResult(harness.Serializer.Deserialize<TestFixture>(fixturePath)));
            assets.GetTestCaseIfExistsAsync(Arg.Any<string>()).Returns(Task.FromResult<TestCase>(null!));
            assets.EnsureTestCaseCreatedAsync(Arg.Any<TestCase>()).Returns(call =>
            {
                var testCase = call.Arg<TestCase>();
                var directory = Path.Combine(Path.GetDirectoryName(fixturePath)!, testCase.TestCaseId);
                Directory.CreateDirectory(directory);
                testCase.ScriptFile = Path.GetRelativePath(harness.FileSystem.GetAutomationProjectWorkingDirectory(project,
                    project.LatestActiveVersion), Path.Combine(directory, $"{testCase.TestCaseId}.csx")).Replace('\\', '/');
                harness.Serializer.Serialize(Path.Combine(directory, $"{testCase.TestCaseId}.test"), testCase);
                harness.Serializer.Serialize(Path.Combine(directory, $"{testCase.TestCaseId}.proc"),
                    testCase.TestCaseEntity ?? new TestCaseEntity { Name = testCase.DisplayName, Tag = testCase.TestCaseId });
                File.WriteAllText(Path.Combine(directory, $"{testCase.TestCaseId}.csx"), string.Empty);
                if (!remoteCases.Any(existing => existing.TestCaseId == testCase.TestCaseId)) remoteCases.Add(testCase);
                return Task.FromResult(testCase);
            });
            assets.AddTestCaseAsync(Arg.Any<TestCase>()).Returns(call =>
            {
                var testCase = call.Arg<TestCase>(); remoteCases.Add(testCase); return Task.FromResult(testCase);
            });
            var fixtureUpdateCount = 0;
            assets.UpdateTestFixtureAsync(Arg.Any<TestFixture>()).Returns(call =>
            {
                fixtureUpdateCount++;
                if (fixtureUpdateCount == 1) throw new IOException("simulated parent membership failure");
                var updatedFixture = call.Arg<TestFixture>(); harness.Serializer.Serialize(fixturePath, updatedFixture);
                return Task.FromResult(updatedFixture);
            });
            assets.UpdateTestCaseAsync(Arg.Any<TestCase>()).Returns(call => Task.FromResult(call.Arg<TestCase>()));
            assets.SaveTestDataAsync(Arg.Any<TestCase>()).Returns(Task.CompletedTask);
            var service = new AutomationProjectTestCaseService(harness.Catalog, harness.Persistence, factory,
                harness.Serializer, harness.FileSystem, harness.Settings, harness.Coordinator, harness.TestDataRepository);
            var cases = await service.ListCasesAsync(project.ProjectId, version, fixture.FixtureId);
            var partial = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await service.CreateCaseAsync(project.ProjectId, version, fixture.FixtureId, cases.Revision,
                    new AutomationProjectTestCaseCreateRequest("Recover this case")));
            Assert.That(partial!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.TestCasePartialFailure));
            var caseId = remoteCases.Single().TestCaseId;
            var recoveryRevision = (await service.ListCasesAsync(project.ProjectId, version, fixture.FixtureId)).Revision;

            var recovered = await service.CreateCaseAsync(project.ProjectId, version, fixture.FixtureId, recoveryRevision,
                new AutomationProjectTestCaseCreateRequest("Recover this case", RecoveryCaseId: caseId));

            Assert.That(recovered.TestCaseId, Is.EqualTo(caseId));
            Assert.That(fixtureUpdateCount, Is.EqualTo(2));
            Assert.That(harness.Serializer.Deserialize<TestFixture>(fixturePath).TestCases, Is.EqualTo(new[] { caseId }));
            var caseDirectory = Path.Combine(Path.GetDirectoryName(fixturePath)!, caseId);
            Assert.That(File.Exists(Path.Combine(caseDirectory, $"{caseId}.test")), Is.True);
            Assert.That(File.Exists(Path.Combine(caseDirectory, $"{caseId}.proc")), Is.True);
            Assert.That(File.Exists(Path.Combine(caseDirectory, $"{caseId}.csx")), Is.True);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task OnlineMissingAuthoritativeFixtureOrCaseDoesNotFallBackToStaleLocalMetadata()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-case-online-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0]; var versionInfo = project.LatestActiveVersion;
            var version = versionInfo.Version;
            var fixture = await harness.Service.CreateFixtureAsync(project.ProjectId, version,
                await GetRevisionAsync(harness, project, version), new AutomationProjectFixtureCreateRequest("Cached fixture"));
            var versionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, versionInfo);
            var referencesPath = Path.Combine(versionDirectory, Constants.ReferencesFileName);
            var references = harness.Serializer.Deserialize<ProjectReferences>(referencesPath);
            harness.Settings.IsOfflineMode = false;
            harness.ReferencesClient.GetProjectReferencesAsync(project.ProjectId, version.ToString()).Returns(references);

            var missingFixture = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.ListCasesAsync(project.ProjectId, version, fixture.FixtureId));
            Assert.That(missingFixture!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownFixture));

            var remoteFixture = harness.Serializer.Deserialize<TestFixture>(Path.Combine(versionDirectory,
                Constants.TestCasesDirectory, fixture.FixtureId, $"{fixture.FixtureId}.fixture"));
            remoteFixture.TestCases.Add("deleted-case");
            harness.FixturesClient.GetByIdIfExistsAsync(project.ProjectId, version.ToString(), fixture.FixtureId)
                .Returns(Task.FromResult(remoteFixture));
            var staleCasePath = Path.Combine(versionDirectory, Constants.TestCasesDirectory, fixture.FixtureId,
                "deleted-case", "deleted-case.test");
            Directory.CreateDirectory(Path.GetDirectoryName(staleCasePath)!);
            harness.Serializer.Serialize(staleCasePath, new TestCase
            {
                FixtureId = fixture.FixtureId, TestCaseId = "deleted-case", DisplayName = "Stale local case"
            });
            harness.TestsClient.GetByIdIfExistsAsync(project.ProjectId, version.ToString(), "deleted-case")
                .Returns(Task.FromResult<TestCase>(null!));

            var missingCase = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.TestCaseService.GetCaseAsync(project.ProjectId, version, fixture.FixtureId, "deleted-case"));
            Assert.That(missingCase!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownTestCase));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task FixtureIdsAreScopedToProjectMembershipAndDeletionRequiresOwnedTestConfirmation()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-delete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root, projectCount: 2);
            var project = harness.Projects[0];
            var otherProject = harness.Projects[1];
            var revision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);
            var created = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                revision, new AutomationProjectFixtureCreateRequest(DisplayName: "Owned fixture"));
            var otherRevision = await GetRevisionAsync(harness, otherProject, otherProject.LatestActiveVersion.Version);
            var wrongOwner = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.GetFixtureAsync(otherProject.ProjectId, otherProject.LatestActiveVersion.Version,
                    created.FixtureId));
            Assert.That(wrongOwner!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownFixture));

            var otherVersion = new VersionInfo(new Version(2, 0)) { IsActive = false };
            project.AvailableVersions.Add(otherVersion);
            var projectPath = Path.Combine(harness.Settings.AutomationDirectory, project.ProjectId, $"{project.ProjectId}.atm");
            harness.Serializer.Serialize(projectPath, project);
            var otherVersionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, otherVersion);
            Directory.CreateDirectory(otherVersionDirectory);
            harness.Serializer.Serialize(Path.Combine(otherVersionDirectory, Constants.ReferencesFileName), new ProjectReferences());
            var wrongVersion = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.GetFixtureAsync(project.ProjectId, otherVersion.Version, created.FixtureId));
            Assert.That(wrongVersion!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownFixture));

            var fixturePath = Path.Combine(harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion),
                Constants.TestCasesDirectory, created.FixtureId, $"{created.FixtureId}.fixture");
            var fixture = harness.Serializer.Deserialize<TestFixture>(fixturePath);
            fixture.TestCases.Add("case-to-delete");
            harness.Serializer.Serialize(fixturePath, fixture);
            var testDirectory = Path.Combine(Path.GetDirectoryName(fixturePath)!, "case-to-delete");
            Directory.CreateDirectory(testDirectory);
            await File.WriteAllTextAsync(Path.Combine(testDirectory, "case-to-delete.test"), "owned");
            var revisionWithCase = (await harness.Service.GetFixtureAsync(project.ProjectId,
                project.LatestActiveVersion.Version, created.FixtureId)).Revision;

            var confirmation = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.DeleteFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    revisionWithCase, created.FixtureId, confirmDeleteOwnedTests: false));
            Assert.That(confirmation!.Code,
                Is.EqualTo(AutomationProjectManagementErrorCode.FixtureDeletionConfirmationRequired));

            await harness.Service.DeleteFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                revisionWithCase, created.FixtureId, confirmDeleteOwnedTests: true);
            Assert.That(Directory.Exists(Path.GetDirectoryName(fixturePath)), Is.False);
            Assert.That((await harness.Service.ListFixturesAsync(project.ProjectId, project.LatestActiveVersion.Version)).Items,
                Is.Empty);
            Assert.That(otherRevision, Is.Not.Empty);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task ExplicitFixtureRecoveryDoesNotCapturePendingMarkersForFreshCreate()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            harness.Settings.IsOfflineMode = false;
            ProjectReferences remoteReferences = harness.Serializer.Deserialize<ProjectReferences>(
                Path.Combine(harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion),
                    Constants.ReferencesFileName));
            harness.ReferencesClient.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.ToString())
                .Returns(_ => Task.FromResult(remoteReferences));
            var remoteFixtures = new Dictionary<string, TestFixture>();
            harness.FixturesClient.GetByIdIfExistsAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
                .Returns(call => Task.FromResult(remoteFixtures.TryGetValue(call.ArgAt<string>(2), out var fixture) ? fixture : null));
            harness.FixturesClient.GetByIdAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
                .Returns(call => Task.FromResult(remoteFixtures[call.ArgAt<string>(2)]));
            harness.FixturesClient.AddFixtureAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<TestFixture>())
                .Returns(call =>
                {
                    var fixture = call.Arg<TestFixture>();
                    remoteFixtures.Add(fixture.FixtureId, fixture);
                    remoteReferences.Fixtures.Add(fixture.FixtureId);
                    return Task.FromResult(fixture);
                });
            var uploadsToFail = 2;
            harness.ProjectFilesClient.AddProjectDataFile(Arg.Any<ProjectDataFile>(), Arg.Any<string>()).Returns(call =>
            {
                if (uploadsToFail > 0)
                {
                    uploadsToFail--;
                    return Task.FromException(new IOException("fixture upload failed"));
                }
                return Task.CompletedTask;
            });
            harness.Service = CreateFixtureService(harness);

            var initialRevision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);
            var firstFailure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    initialRevision, new AutomationProjectFixtureCreateRequest(DisplayName: "Recover first")));
            var secondFailure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version),
                    new AutomationProjectFixtureCreateRequest(DisplayName: "Recover second")));
            Assert.That(firstFailure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.FixturePartialFailure));
            Assert.That(secondFailure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.FixturePartialFailure));
            var firstFixtureId = firstFailure.EntityId!;
            var secondFixtureId = secondFailure.EntityId!;
            var mismatchedRecovery = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version),
                    new AutomationProjectFixtureCreateRequest(DisplayName: "Recover second", RecoveryFixtureId: firstFixtureId)));
            Assert.That(mismatchedRecovery!.Code,
                Is.EqualTo(AutomationProjectManagementErrorCode.FixtureRecoveryIdentityMismatch));

            var fresh = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version),
                new AutomationProjectFixtureCreateRequest());
            Assert.That(fresh.FixtureId, Is.Not.EqualTo(firstFixtureId).And.Not.EqualTo(secondFixtureId));
            Assert.That(fresh.DisplayName, Is.EqualTo("Fixture#3"));

            var recoveredFirst = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version),
                new AutomationProjectFixtureCreateRequest(DisplayName: "Recover first", RecoveryFixtureId: firstFixtureId));
            var recoveredSecond = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version),
                new AutomationProjectFixtureCreateRequest(DisplayName: "Recover second", RecoveryFixtureId: secondFixtureId));
            Assert.That(recoveredFirst.FixtureId, Is.EqualTo(firstFixtureId));
            Assert.That(recoveredSecond.FixtureId, Is.EqualTo(secondFixtureId));
            await harness.FixturesClient.Received(3).AddFixtureAsync(project.ProjectId, project.LatestActiveVersion.ToString(),
                Arg.Any<TestFixture>());
            Assert.That(remoteReferences.Fixtures.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(3));
            Assert.That((await harness.Service.ListFixturesAsync(project.ProjectId, project.LatestActiveVersion.Version)).Items,
                Has.Count.EqualTo(3));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task PartialFixtureDeletionResumesAfterRemoteDeleteWithoutLeavingMembership()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-delete-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            harness.Settings.IsOfflineMode = false;
            var versionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion);
            var remoteReferences = harness.Serializer.Deserialize<ProjectReferences>(Path.Combine(versionDirectory,
                Constants.ReferencesFileName));
            remoteReferences.ControlReferences.Add(new ControlReference("other-app", "other-control", new Version(3, 2)));
            remoteReferences.PrefabReferences.Add(new PrefabReference("other-app", "other-prefab"));
            remoteReferences.EditorReferences.CommonEditorReferences.Add("retained-common.dll");
            remoteReferences.TestDataSources.Add(new KeyCollectionPair<string>("retained-data")
            {
                Collection = new List<string> { "data-source-1" }
            });
            harness.ReferencesClient.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.ToString())
                .Returns(_ => Task.FromResult(remoteReferences));
            var remoteFixtures = new Dictionary<string, TestFixture>();
            harness.FixturesClient.GetByIdIfExistsAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
                .Returns(call => Task.FromResult(remoteFixtures.TryGetValue(call.ArgAt<string>(2), out var fixture) ? fixture : null));
            harness.FixturesClient.GetByIdAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
                .Returns(call => Task.FromResult(remoteFixtures[call.ArgAt<string>(2)]));
            harness.FixturesClient.AddFixtureAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<TestFixture>())
                .Returns(call =>
                {
                    var fixture = call.Arg<TestFixture>();
                    remoteFixtures.Add(fixture.FixtureId, fixture);
                    remoteReferences.Fixtures.Add(fixture.FixtureId);
                    return Task.FromResult(fixture);
                });
            harness.ProjectFilesClient.AddProjectDataFile(Arg.Any<ProjectDataFile>(), Arg.Any<string>())
                .Returns(Task.CompletedTask);
            var failAfterRemoteDelete = true;
            harness.FixturesClient.DeleteFixtureAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
                .Returns(call =>
                {
                    remoteFixtures.Remove(call.ArgAt<string>(2));
                    remoteReferences.Fixtures.Remove(call.ArgAt<string>(2));
                    if (failAfterRemoteDelete)
                    {
                        failAfterRemoteDelete = false;
                        return Task.FromException(new IOException("remote delete response was interrupted"));
                    }
                    return Task.CompletedTask;
                });
            harness.Service = CreateFixtureService(harness);

            var initialRevision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);
            var unrelatedFixture = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                initialRevision, new AutomationProjectFixtureCreateRequest(DisplayName: "Keep this fixture"));
            var localReferences = harness.Serializer.Deserialize<ProjectReferences>(Path.Combine(versionDirectory,
                Constants.ReferencesFileName));
            Assert.That(localReferences.Fixtures, Does.Contain(unrelatedFixture.FixtureId));
            Assert.That(localReferences.ControlReferences.Single().ControlId, Is.EqualTo("other-control"));
            Assert.That(localReferences.PrefabReferences.Single().PrefabId, Is.EqualTo("other-prefab"));
            Assert.That(localReferences.EditorReferences.CommonEditorReferences, Does.Contain("retained-common.dll"));
            Assert.That(localReferences.TestDataSources["retained-data"].Collection, Does.Contain("data-source-1"));
            var created = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                unrelatedFixture.Revision, new AutomationProjectFixtureCreateRequest(DisplayName: "Delete recovery"));
            var createdFixturePath = Path.Combine(versionDirectory, Constants.TestCasesDirectory, created.FixtureId,
                $"{created.FixtureId}.fixture");
            var populatedFixture = harness.Serializer.Deserialize<TestFixture>(createdFixturePath);
            populatedFixture.TestCases.Add("owned-test");
            harness.Serializer.Serialize(createdFixturePath, populatedFixture);
            Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(createdFixturePath)!, "owned-test"));
            var deleteRevision = (await harness.Service.GetFixtureAsync(project.ProjectId,
                project.LatestActiveVersion.Version, created.FixtureId)).Revision;
            var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.DeleteFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    deleteRevision, created.FixtureId, confirmDeleteOwnedTests: true));
            Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.FixturePartialFailure));
            Assert.That(failure.EntityId, Is.EqualTo(created.FixtureId));
            Assert.That(remoteFixtures.ContainsKey(created.FixtureId), Is.False);

            var retryRevision = failure.CurrentRevision!;
            await harness.Service.DeleteFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                retryRevision, created.FixtureId, confirmDeleteOwnedTests: false);
            Assert.That(remoteReferences.Fixtures, Does.Not.Contain(created.FixtureId));
            Assert.That(remoteReferences.Fixtures, Does.Contain(unrelatedFixture.FixtureId));
            var localAfterRetry = harness.Serializer.Deserialize<ProjectReferences>(Path.Combine(versionDirectory,
                Constants.ReferencesFileName));
            Assert.That(localAfterRetry.Fixtures, Does.Not.Contain(created.FixtureId));
            Assert.That(localAfterRetry.Fixtures, Does.Contain(unrelatedFixture.FixtureId));
            Assert.That(localAfterRetry.ControlReferences.Single().ControlId, Is.EqualTo("other-control"));
            Assert.That(Directory.Exists(Path.Combine(versionDirectory, Constants.TestCasesDirectory, created.FixtureId)), Is.False);
            await harness.FixturesClient.Received(1).DeleteFixtureAsync(project.ProjectId,
                project.LatestActiveVersion.ToString(), created.FixtureId);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task ClosedTargetFixtureCreationLeavesAnotherDirtySessionUntouched()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-closed-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root, projectCount: 2);
            var project = harness.Projects[0];
            var editor = Substitute.For<IAutomationEditor>();
            editor.CurrentProject.Returns(harness.Projects[1]);
            editor.CurrentVersion.Returns(harness.Projects[1].LatestActiveVersion);
            editor.HasUnsavedChanges.Returns(true);
            var registry = new DesignerAutomationProjectSessionRegistry();
            registry.Attach(() => new[] { editor });
            var platform = Substitute.For<IPlatformProvider>();
            platform.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
            var management = new DesignerAutomationProjectManagementService(harness.Catalog, registry,
                Substitute.For<IAutomationProjectCreationService>(), Substitute.For<IHome>(), platform,
                harness.Coordinator, Substitute.For<IAutomationProjectReferenceService>(), harness.Service);
            var revision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);

            var created = await management.CreateTestFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                revision, new AutomationProjectFixtureCreateRequest(DisplayName: "Closed project fixture"));

            Assert.That(created.Warning, Is.Null);
            await editor.DidNotReceive().SaveProjectAsync();
            await editor.DidNotReceive().ApplyPersistedFixtureChangeAsync(Arg.Any<TestFixture>(), Arg.Any<bool>(),
                Arg.Any<ProjectReferences>());
            Assert.That(editor.HasUnsavedChanges, Is.True);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task DirtyTargetAppearingWhileWaitingForVersionLockRejectsFixtureUpdate()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-lock-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            var revision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);
            var fixture = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                revision, new AutomationProjectFixtureCreateRequest(DisplayName: "Lock guarded"));
            var editor = Substitute.For<IAutomationEditor>();
            editor.CurrentProject.Returns(project);
            editor.CurrentVersion.Returns(project.LatestActiveVersion);
            var isDirty = false;
            editor.HasUnsavedFixtureChanges(fixture.FixtureId).Returns(_ => isDirty);
            editor.IsFixtureBeingEdited(fixture.FixtureId).Returns(false);
            var management = CreateManagementService(harness, editor);
            var fixtureRevision = (await harness.Service.GetFixtureAsync(project.ProjectId,
                project.LatestActiveVersion.Version, fixture.FixtureId)).Revision;
            var lockEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lockTask = harness.Coordinator.ExecuteAsync(project.ProjectId, project.LatestActiveVersion.Version, async () =>
            {
                lockEntered.SetResult();
                await releaseLock.Task;
                return true;
            });
            await lockEntered.Task;

            var updateTask = management.UpdateTestFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                fixtureRevision, fixture.FixtureId, new AutomationProjectFixtureUpdateRequest(Description: "must not save"));
            isDirty = true;
            releaseLock.SetResult();
            await lockTask;

            var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () => await updateTask);
            Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnsavedFixtureConflict));
            Assert.That((await harness.Service.GetFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                fixture.FixtureId)).Description, Is.Null);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task DirtinessDuringPersistenceDefersCommittedRefreshAndPreservesEditor()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-refresh-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            var revision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);
            var fixture = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                revision, new AutomationProjectFixtureCreateRequest(DisplayName: "Commit then defer"));
            harness.Settings.IsOfflineMode = false;
            var versionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion);
            var remoteReferences = harness.Serializer.Deserialize<ProjectReferences>(Path.Combine(versionDirectory,
                Constants.ReferencesFileName));
            harness.ReferencesClient.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.ToString())
                .Returns(_ => Task.FromResult(remoteReferences));
            var fixturePath = Path.Combine(versionDirectory, Constants.TestCasesDirectory, fixture.FixtureId,
                $"{fixture.FixtureId}.fixture");
            TestFixture? remoteFixture = harness.Serializer.Deserialize<TestFixture>(fixturePath);
            var updateEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowUpdateReturn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.FixturesClient.GetByIdAsync(project.ProjectId, project.LatestActiveVersion.ToString(), fixture.FixtureId)
                .Returns(_ => Task.FromResult(remoteFixture!));
            harness.FixturesClient.UpdateFixtureAsync(project.ProjectId, project.LatestActiveVersion.ToString(), Arg.Any<TestFixture>())
                .Returns(async call =>
                {
                    remoteFixture = call.Arg<TestFixture>();
                    updateEntered.SetResult();
                    await allowUpdateReturn.Task;
                    return remoteFixture;
                });
            harness.Service = CreateFixtureService(harness);
            var fixtureRevision = (await harness.Service.GetFixtureAsync(project.ProjectId,
                project.LatestActiveVersion.Version, fixture.FixtureId)).Revision;

            var editor = Substitute.For<IAutomationEditor>();
            editor.CurrentProject.Returns(project);
            editor.CurrentVersion.Returns(project.LatestActiveVersion);
            var isDirty = false;
            editor.HasUnsavedFixtureChanges(fixture.FixtureId).Returns(_ => isDirty);
            editor.IsFixtureBeingEdited(fixture.FixtureId).Returns(false);
            editor.ApplyPersistedFixtureChangeAsync(Arg.Any<TestFixture>(), Arg.Any<bool>(), Arg.Any<ProjectReferences>())
                .Returns(Task.CompletedTask);
            var management = CreateManagementService(harness, editor);

            var updateTask = management.UpdateTestFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                fixtureRevision, fixture.FixtureId, new AutomationProjectFixtureUpdateRequest(Description: "committed"));
            await updateEntered.Task;
            isDirty = true;
            allowUpdateReturn.SetResult();
            var result = await updateTask;

            Assert.That(result.Description, Is.EqualTo("committed"));
            Assert.That(result.Warning, Does.Contain("refresh was deferred"));
            Assert.That((await harness.Service.GetFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                fixture.FixtureId)).Description, Is.EqualTo("committed"));
            await editor.DidNotReceive().ApplyPersistedFixtureChangeAsync(Arg.Any<TestFixture>(), Arg.Any<bool>(),
                Arg.Any<ProjectReferences>());
            Assert.That(isDirty, Is.True);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task OpenTargetRefreshAdoptsAuthoritativeMembershipSnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-open-membership-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            var versionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion);
            var referencePath = Path.Combine(versionDirectory, Constants.ReferencesFileName);
            var references = harness.Serializer.Deserialize<ProjectReferences>(referencePath);
            references.ControlReferences.Add(new ControlReference("retained-app", "retained-control", new Version(4, 0)));
            harness.Serializer.Serialize(referencePath, references);
            var editor = Substitute.For<IAutomationEditor>();
            editor.CurrentProject.Returns(project);
            editor.CurrentVersion.Returns(project.LatestActiveVersion);
            editor.ApplyPersistedFixtureChangeAsync(Arg.Any<TestFixture>(), Arg.Any<bool>(), Arg.Any<ProjectReferences>())
                .Returns(Task.CompletedTask);
            var management = CreateManagementService(harness, editor);
            var revision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);

            var created = await management.CreateTestFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                revision, new AutomationProjectFixtureCreateRequest(DisplayName: "Open refresh"));

            Assert.That(created.Warning, Is.Null);
            var referenceService = new AutomationProjectReferenceService(harness.Catalog, harness.Persistence,
                harness.ReferenceManagerFactory, Substitute.For<IAutomationControlVersionCatalog>(), harness.Coordinator,
                harness.Serializer, harness.Settings);
            var referenceRevision = await referenceService.GetReferencesAsync(project.ProjectId,
                project.LatestActiveVersion.Version);
            Assert.That(created.Revision, Is.EqualTo(referenceRevision.Revision));
            await editor.Received(1).ApplyPersistedFixtureChangeAsync(
                Arg.Is<TestFixture>(item => item.FixtureId == created.FixtureId), false,
                Arg.Is<ProjectReferences>(snapshot => snapshot.Fixtures.Contains(created.FixtureId) &&
                    snapshot.ControlReferences.Any(reference => reference.ControlId == "retained-control")));
            var localReferences = harness.Serializer.Deserialize<ProjectReferences>(referencePath);
            Assert.That(localReferences.Fixtures, Does.Contain(created.FixtureId));
            Assert.That(localReferences.ControlReferences.Single().ControlId, Is.EqualTo("retained-control"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task RemoteFixtureMetadataChangeInvalidatesUpdateAndDeleteTokens()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-remote-revision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            var createRevision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);
            var created = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                createRevision, new AutomationProjectFixtureCreateRequest(DisplayName: "Remote revision"));
            var versionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion);
            var localReferences = harness.Serializer.Deserialize<ProjectReferences>(Path.Combine(versionDirectory,
                Constants.ReferencesFileName));
            var remoteFixture = harness.Serializer.Deserialize<TestFixture>(Path.Combine(versionDirectory,
                Constants.TestCasesDirectory, created.FixtureId, $"{created.FixtureId}.fixture"));
            harness.Settings.IsOfflineMode = false;
            harness.ReferencesClient.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.ToString())
                .Returns(_ => Task.FromResult(localReferences));
            harness.FixturesClient.GetByIdAsync(project.ProjectId, project.LatestActiveVersion.ToString(), created.FixtureId)
                .Returns(_ => Task.FromResult(remoteFixture));
            harness.FixturesClient.GetByIdIfExistsAsync(project.ProjectId, project.LatestActiveVersion.ToString(), created.FixtureId)
                .Returns(_ => Task.FromResult(remoteFixture));
            harness.Service = CreateFixtureService(harness);

            var read = await harness.Service.GetFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                created.FixtureId);
            remoteFixture.Description = "external edit without reference change";
            var originalLocalBytes = await File.ReadAllBytesAsync(Path.Combine(versionDirectory, Constants.TestCasesDirectory,
                created.FixtureId, $"{created.FixtureId}.fixture"));

            var updateConflict = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.UpdateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    read.Revision, created.FixtureId, new AutomationProjectFixtureUpdateRequest(Category: "Updated")));
            Assert.That(updateConflict!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));
            var deleteConflict = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await harness.Service.DeleteFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                    read.Revision, created.FixtureId, confirmDeleteOwnedTests: false));
            Assert.That(deleteConflict!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));
            await harness.FixturesClient.DidNotReceive().UpdateFixtureAsync(project.ProjectId,
                project.LatestActiveVersion.ToString(), Arg.Any<TestFixture>());
            await harness.FixturesClient.DidNotReceive().DeleteFixtureAsync(project.ProjectId,
                project.LatestActiveVersion.ToString(), created.FixtureId);
            Assert.That(await File.ReadAllBytesAsync(Path.Combine(versionDirectory, Constants.TestCasesDirectory,
                created.FixtureId, $"{created.FixtureId}.fixture")), Is.EqualTo(originalLocalBytes));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task UpdateReadbackFailureAfterPersistenceReturnsCommittedWarningWithoutRollback()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-fixture-readback-failure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var harness = await CreateHarnessAsync(root);
            var project = harness.Projects[0];
            var createRevision = await GetRevisionAsync(harness, project, project.LatestActiveVersion.Version);
            var created = await harness.Service.CreateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                createRevision, new AutomationProjectFixtureCreateRequest(DisplayName: "Readback failure"));
            var versionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion);
            var references = harness.Serializer.Deserialize<ProjectReferences>(Path.Combine(versionDirectory,
                Constants.ReferencesFileName));
            var fixturePath = Path.Combine(versionDirectory, Constants.TestCasesDirectory, created.FixtureId,
                $"{created.FixtureId}.fixture");
            TestFixture remoteFixture = harness.Serializer.Deserialize<TestFixture>(fixturePath);
            harness.Settings.IsOfflineMode = false;
            var referenceReads = 0;
            harness.ReferencesClient.GetProjectReferencesAsync(project.ProjectId, project.LatestActiveVersion.ToString())
                .Returns(_ =>
                {
                    referenceReads++;
                    return referenceReads == 1
                        ? Task.FromResult(references)
                        : Task.FromException<ProjectReferences>(new IOException("post-write references read failed"));
                });
            harness.FixturesClient.GetByIdAsync(project.ProjectId, project.LatestActiveVersion.ToString(), created.FixtureId)
                .Returns(_ => Task.FromResult(remoteFixture));
            harness.FixturesClient.UpdateFixtureAsync(project.ProjectId, project.LatestActiveVersion.ToString(), Arg.Any<TestFixture>())
                .Returns(call =>
                {
                    remoteFixture = call.Arg<TestFixture>();
                    return Task.FromResult(remoteFixture);
                });
            harness.Service = CreateFixtureService(harness);
            var read = await harness.Service.GetFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                created.FixtureId);
            referenceReads = 0;

            var updated = await harness.Service.UpdateFixtureAsync(project.ProjectId, project.LatestActiveVersion.Version,
                read.Revision, created.FixtureId, new AutomationProjectFixtureUpdateRequest(Description: "committed"));

            Assert.That(updated.Description, Is.EqualTo("committed"));
            Assert.That(updated.Revision, Is.Empty);
            Assert.That(updated.Warning, Does.Contain("post-write revision readback failed"));
            Assert.That(remoteFixture.Description, Is.EqualTo("committed"));
            Assert.That(harness.Serializer.Deserialize<TestFixture>(fixturePath).Description, Is.EqualTo("committed"));
            await harness.FixturesClient.Received(1).UpdateFixtureAsync(project.ProjectId,
                project.LatestActiveVersion.ToString(), Arg.Any<TestFixture>());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static async Task<Harness> CreateHarnessAsync(string root, int projectCount = 1)
    {
        var settings = new ApplicationSettings
        {
            AutomationDirectory = Path.Combine(root, "Automations"),
            IsOfflineMode = true,
            PostDelay = 19,
            DelayFactor = 7
        };
        Directory.CreateDirectory(settings.AutomationDirectory);
        var fileSystem = new ApplicationFileSystem(settings);
        var serializer = new JsonSerializer();
        var referencesClient = Substitute.For<IReferencesRepositoryClient>();
        var projectFilesClient = Substitute.For<IProjectFilesRepositoryClient>();
        var fixturesClient = Substitute.For<IFixturesRepositoryClient>();
        var persistence = new ProjectDataManager(serializer, Substitute.For<IAutomationsRepositoryClient>(), referencesClient,
            projectFilesClient, fileSystem, settings);
        var referenceManagerFactory = new ReferenceManagerFactory(settings, referencesClient);
        var generator = Substitute.For<ICodeGenerator>();
        var classGenerator = Substitute.For<IClassGenerator>();
        classGenerator.GetGeneratedCode().Returns("public class ProcessDataModel { }");
        generator.CreateClassGenerator(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IEnumerable<string>>()).Returns(classGenerator);
        var creationService = new AutomationProjectCreationService(new AutomationProjectCatalog(persistence), serializer,
            persistence, fileSystem, generator, referenceManagerFactory, settings);
        var projects = new List<AutomationProject>();
        for (var index = 0; index < projectCount; index++)
        {
            projects.Add(await creationService.CreateProjectAsync(index == 0 ? "Fixture Project" : "Other Fixture Project"));
        }
        var testsClient = Substitute.For<ITestsRepositoryClient>();
        var testDataRepository = Substitute.For<ITestDataRepositoryClient>();
        var assetsFactory = new DataManagerFactory(settings, fileSystem, serializer, projectFilesClient, fixturesClient,
            testsClient, testDataRepository);
        var harness = new Harness(settings, fileSystem, serializer, persistence, referencesClient, projectFilesClient,
            fixturesClient, testsClient, testDataRepository, assetsFactory, referenceManagerFactory, new AutomationProjectCatalog(persistence),
            new AutomationProjectWriteCoordinator(), projects);
        harness.Service = CreateFixtureService(harness);
        harness.TestCaseService = CreateTestCaseService(harness);
        return harness;
    }

    private static IAutomationProjectFixtureService CreateFixtureService(Harness harness)
    {
        return new AutomationProjectFixtureService(harness.Catalog, harness.Persistence, harness.AssetsFactory,
            harness.ReferenceManagerFactory, harness.Serializer, harness.FileSystem, harness.Settings, harness.Coordinator);
    }

    private static IAutomationProjectTestCaseService CreateTestCaseService(Harness harness)
    {
        return new AutomationProjectTestCaseService(harness.Catalog, harness.Persistence, harness.AssetsFactory,
            harness.Serializer, harness.FileSystem, harness.Settings, harness.Coordinator, harness.TestDataRepository);
    }

    private static async Task<string> GetRevisionAsync(Harness harness, AutomationProject project, Version version) =>
        (await harness.Service.ListFixturesAsync(project.ProjectId, version)).Revision;

    private static void SaveAssignableSources(Harness harness, AutomationProject project, params string[] sourceIds)
    {
        var versionDirectory = harness.FileSystem.GetAutomationProjectWorkingDirectory(project, project.LatestActiveVersion);
        var referencesPath = Path.Combine(versionDirectory, Constants.ReferencesFileName);
        var references = File.Exists(referencesPath)
            ? harness.Serializer.Deserialize<ProjectReferences>(referencesPath)
            : new ProjectReferences();
        var group = references.TestDataSources.FirstOrDefault();
        if (group == null)
        {
            group = new Pixel.Automation.Core.Models.KeyCollectionPair<string>("Default");
            references.TestDataSources.Add(group);
        }
        foreach (var sourceId in sourceIds)
        {
            if (!group.Collection.Contains(sourceId, StringComparer.Ordinal)) group.Collection.Add(sourceId);
            var source = new TestDataSource
            {
                DataSourceId = sourceId,
                Name = sourceId == "empty-source" ? "Empty Data Source" : sourceId,
                ScriptFile = $"TestData/{sourceId}.csx",
                DataSource = DataSource.Code,
                MetaData = new DataSourceConfiguration
                { TargetTypeName = sourceId == "empty-source" ? "EmptyModel" : "Example.Row" }
            };
            harness.Serializer.Serialize(Path.Combine(versionDirectory, Constants.TestDataDirectory, $"{sourceId}.dat"), source);
        }
        harness.Serializer.Serialize(referencesPath, references);
    }

    private static DesignerAutomationProjectManagementService CreateManagementService(Harness harness,
        IAutomationEditor? editor = null)
    {
        var registry = new DesignerAutomationProjectSessionRegistry();
        registry.Attach(() => editor == null ? Array.Empty<IAutomationEditor>() : new[] { editor });
        var platform = Substitute.For<IPlatformProvider>();
        platform.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        return new DesignerAutomationProjectManagementService(harness.Catalog, registry,
            Substitute.For<IAutomationProjectCreationService>(), Substitute.For<IHome>(), platform,
            harness.Coordinator, Substitute.For<IAutomationProjectReferenceService>(), harness.Service, harness.TestCaseService,
            dataSourceService: null);
    }

    private sealed class Harness
    {
        public Harness(ApplicationSettings settings, ApplicationFileSystem fileSystem, JsonSerializer serializer,
            ProjectDataManager persistence, IReferencesRepositoryClient referencesClient,
            IProjectFilesRepositoryClient projectFilesClient, IFixturesRepositoryClient fixturesClient,
            ITestsRepositoryClient testsClient, ITestDataRepositoryClient testDataRepository,
            IDataManagerFactory assetsFactory,
            IReferenceManagerFactory referenceManagerFactory, AutomationProjectCatalog catalog,
            AutomationProjectWriteCoordinator coordinator, IReadOnlyList<AutomationProject> projects)
        {
            Settings = settings;
            FileSystem = fileSystem;
            Serializer = serializer;
            Persistence = persistence;
            ReferencesClient = referencesClient;
            ProjectFilesClient = projectFilesClient;
            FixturesClient = fixturesClient;
            TestsClient = testsClient;
            TestDataRepository = testDataRepository;
            AssetsFactory = assetsFactory;
            ReferenceManagerFactory = referenceManagerFactory;
            Catalog = catalog;
            Coordinator = coordinator;
            Projects = projects;
        }

        public ApplicationSettings Settings { get; }
        public ApplicationFileSystem FileSystem { get; }
        public JsonSerializer Serializer { get; }
        public ProjectDataManager Persistence { get; }
        public IReferencesRepositoryClient ReferencesClient { get; }
        public IProjectFilesRepositoryClient ProjectFilesClient { get; }
        public IFixturesRepositoryClient FixturesClient { get; }
        public ITestsRepositoryClient TestsClient { get; }
        public ITestDataRepositoryClient TestDataRepository { get; }
        public IDataManagerFactory AssetsFactory { get; }
        public IReferenceManagerFactory ReferenceManagerFactory { get; }
        public AutomationProjectCatalog Catalog { get; }
        public AutomationProjectWriteCoordinator Coordinator { get; }
        public IReadOnlyList<AutomationProject> Projects { get; }
        public IAutomationProjectFixtureService Service { get; set; } = null!;
        public IAutomationProjectTestCaseService TestCaseService { get; set; } = null!;
    }
}
