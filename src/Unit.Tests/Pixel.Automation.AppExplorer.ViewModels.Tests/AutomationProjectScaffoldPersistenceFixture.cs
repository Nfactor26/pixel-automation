using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Projects;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Persistence.Services.Client.Models;
using Pixel.Scripting.Editor.Core.Contracts;
using Pixel.Automation.RunTime.Serialization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
[NonParallelizable]
public sealed class AutomationProjectScaffoldPersistenceFixture
{
    [Test]
    public async Task ScaffoldIsReadableByFreshCatalogAndTempChangesDoNotInvalidateRevision()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-project-scaffold-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var settings = new ApplicationSettings { AutomationDirectory = Path.Combine(root, "Automations"), IsOfflineMode = true };
            Directory.CreateDirectory(settings.AutomationDirectory);
            var fileSystem = new ApplicationFileSystem(settings);
            var serializer = new JsonSerializer();
            var codeGenerator = Substitute.For<ICodeGenerator>();
            var classGenerator = Substitute.For<IClassGenerator>();
            classGenerator.GetGeneratedCode().Returns("namespace ScaffoldProject { public class ProcessDataModel { } }");
            codeGenerator.CreateClassGenerator(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IEnumerable<string>>())
                .Returns(classGenerator);
            var persistence = CreatePersistence(serializer, fileSystem, settings);
            var creationService = new AutomationProjectCreationService(new AutomationProjectCatalog(persistence),
                serializer, persistence, fileSystem, codeGenerator);
            var project = await creationService.CreateProjectAsync("Scaffold project");
            var version = project.LatestActiveVersion;

            var processFile = Path.Combine(fileSystem.GetAutomationProjectWorkingDirectory(project, version), Constants.AutomationProcessFileName);
            var versionDirectory = fileSystem.GetAutomationProjectWorkingDirectory(project, version);
            Assert.That(File.Exists(processFile), Is.True);
            Assert.That(File.Exists(Path.Combine(versionDirectory, Constants.DataModelDirectory,
                $"{Constants.AutomationProcessDataModelName}.cs")), Is.True);
            Assert.That(File.Exists(Path.Combine(versionDirectory, Constants.ScriptsDirectory,
                Constants.InitializeEnvironmentScript)), Is.True);
            Assert.That(serializer.Deserialize<Entity>(processFile).Components, Has.Count.EqualTo(3));
            var freshCatalog = new AutomationProjectCatalog(CreatePersistence(serializer, fileSystem, settings));
            var detail = freshCatalog.GetProjectVersion(project.ProjectId, version.Version);
            Assert.That(detail.Project.ProjectId, Is.EqualTo(project.ProjectId));

            var revisionBeforeTemp = persistence.GetProjectVersionRevision(project.ProjectId, version);
            var tempDirectory = Path.Combine(fileSystem.GetAutomationProjectWorkingDirectory(project, version), Constants.TemporaryDirectory);
            Directory.CreateDirectory(tempDirectory);
            await File.WriteAllTextAsync(Path.Combine(tempDirectory, "GeneratedSession.dll"), "generated");
            Assert.That(persistence.GetProjectVersionRevision(project.ProjectId, version), Is.EqualTo(revisionBeforeTemp));

            await File.AppendAllTextAsync(processFile, " ");
            Assert.That(persistence.GetProjectVersionRevision(project.ProjectId, version), Is.Not.EqualTo(revisionBeforeTemp));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    public async Task PartialScaffoldUploadCanBeRecoveredByIdempotentPersistenceReplay()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-project-scaffold-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var settings = new ApplicationSettings { AutomationDirectory = Path.Combine(root, "Automations"), IsOfflineMode = false };
            Directory.CreateDirectory(settings.AutomationDirectory);
            var fileSystem = new ApplicationFileSystem(settings);
            var serializer = new JsonSerializer();
            var filesClient = Substitute.For<IProjectFilesRepositoryClient>();
            var failFirstUpload = true;
            filesClient.AddProjectDataFile(Arg.Any<ProjectDataFile>(), Arg.Any<string>()).Returns(call =>
            {
                if (failFirstUpload)
                {
                    failFirstUpload = false;
                    return Task.FromException(new IOException("initial upload failed"));
                }
                return Task.CompletedTask;
            });
            var persistence = new ProjectDataManager(serializer, Substitute.For<IAutomationsRepositoryClient>(),
                Substitute.For<IReferencesRepositoryClient>(), filesClient, fileSystem, settings);
            var codeGenerator = Substitute.For<ICodeGenerator>();
            var classGenerator = Substitute.For<IClassGenerator>();
            classGenerator.GetGeneratedCode().Returns("namespace RecoverProject { public class ProcessDataModel { } }");
            codeGenerator.CreateClassGenerator(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IEnumerable<string>>())
                .Returns(classGenerator);
            var creationService = new AutomationProjectCreationService(new AutomationProjectCatalog(persistence),
                serializer, persistence, fileSystem, codeGenerator);

            var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
                await creationService.CreateProjectAsync("Recover project"));
            Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.ScaffoldPartialFailure));
            var project = persistence.GetAllProjects().Single();
            var version = project.LatestActiveVersion;
            Assert.That(File.Exists(Path.Combine(fileSystem.GetAutomationProjectWorkingDirectory(project, version),
                ".initial-scaffold.pending")), Is.True);

            Assert.That(await creationService.RecoverInitialScaffoldAsync(project.ProjectId, version.Version), Is.True);
            Assert.That(await creationService.RecoverInitialScaffoldAsync(project.ProjectId, version.Version), Is.False);
            Assert.That(File.Exists(Path.Combine(fileSystem.GetAutomationProjectWorkingDirectory(project, version),
                ".initial-scaffold.pending")), Is.False);
            await filesClient.Received(2).AddProjectDataFile(Arg.Is<ProjectDataFile>(file =>
                file.ProjectId == project.ProjectId && file.FileName == Constants.AutomationProcessFileName), Arg.Any<string>());
            await filesClient.Received(1).AddProjectDataFile(Arg.Is<ProjectDataFile>(file =>
                file.ProjectId == project.ProjectId && file.FileName == $"{Constants.AutomationProcessDataModelName}.cs"), Arg.Any<string>());
            await filesClient.Received(1).AddProjectDataFile(Arg.Is<ProjectDataFile>(file =>
                file.ProjectId == project.ProjectId && file.FileName == Constants.InitializeEnvironmentScript), Arg.Any<string>());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    public async Task ReadProjectReferencesReturnsNewPersistedMembershipInsteadOfTheLoadedSnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-project-references-reload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var settings = new ApplicationSettings { AutomationDirectory = Path.Combine(root, "Automations"), IsOfflineMode = true };
            var fileSystem = new ApplicationFileSystem(settings);
            var serializer = new JsonSerializer();
            var project = new AutomationProject { ProjectId = "references-project", Name = "References project", Namespace = "ReferencesProject" };
            var version = new VersionInfo(new Version(1, 0, 0, 0));
            var workingDirectory = fileSystem.GetAutomationProjectWorkingDirectory(project, version);
            Directory.CreateDirectory(workingDirectory);
            var referencesFile = Path.Combine(workingDirectory, Constants.ReferencesFileName);
            var originalReferences = new ProjectReferences();
            originalReferences.Fixtures.Add("fixture-before");
            originalReferences.TestDataSources.Add(new KeyCollectionPair<string>("Group") { Collection = { "source-before" } });
            serializer.Serialize(referencesFile, originalReferences);

            var persistence = CreatePersistence(serializer, fileSystem, settings);
            var referencesReadAtEditorLoad = await persistence.ReadProjectReferencesAsync(project, version);
            var changedPersistedReferences = new ProjectReferences();
            changedPersistedReferences.Fixtures.Add("fixture-after");
            changedPersistedReferences.TestDataSources.Add(new KeyCollectionPair<string>("Group") { Collection = { "source-after" } });
            serializer.Serialize(referencesFile, changedPersistedReferences);

            var referencesReadForReload = await persistence.ReadProjectReferencesAsync(project, version);
            Assert.That(referencesReadAtEditorLoad.Fixtures, Is.EqualTo(new[] { "fixture-before" }));
            Assert.That(referencesReadForReload.Fixtures, Is.EqualTo(new[] { "fixture-after" }));
            Assert.That(referencesReadForReload.TestDataSources["Group"].Collection, Is.EqualTo(new[] { "source-after" }));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static ProjectDataManager CreatePersistence(ISerializer serializer, IApplicationFileSystem fileSystem,
        ApplicationSettings settings) => new(serializer, Substitute.For<IAutomationsRepositoryClient>(),
        Substitute.For<IReferencesRepositoryClient>(), Substitute.For<IProjectFilesRepositoryClient>(), fileSystem, settings);
}
