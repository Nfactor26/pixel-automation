#nullable enable
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Projects;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Scripting.Common.CSharp;
using Pixel.Scripting.Engine.CSharp;
using Pixel.Scripting.Editor.Core.Contracts;
using System.IO;
using System.Threading.Tasks;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
public sealed class AutomationProjectPublishServiceFixture
{
    [Test]
    public async Task CompileFailureLeavesTheVersionEditableAndDoesNotCreateAssembly()
    {
        using var harness = new Harness();
        await File.WriteAllTextAsync(Path.Combine(harness.FileSystem.DataModelDirectory, "OrderRow.cs"), "this is not C#");

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataModelCompilationFailed));
        Assert.That(harness.Version.IsActive, Is.True);
        Assert.That(harness.Version.DataModelAssembly, Is.Null.Or.Empty);
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.ReferencesDirectory, "Sample.v1.0.dll")), Is.False);
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.WorkingDirectory, ".project-publish.pending")), Is.False);
    }

    [Test]
    public async Task UnresolvedSavedSourceBlocksPublishUntilTheTargetIsRepaired()
    {
        using var harness = new Harness();
        var dataSource = new TestDataSource
        {
            DataSourceId = "rows",
            Name = "Rows",
            DataSource = DataSource.CsvFile,
            MetaData = new CsvDataSourceConfiguration { TargetTypeName = "Sample.MissingRow" }
        };
        harness.Serializer.Serialize(Path.Combine(harness.FileSystem.TestDataRepository, "rows.dat"), dataSource);
        harness.References.TestDataSources.Add(new KeyCollectionPair<string>("Rows") { Collection = { "rows" } });

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishValidationFailed));
        Assert.That(failure.Diagnostics, Has.Some.Contain("rows"));
        Assert.That(harness.Version.IsActive, Is.True);

        dataSource.MetaData.TargetTypeName = "Sample.OrderRow";
        harness.Serializer.Serialize(Path.Combine(harness.FileSystem.TestDataRepository, "rows.dat"), dataSource);
        var published = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(published.IsPublished, Is.True);
        Assert.That(harness.Version.DataModelAssembly, Is.EqualTo("Sample.v1.0.dll"));
    }

    [Test]
    public async Task LatestVersionPublishesVersionedAssemblyAndCreatesOneSuccessorPreservingProcessContent()
    {
        using var harness = new Harness();
        var processFile = harness.FileSystem.ProcessFile;
        const string process = "{\"assembly\":\"Sample.v1.0_3\",\"workflow\":\"preserve-this\"}";
        await File.WriteAllTextAsync(processFile, process);

        var published = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(published.IsPublished, Is.True);
        Assert.That(published.AssemblyName, Is.EqualTo("Sample.v1.0"));
        Assert.That(published.SuccessorVersion, Is.EqualTo("2.0.0.0"));
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.ReferencesDirectory, "Sample.v1.0.dll")), Is.True);
        Assert.That(await File.ReadAllTextAsync(processFile), Is.EqualTo("{\"assembly\":\"Sample.v1.0\",\"workflow\":\"preserve-this\"}"));
        Assert.That(harness.Project.AvailableVersions.Count(version => version.Version.Equals(new Version(2, 0, 0, 0))), Is.EqualTo(1));
        Assert.That(published.UncheckedDependents, Has.Some.Contain("workflow"));
        Assert.That(File.Exists(Path.Combine(harness.ApplicationFileSystem.GetAutomationProjectWorkingDirectory(harness.Project,
            harness.Project.AvailableVersions.Single(version => version.Version.Equals(new Version(2, 0, 0, 0)))), ".project-publish.pending")), Is.False);
    }

    [Test]
    public async Task PublishingNonLatestActiveVersionDoesNotCreateASuccessor()
    {
        using var harness = new Harness(includeOlderActiveVersion: true);
        var olderFileSystem = new ProjectFileSystem(harness.Serializer, harness.Settings);
        olderFileSystem.Initialize(harness.Project, harness.OlderVersion!);
        Directory.CreateDirectory(olderFileSystem.DataModelDirectory);
        await File.WriteAllTextAsync(Path.Combine(olderFileSystem.DataModelDirectory, "OrderRow.cs"),
            "namespace Sample { public class OrderRow { public int Id { get; set; } } }");
        harness.Serializer.Serialize(olderFileSystem.ReferencesFile, new ProjectReferences());

        var published = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.OlderVersion!.Version, harness.Revision);

        Assert.That(published.IsPublished, Is.True);
        Assert.That(published.SuccessorVersion, Is.Null);
        Assert.That(harness.Project.AvailableVersions.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task FailedAssetUploadCanBeRetriedWithoutDuplicatingTheSuccessor()
    {
        using var harness = new Harness();
        harness.FailUploadAt = 1;

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishPartialFailure));
        Assert.That(harness.Version.IsActive, Is.True);
        Assert.That(await File.ReadAllTextAsync(harness.FileSystem.ProcessFile), Is.EqualTo("{}"));

        harness.FailUploadAt = 0;
        var result = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(result.IsPublished, Is.True);
        Assert.That(harness.Project.AvailableVersions.Count(version => version.Version.Equals(new Version(2, 0, 0, 0))), Is.EqualTo(1));
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.WorkingDirectory, ".project-publish.pending")), Is.False);
    }

    [Test]
    public async Task ReplaySkipsAnAssetWhoseUploadWasConfirmedBeforeAnotherAssetFailed()
    {
        using var harness = new Harness();
        await File.WriteAllTextAsync(harness.FileSystem.ProcessFile, "{\"assembly\":\"Sample.v1.0_2\"}");
        harness.FailUploadAt = 2;

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishPartialFailure));
        Assert.That(harness.UploadCount, Is.EqualTo(2));
        harness.FailUploadAt = 0;
        await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(harness.UploadCount, Is.EqualTo(3), "The confirmed assembly upload should not be repeated during replay.");
    }

    [Test]
    public async Task FailedVersionMetadataCommitCanBeRetriedWithTheOriginalRevision()
    {
        using var harness = new Harness();
        var originalProcess = await File.ReadAllBytesAsync(harness.FileSystem.ProcessFile);
        harness.FailMetadataOnce = true;

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishPartialFailure));
        Assert.That(harness.Version.IsActive, Is.True);
        Assert.That(await File.ReadAllBytesAsync(harness.FileSystem.ProcessFile), Is.EqualTo(originalProcess));
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.WorkingDirectory, ".project-publish.pending")), Is.True);
        var confirmedUploads = harness.UploadCount;

        var result = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(result.IsPublished, Is.True);
        Assert.That(harness.Version.IsActive, Is.False);
        Assert.That(harness.UploadCount, Is.EqualTo(confirmedUploads));
        Assert.That(harness.Project.AvailableVersions.Count(version => version.Version.Equals(new Version(2, 0, 0, 0))), Is.EqualTo(1));
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.WorkingDirectory, ".project-publish.pending")), Is.False);
    }

    [Test]
    public async Task SuccessorFailureReturnsCommittedPublicationAndRetryDoesNotCreateDuplicate()
    {
        using var harness = new Harness();
        harness.FailSuccessorOnce = true;

        var first = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(first.IsPublished, Is.True);
        Assert.That(first.SuccessorVersion, Is.Null);
        Assert.That(first.Warning, Does.Contain("successor"));
        Assert.That(first.Warning, Does.Contain("2.0.0.0").And.Contain("recovery"));
        Assert.That(harness.Version.IsActive, Is.False);
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.WorkingDirectory, ".project-publish.pending")), Is.True);

        var retry = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(retry.IsPublished, Is.True);
        Assert.That(retry.SuccessorVersion, Is.EqualTo("2.0.0.0"));
        Assert.That(retry.Warning, Is.Null.Or.Empty);
        Assert.That(harness.Project.AvailableVersions.Count(version => version.Version.Equals(new Version(2, 0, 0, 0))), Is.EqualTo(1));
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.WorkingDirectory, ".project-publish.pending")), Is.False);
    }

    [Test]
    public async Task ChangedSourceAfterPartialPublishRequiresRecoveryReviewBeforeWriting()
    {
        using var harness = new Harness();
        harness.FailUploadAt = 1;
        await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));
        harness.FailUploadAt = 0;
        var uploadCount = harness.UploadCount;
        var sourcePath = Path.Combine(harness.FileSystem.DataModelDirectory, "OrderRow.cs");
        await File.WriteAllTextAsync(sourcePath, "namespace Sample { public class ChangedRow { } }");
        var changedSource = await File.ReadAllBytesAsync(sourcePath);

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishRecoveryRequired));
        Assert.That(harness.UploadCount, Is.EqualTo(uploadCount));
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.ReferencesDirectory, "Sample.v1.0.dll")), Is.False);
        Assert.That(await File.ReadAllBytesAsync(sourcePath), Is.EqualTo(changedSource));
    }

    [Test]
    public async Task ChangedAuthoritativeReferencesAfterPartialPublishRequireRecoveryReview()
    {
        using var harness = new Harness();
        harness.FailUploadAt = 1;
        await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));
        harness.FailUploadAt = 0;
        var uploadCount = harness.UploadCount;
        harness.References.EditorReferences.ScriptImports.Add("Changed.Import");

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishRecoveryRequired));
        Assert.That(harness.UploadCount, Is.EqualTo(uploadCount));
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.ReferencesDirectory, "Sample.v1.0.dll")), Is.False);
    }

    [Test]
    public async Task ChangedSavedDataSourceAfterPartialPublishRequiresRecoveryReview()
    {
        using var harness = new Harness();
        var metadataPath = Path.Combine(harness.FileSystem.TestDataRepository, "rows.dat");
        var source = new TestDataSource
        {
            DataSourceId = "rows",
            Name = "Rows",
            ScriptFile = "TestData/rows.csx",
            MetaData = new DataSourceConfiguration { TargetTypeName = "Sample.OrderRow" }
        };
        harness.Serializer.Serialize(metadataPath, source);
        harness.References.TestDataSources.Add(new KeyCollectionPair<string>("Rows") { Collection = { "rows" } });
        await File.WriteAllTextAsync(Path.Combine(harness.FileSystem.TestDataRepository, "rows.csx"), "// unchanged input");
        harness.FailUploadAt = 1;
        await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));
        harness.FailUploadAt = 0;
        var uploadCount = harness.UploadCount;
        source.Name = "Changed name";
        harness.Serializer.Serialize(metadataPath, source);

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishRecoveryRequired));
        Assert.That(harness.UploadCount, Is.EqualTo(uploadCount));
    }

    [Test]
    public async Task SyncedOnlineInputsThatDifferFromCallerRevisionConflictBeforeStaging()
    {
        using var harness = new Harness();
        harness.Revision = "caller-read-revision";
        harness.Settings.IsOfflineMode = false;
        harness.ChangeRevisionAfterInitialRead = true;

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));
        Assert.That(harness.Version.IsActive, Is.True);
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.WorkingDirectory, ".project-publish.pending")), Is.False);
        Assert.That(harness.UploadCount, Is.Zero);
    }

    [Test]
    public async Task CompileFailureInSavedDataSourceScriptBlocksPublishAndRepairAllowsIt()
    {
        using var harness = new Harness(scriptEngineFactoryOverride: new ScriptEngineFactory());
        var scriptPath = Path.Combine(harness.FileSystem.TestDataRepository, "rows.csx");
        await File.WriteAllTextAsync(scriptPath, "this is not valid script");
        var source = new TestDataSource
        {
            DataSourceId = "rows",
            Name = "Rows",
            ScriptFile = "rows.csx",
            DataSource = DataSource.Code,
            MetaData = new DataSourceConfiguration { TargetTypeName = "Sample.OrderRow" }
        };
        harness.Serializer.Serialize(Path.Combine(harness.FileSystem.TestDataRepository, "rows.dat"), source);
        harness.References.TestDataSources.Add(new KeyCollectionPair<string>("Rows") { Collection = { "rows" } });
        harness.ScriptEngine.IsScriptValid(Arg.Any<string>(), Arg.Any<object>()).Returns(call =>
        {
            var script = call.ArgAt<string>(0);
            return script.Contains("not valid", StringComparison.Ordinal)
                ? (false, "CS1002: ; expected") : (true, string.Empty);
        });

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.PublishValidationFailed));
        Assert.That(failure.Diagnostics, Has.Some.Contain("rows.csx").And.Contain("error CS"));
        Assert.That(harness.Version.IsActive, Is.True);
        Assert.That(File.Exists(Path.Combine(harness.FileSystem.ReferencesDirectory, "Sample.v1.0.dll")), Is.False);

        await File.WriteAllTextAsync(scriptPath,
            "System.Collections.Generic.IEnumerable<Sample.OrderRow> GetDataRows() => System.Array.Empty<Sample.OrderRow>();");
        harness.Revision = "repaired-script-revision";
        var published = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(published.IsPublished, Is.True);
    }

    [Test]
    public async Task UnavailableMemberScriptIsReportedAsUnchecked()
    {
        using var harness = new Harness();
        var source = new TestDataSource
        {
            DataSourceId = "rows",
            Name = "Rows",
            ScriptFile = "TestData/missing.csx",
            DataSource = DataSource.Code,
            MetaData = new DataSourceConfiguration { TargetTypeName = "Sample.OrderRow" }
        };
        harness.Serializer.Serialize(Path.Combine(harness.FileSystem.TestDataRepository, "rows.dat"), source);
        harness.References.TestDataSources.Add(new KeyCollectionPair<string>("Rows") { Collection = { "rows" } });

        var result = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(result.UncheckedDependents, Has.Some.Contain("rows").And.Contain("unavailable"));
    }

    [Test]
    public async Task CsvScriptWithRuntimeGlobalNamesCompilesWithoutExecution()
    {
        using var harness = new Harness(scriptEngineFactoryOverride: new ScriptEngineFactory());
        var script = "System.Collections.Generic.IEnumerable<Sample.OrderRow> GetDataRows() { DataReaderArgument.Initialize(DataSourceArgument.MetaData); return DataReaderArgument.GetAllRowsAs<Sample.OrderRow>(); }";
        await File.WriteAllTextAsync(Path.Combine(harness.FileSystem.TestDataRepository, "rows.csx"), script);
        var source = new TestDataSource
        {
            DataSourceId = "rows",
            Name = "Rows",
            ScriptFile = "TestData/rows.csx",
            DataSource = DataSource.CsvFile,
            MetaData = new CsvDataSourceConfiguration
            {
                TargetTypeName = "Sample.OrderRow",
                TargetFile = "rows.csv"
            }
        };
        harness.Serializer.Serialize(Path.Combine(harness.FileSystem.TestDataRepository, "rows.dat"), source);
        harness.References.TestDataSources.Add(new KeyCollectionPair<string>("Rows") { Collection = { "rows" } });

        var result = await harness.Service.PublishAsync(harness.Project.ProjectId, harness.Version.Version, harness.Revision);

        Assert.That(result.IsPublished, Is.True);
        Assert.That(result.UncheckedDependents, Has.Some.Contain("workflow"));
    }

    [Test]
    public async Task ProjectVersionCloneDoesNotCopySessionOrRecoveryArtifacts()
    {
        using var harness = new Harness();
        var temporaryDirectory = Path.Combine(harness.FileSystem.WorkingDirectory, Constants.TemporaryDirectory);
        Directory.CreateDirectory(temporaryDirectory);
        await File.WriteAllTextAsync(Path.Combine(temporaryDirectory, "EditorSession.dll"), "generated");
        await File.WriteAllTextAsync(Path.Combine(harness.FileSystem.WorkingDirectory, "other.pending"), "recovery");
        var persistence = new ProjectDataManager(harness.Serializer, Substitute.For<IAutomationsRepositoryClient>(),
            Substitute.For<IReferencesRepositoryClient>(), Substitute.For<IProjectFilesRepositoryClient>(),
            harness.ApplicationFileSystem, harness.Settings);
        var successor = new VersionInfo(new Version(2, 0, 0, 0)) { IsActive = true };

        await persistence.AddProjectVersionAsync(harness.Project, successor, harness.Version);

        var successorDirectory = harness.ApplicationFileSystem.GetAutomationProjectWorkingDirectory(harness.Project, successor);
        Assert.That(Directory.Exists(Path.Combine(successorDirectory, Constants.TemporaryDirectory)), Is.False);
        Assert.That(File.Exists(Path.Combine(successorDirectory, "other.pending")), Is.False);
        Assert.That(File.Exists(Path.Combine(successorDirectory, Path.GetRelativePath(harness.FileSystem.WorkingDirectory,
            harness.FileSystem.ProcessFile))), Is.True);
    }

    private sealed class Harness : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "pixel-publish-" + Guid.NewGuid().ToString("N"));
        private int uploadCount;
        private bool failSuccessorOnce;
        private bool failMetadataOnce;

        public Harness(bool includeOlderActiveVersion = false, IScriptEngineFactory? scriptEngineFactoryOverride = null)
        {
            Directory.CreateDirectory(root);
            Settings = new ApplicationSettings
            {
                AutomationDirectory = Path.Combine(root, "Automations"),
                IsOfflineMode = true
            };
            Serializer = new JsonSerializer();
            ApplicationFileSystem = new ApplicationFileSystem(Settings);
            Version = new VersionInfo(new Version(1, 0, 0, 0)) { IsActive = true };
            Project = new AutomationProject { ProjectId = "publish-project", Name = "Publish project", Namespace = "Sample" };
            Project.AvailableVersions.Add(Version);
            if (includeOlderActiveVersion)
            {
                OlderVersion = new VersionInfo(new Version(1, 0, 0, 0)) { IsActive = true };
                Version.Version = new Version(1, 1, 0, 0);
                OlderVersion.Version = new Version(1, 0, 0, 0);
                Project.AvailableVersions.Insert(0, OlderVersion);
            }

            var projectDirectory = ApplicationFileSystem.GetAutomationProjectDirectory(Project);
            Directory.CreateDirectory(projectDirectory);
            Serializer.Serialize(ApplicationFileSystem.GetAutomationProjectFile(Project), Project);
            FileSystem = new ProjectFileSystem(Serializer, Settings);
            FileSystem.Initialize(Project, Version);
            Directory.CreateDirectory(FileSystem.DataModelDirectory);
            File.WriteAllText(Path.Combine(FileSystem.DataModelDirectory, "OrderRow.cs"),
                "namespace Sample { public class OrderRow { public int Id { get; set; } } }");
            File.WriteAllText(FileSystem.ProcessFile, "{}");
            var references = new ProjectReferences();
            References = references;
            Serializer.Serialize(FileSystem.ReferencesFile, references);

            var projectDataManager = Substitute.For<IProjectDataManager>();
            projectDataManager.GetProjectById(Project.ProjectId).Returns(Project);
            projectDataManager.GetProjectVersionRevision(Project.ProjectId, Arg.Any<VersionInfo>()).Returns(_ =>
            {
                if (ChangeRevisionAfterInitialRead && ++revisionReadCount == 2)
                    Revision = "remote-changed-revision";
                return Revision;
            });
            projectDataManager.ReadProjectReferencesAsync(Project, Arg.Any<VersionInfo>())
                .Returns(_ => Task.FromResult(references));
            projectDataManager.DownloadProjectDataFilesAsync(Project, Arg.Any<VersionInfo>()).Returns(Task.CompletedTask);
            projectDataManager.DownloadDataModelFilesAsync(Project, Arg.Any<VersionInfo>()).Returns(Task.CompletedTask);
            projectDataManager.AddOrUpdateDataFileAsync(Project, Arg.Any<VersionInfo>(), Arg.Any<string>(), Arg.Any<string>())
                .Returns(_ =>
                {
                    uploadCount++;
                    if (FailUploadAt > 0 && uploadCount == FailUploadAt)
                        throw new IOException("simulated publish asset rejection");
                    return Task.CompletedTask;
                });
            projectDataManager.UpdateProjectVersionAsync(Project, Arg.Any<VersionInfo>()).Returns(_ =>
            {
                if (FailMetadataOnce)
                {
                    FailMetadataOnce = false;
                    throw new IOException("simulated version metadata rejection");
                }
                Serializer.Serialize(ApplicationFileSystem.GetAutomationProjectFile(Project), Project);
                return Task.CompletedTask;
            });
            projectDataManager.AddProjectVersionAsync(Project, Arg.Any<VersionInfo>(), Arg.Any<VersionInfo>())
                .Returns(call =>
                {
                    if (FailSuccessorOnce)
                    {
                        FailSuccessorOnce = false;
                        throw new IOException("simulated successor failure");
                    }
                    var successor = call.ArgAt<VersionInfo>(1);
                    var sourceDirectory = ApplicationFileSystem.GetAutomationProjectWorkingDirectory(Project, call.ArgAt<VersionInfo>(2));
                    var destinationDirectory = ApplicationFileSystem.GetAutomationProjectWorkingDirectory(Project, successor);
                    CopyDirectory(sourceDirectory, destinationDirectory);
                    Project.AvailableVersions.Add(successor);
                    Serializer.Serialize(ApplicationFileSystem.GetAutomationProjectFile(Project), Project);
                    return Task.CompletedTask;
                });

            var catalog = new AutomationProjectCatalog(projectDataManager);
            var modelService = new AutomationProjectDataModelService(catalog, projectDataManager,
                new WorkspaceManagerFactory(), ApplicationFileSystem, Serializer, Settings,
                new AutomationProjectWriteCoordinator());
            var assets = Substitute.For<IProjectAssetsDataManager>();
            assets.DownloadAllFixturesAsync().Returns(Task.CompletedTask);
            assets.DownloadAllTestsAsync().Returns(Task.CompletedTask);
            assets.DownloadAllTestDataSourcesAsync().Returns(Task.CompletedTask);
            assets.DownloadFilesWithTagsAsync(Arg.Any<string[]>()).Returns(Task.CompletedTask);
            var assetsFactory = Substitute.For<IDataManagerFactory>();
            assetsFactory.CreateProjectAssetsDataManager(Project, Arg.Any<VersionInfo>(), Arg.Any<IProjectFileSystem>())
                .Returns(assets);
            var scriptEngineFactory = scriptEngineFactoryOverride ?? Substitute.For<IScriptEngineFactory>();
            ScriptEngine = Substitute.For<IScriptEngine>();
            if (scriptEngineFactoryOverride == null)
            {
                scriptEngineFactory.CreateIsolatedFactory().Returns(scriptEngineFactory);
                scriptEngineFactory.WithSearchPaths(Arg.Any<string>(), Arg.Any<string[]>()).Returns(scriptEngineFactory);
                scriptEngineFactory.WithAdditionalAssemblyReferenceImage(Arg.Any<byte[]>()).Returns(scriptEngineFactory);
                scriptEngineFactory.WithAdditionalAssemblyReferences(Arg.Any<System.Reflection.Assembly[]>()).Returns(scriptEngineFactory);
                scriptEngineFactory.WithAdditionalAssemblyReferences(Arg.Any<IEnumerable<string>>()).Returns(scriptEngineFactory);
                scriptEngineFactory.WithAdditionalNamespaces(Arg.Any<string[]>()).Returns(scriptEngineFactory);
                scriptEngineFactory.ReplaceWhiteListedReferences(Arg.Any<IEnumerable<string>>()).Returns(scriptEngineFactory);
                scriptEngineFactory.CreateScriptEngine(Arg.Any<string>()).Returns(ScriptEngine);
                ScriptEngine.IsScriptValid(Arg.Any<string>(), Arg.Any<object>()).Returns((true, string.Empty));
            }
            Service = new AutomationProjectPublishService(catalog, projectDataManager, assetsFactory, modelService,
                scriptEngineFactory, ApplicationFileSystem, Settings, Serializer, new AutomationProjectWriteCoordinator());
        }

        public ApplicationSettings Settings { get; }
        public JsonSerializer Serializer { get; }
        public IScriptEngine ScriptEngine { get; }
        public ApplicationFileSystem ApplicationFileSystem { get; }
        public ProjectFileSystem FileSystem { get; }
        public AutomationProject Project { get; }
        public VersionInfo Version { get; }
        public VersionInfo? OlderVersion { get; }
        public IAutomationProjectPublishService Service { get; }
        public int FailUploadAt { get; set; }
        private int revisionReadCount;
        public int UploadCount => uploadCount;
        public string Revision { get; set; } = "publish-revision";
        public bool ChangeRevisionAfterInitialRead { get; set; }
        public ProjectReferences References { get; private set; } = new();
        public bool FailSuccessorOnce { get => failSuccessorOnce; set => failSuccessorOnce = value; }
        public bool FailMetadataOnce { get => failMetadataOnce; set => failMetadataOnce = value; }

        public void Dispose()
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.EnumerateFiles(source))
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
            foreach (var child in Directory.EnumerateDirectories(source))
                CopyDirectory(child, Path.Combine(destination, Path.GetFileName(child)));
        }
    }
}
