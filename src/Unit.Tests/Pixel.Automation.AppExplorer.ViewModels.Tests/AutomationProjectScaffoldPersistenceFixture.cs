using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Projects;
using Pixel.Automation.Reference.Manager;
using Pixel.Automation.Reference.Manager.Contracts;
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
            var settings = new ApplicationSettings { AutomationDirectory = Path.Combine(root, "Automations"), IsOfflineMode = true,
                WhiteListedReferences = new[] { "default-reference" } };
            Directory.CreateDirectory(settings.AutomationDirectory);
            var fileSystem = new ApplicationFileSystem(settings);
            var serializer = new JsonSerializer();
            var codeGenerator = Substitute.For<ICodeGenerator>();
            var classGenerator = Substitute.For<IClassGenerator>();
            classGenerator.GetGeneratedCode().Returns("namespace ScaffoldProject { public class ProcessDataModel { } }");
            codeGenerator.CreateClassGenerator(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IEnumerable<string>>())
                .Returns(classGenerator);
            var persistence = CreatePersistence(serializer, fileSystem, settings);
            var referenceManagerFactory = new ReferenceManagerFactory(settings, Substitute.For<IReferencesRepositoryClient>());
            var creationService = new AutomationProjectCreationService(new AutomationProjectCatalog(persistence),
                serializer, persistence, fileSystem, codeGenerator, referenceManagerFactory, settings);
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

            var referenceFileSystem = new ProjectFileSystem(serializer, settings);
            referenceFileSystem.Initialize(project, version);
            var initialReferences = referenceManagerFactory.CreateReferenceManager(project.ProjectId, version.ToString(),
                referenceFileSystem);
            Assert.That(initialReferences.GetWhiteListedReferences(), Is.EqualTo(new[] { "default-reference" }));

            var clearedReferences = (EditorReferences)initialReferences.GetEditorReferences().Clone();
            clearedReferences.WhiteListedReferences = new List<string>();
            await initialReferences.SetEditorReferencesAsync(clearedReferences);
            var reopenedReferences = referenceManagerFactory.CreateReferenceManager(project.ProjectId, version.ToString(),
                referenceFileSystem);
            Assert.That(reopenedReferences.GetWhiteListedReferences(), Is.Empty);

            var customReferences = new ProjectReferences();
            customReferences.EditorReferences.WhiteListedReferences = new List<string> { "custom-one", "custom-two" };
            serializer.Serialize(referenceFileSystem.ReferencesFile, customReferences);
            var customReopenedReferences = referenceManagerFactory.CreateReferenceManager(project.ProjectId, version.ToString(),
                referenceFileSystem);
            Assert.That(customReopenedReferences.GetWhiteListedReferences(), Is.EqualTo(new[] { "custom-one", "custom-two" }));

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
            var referencesClient = Substitute.For<IReferencesRepositoryClient>();
            ProjectReferences remoteReferences = null;
            referencesClient.GetProjectReferencesIfExistsAsync(Arg.Any<string>(), Arg.Any<string>())
                .Returns(_ => Task.FromResult(remoteReferences));
            referencesClient.AddProjectReferencesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ProjectReferences>())
                .Returns(call =>
                {
                    remoteReferences = call.Arg<ProjectReferences>();
                    return Task.FromResult(remoteReferences);
                });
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
                referencesClient, filesClient, fileSystem, settings);
            var codeGenerator = Substitute.For<ICodeGenerator>();
            var classGenerator = Substitute.For<IClassGenerator>();
            classGenerator.GetGeneratedCode().Returns("namespace RecoverProject { public class ProcessDataModel { } }");
            codeGenerator.CreateClassGenerator(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IEnumerable<string>>())
                .Returns(classGenerator);
            var creationService = new AutomationProjectCreationService(new AutomationProjectCatalog(persistence),
                serializer, persistence, fileSystem, codeGenerator,
                new ReferenceManagerFactory(settings, referencesClient), settings);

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
            await referencesClient.Received(1).AddProjectReferencesAsync(project.ProjectId, version.ToString(),
                Arg.Any<ProjectReferences>());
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
    public async Task ProjectCreationWaitsForInitialReferencesAndRecoveryRetriesTheSeededSnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-project-reference-registration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var settings = new ApplicationSettings
            {
                AutomationDirectory = Path.Combine(root, "Automations"),
                IsOfflineMode = false,
                WhiteListedReferences = new[] { "seeded-default", "another-default" }
            };
            Directory.CreateDirectory(settings.AutomationDirectory);
            var fileSystem = new ApplicationFileSystem(settings);
            var serializer = new JsonSerializer();
            ProjectReferences remoteReferences = null;
            var referencesClient = Substitute.For<IReferencesRepositoryClient>();
            referencesClient.GetProjectReferencesIfExistsAsync(Arg.Any<string>(), Arg.Any<string>())
                .Returns(_ => Task.FromResult(remoteReferences));
            var registrationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failRegistration = new TaskCompletionSource<ProjectReferences>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registrationCount = 0;
            referencesClient.AddProjectReferencesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ProjectReferences>())
                .Returns(call =>
                {
                    registrationCount++;
                    var snapshot = call.Arg<ProjectReferences>();
                    registrationStarted.TrySetResult();
                    if (registrationCount == 1)
                    {
                        return failRegistration.Task;
                    }
                    remoteReferences = snapshot;
                    return Task.FromResult(snapshot);
                });
            var persistence = new ProjectDataManager(serializer, Substitute.For<IAutomationsRepositoryClient>(),
                referencesClient, Substitute.For<IProjectFilesRepositoryClient>(), fileSystem, settings);
            var codeGenerator = Substitute.For<ICodeGenerator>();
            var classGenerator = Substitute.For<IClassGenerator>();
            classGenerator.GetGeneratedCode().Returns("namespace WaitForReferences { public class ProcessDataModel { } }");
            codeGenerator.CreateClassGenerator(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IEnumerable<string>>())
                .Returns(classGenerator);
            var creationService = new AutomationProjectCreationService(new AutomationProjectCatalog(persistence),
                serializer, persistence, fileSystem, codeGenerator,
                new ReferenceManagerFactory(settings, referencesClient), settings);

            var createTask = creationService.CreateProjectAsync("Wait for references");
            await registrationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(createTask.IsCompleted, Is.False,
                "Project creation should wait for the initial reference registration result.");
            failRegistration.SetException(new IOException("reference registration failed"));

            var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () => await createTask);
            Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.ScaffoldPartialFailure));
            var project = persistence.GetAllProjects().Single();
            var version = project.LatestActiveVersion;
            var localReferencesPath = Path.Combine(fileSystem.GetAutomationProjectWorkingDirectory(project, version),
                Constants.ReferencesFileName);
            var localReferences = serializer.Deserialize<ProjectReferences>(localReferencesPath);
            Assert.That(localReferences.EditorReferences.WhiteListedReferences,
                Is.EqualTo(new[] { "seeded-default", "another-default" }));

            Assert.That(await creationService.RecoverInitialScaffoldAsync(project.ProjectId, version.Version), Is.True);
            Assert.That(registrationCount, Is.EqualTo(2));
            Assert.That(remoteReferences.EditorReferences.WhiteListedReferences,
                Is.EqualTo(new[] { "seeded-default", "another-default" }));
            Assert.That(await creationService.RecoverInitialScaffoldAsync(project.ProjectId, version.Version), Is.False);
            Assert.That(registrationCount, Is.EqualTo(2));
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
