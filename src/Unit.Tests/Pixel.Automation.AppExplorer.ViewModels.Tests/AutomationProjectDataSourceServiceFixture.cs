#nullable enable
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Components.TestCase;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Projects;
using Pixel.Automation.Reference.Manager.Contracts;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Persistence.Services.Client;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Scripting.Common.CSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

public sealed class OrderRow { public int Id { get; set; } }
public sealed class NoDefaultConstructorRow
{
    public NoDefaultConstructorRow(int id) => Id = id;
    public int Id { get; set; }
}

[TestFixture]
public sealed class AutomationProjectDataSourceServiceFixture
{
    private static readonly string OrderRowTypeName = typeof(OrderRow).FullName!;
    [Test]
    public async Task CodedAndCsvSourcesRoundTripAndGroupsPreserveMembership()
    {
        using var harness = new Harness();
        var initial = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);

        var coded = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            initial.Revision, new AutomationProjectDataSourceCreateRequest("Rows", DataSource.Code, OrderRowTypeName));
        Assert.That(coded.DataSource, Is.EqualTo(DataSource.Code));
        Assert.That(coded.ScriptContent, Does.Contain(OrderRowTypeName));
        Assert.That(coded.ScriptFile, Does.StartWith("TestData/"));

        var afterCoded = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var csv = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            afterCoded.Revision, new AutomationProjectDataSourceCreateRequest("Imported rows", DataSource.CsvFile,
                OrderRowTypeName, CsvFileName: "rows.csv", CsvContent: "Id\n7"));
        Assert.That(csv.CsvContent, Is.EqualTo("Id\n7"));
        Assert.That(csv.HasHeader, Is.True);
        Assert.That(csv.Delimiter, Is.EqualTo(','));

        var groups = await harness.Service.ListGroupsAsync(harness.Project.ProjectId, harness.Version.Version);
        Assert.That(groups.Groups.Single().Sources.Select(source => source.DataSourceId),
            Is.EquivalentTo(new[] { coded.DataSourceId, csv.DataSourceId }));

        var groupRevision = groups.Revision;
        var createdGroup = await harness.Service.CreateGroupAsync(harness.Project.ProjectId, harness.Version.Version,
            groupRevision, "Archive");
        var moved = await harness.Service.MoveDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            createdGroup.Revision, csv.DataSourceId, "Archive");
        var renamedGroup = await harness.Service.RenameGroupAsync(harness.Project.ProjectId, harness.Version.Version,
            moved.Revision, "Archive", "Historical");
        Assert.That(renamedGroup.Groups.Single(group => group.Name == "Historical").Sources.Single().DataSourceId,
            Is.EqualTo(csv.DataSourceId));

        var renamedSource = await harness.Service.RenameDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            coded.DataSourceId, renamedGroup.Revision, "Renamed Rows");
        Assert.That(renamedSource.DataSourceId, Is.EqualTo(coded.DataSourceId));
        Assert.That((await harness.Service.GetDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            coded.DataSourceId)).Name, Is.EqualTo("Renamed Rows"));
    }

    [Test]
    public async Task StaleRevisionAndAssignedDeleteAreRejectedWithoutChangingMembership()
    {
        using var harness = new Harness();
        var initial = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var source = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            initial.Revision, new AutomationProjectDataSourceCreateRequest("Rows", DataSource.Code, OrderRowTypeName));
        var current = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var stale = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.RenameDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
                source.DataSourceId, initial.Revision, "Stale"));
        Assert.That(stale!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.RevisionConflict));
        var crossVersion = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.GetDataSourceAsync(harness.Project.ProjectId, new Version(2, 0), source.DataSourceId));
        Assert.That(crossVersion!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.UnknownDataSource));

        harness.Cases.ListCaseModelsAsync(harness.Project.ProjectId, harness.Version.Version, "fixture-1")
            .Returns(Task.FromResult<IReadOnlyList<TestCase>>(new[]
            {
                new TestCase { TestCaseId = "case-1", FixtureId = "fixture-1", TestDataId = source.DataSourceId }
            }));
        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.DeleteDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
                source.DataSourceId, current.Revision));
        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataSourceAssigned));
        Assert.That(failure.Message, Does.Contain("case-1"));
        Assert.That((await harness.Service.GetDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            source.DataSourceId)).DataSourceId, Is.EqualTo(source.DataSourceId));
    }

    [Test]
    public async Task PendingDataSourceCannotBeAssignedUntilItsExactRecoveryCompletes()
    {
        using var harness = new Harness();
        var initial = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var created = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            initial.Revision, new AutomationProjectDataSourceCreateRequest("Pending source", DataSource.Code, OrderRowTypeName));
        var markerPath = Path.Combine(harness.Root, "version", $".datasource-create-{created.DataSourceId}.pending");
        await File.WriteAllTextAsync(markerPath, "pending");

        var pending = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.GetAssignableDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
                created.DataSourceId));

        Assert.That(pending!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataSourceRecoveryRequired));
        File.Delete(markerPath);
        var recovered = await harness.Service.GetAssignableDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            created.DataSourceId);
        Assert.That(recovered.DataSourceId, Is.EqualTo(created.DataSourceId));
    }

    [Test]
    public async Task OnlineCaseAssignmentReadsAuthoritativeSourceBeforeUpdatingCaseMetadata()
    {
        using var harness = new Harness(online: true);
        const string caseId = "case-online";
        const string sourceId = "source-online";
        var fixture = new TestFixture { FixtureId = "fixture-1", TestCases = { caseId } };
        var testCase = new TestCase { TestCaseId = caseId, FixtureId = fixture.FixtureId, DisplayName = "Online case" };
        var source = new TestDataSource
        {
            DataSourceId = sourceId,
            Name = "Online source",
            ScriptFile = "TestData/online-source.csx",
            DataSource = DataSource.Code,
            MetaData = new DataSourceConfiguration { TargetTypeName = OrderRowTypeName }
        };
        harness.CurrentReferences.TestDataSources.Single().Collection.Add(sourceId);
        harness.RemoteSources.Add(source);
        harness.Assets.GetTestFixtureIfExistsAsync(fixture.FixtureId).Returns(fixture);
        harness.Assets.GetTestCaseIfExistsAsync(caseId).Returns(_ => Task.FromResult(testCase));
        var operations = new List<string>();
        harness.TestDataRepository.GetAllForProjectAsync(harness.Project.ProjectId, harness.Version.ToString(), Arg.Any<DateTime>())
            .Returns(_ =>
            {
                operations.Add("source-read");
                return Task.FromResult<IEnumerable<TestDataSource>>(harness.RemoteSources.ToArray());
            });
        harness.Assets.AssignTestCaseDataSourceAsync(Arg.Any<TestCase>()).Returns(call =>
        {
            operations.Add("case-write");
            return Task.FromResult(new TestCaseDataSourceAssignmentResult(call.Arg<TestCase>(), RemoteCommitted: true));
        });
        var assetsFactory = Substitute.For<IDataManagerFactory>();
        assetsFactory.CreateProjectAssetsDataManager(Arg.Any<AutomationProject>(), Arg.Any<VersionInfo>(),
            Arg.Any<IProjectFileSystem>()).Returns(harness.Assets);
        var settings = new ApplicationSettings { AutomationDirectory = harness.Root, IsOfflineMode = false };
        var applicationFileSystem = Substitute.For<IApplicationFileSystem>();
        applicationFileSystem.GetAutomationProjectWorkingDirectory(harness.Project, Arg.Any<VersionInfo>())
            .Returns(Path.Combine(harness.Root, "version"));
        var caseService = new AutomationProjectTestCaseService(new AutomationProjectCatalog(harness.ProjectData),
            harness.ProjectData, assetsFactory, new JsonSerializer(), applicationFileSystem, settings,
            harness.Coordinator, harness.TestDataRepository);
        var current = await caseService.GetCaseAsync(harness.Project.ProjectId, harness.Version.Version, fixture.FixtureId, caseId);

        var assigned = await caseService.AssignDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            fixture.FixtureId, caseId, current.Revision, sourceId,
            validateBeforeWrite: () => { operations.Add("ui-check"); return Task.CompletedTask; });

        Assert.That(assigned.TestDataId, Is.EqualTo(sourceId));
        Assert.That(operations, Is.EqualTo(new[] { "ui-check", "source-read", "ui-check", "case-write" }));
    }

    [Test]
    public async Task PartialCreateCanBeRetriedWithTheSameSourceIdentity()
    {
        using var harness = new Harness();
        var listed = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var referenceReads = 0;
        harness.ProjectData.ReadProjectReferencesAsync(harness.Project, harness.Version)
            .Returns(_ =>
            {
                referenceReads++;
                if (referenceReads == 2) throw new IOException("simulated reference persistence readback failure");
                return Task.FromResult(harness.CurrentReferences);
            });
        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
                listed.Revision, new AutomationProjectDataSourceCreateRequest("Rows", DataSource.Code, OrderRowTypeName)));
        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataSourcePartialFailure));
        var sourceId = failure.EntityId!;

        var recovered = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            failure.CurrentRevision!, new AutomationProjectDataSourceCreateRequest("Rows", DataSource.Code, OrderRowTypeName,
                RecoverySourceId: sourceId));
        Assert.That(recovered.DataSourceId, Is.EqualTo(sourceId));
        Assert.That((await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version))
            .Items.Count(source => source.DataSourceId == sourceId), Is.EqualTo(1));
    }

    [Test]
    public async Task CsvCreateRejectsAnExistingAssetWithoutChangingItsBytes()
    {
        using var harness = new Harness();
        var revision = (await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version)).Revision;
        var first = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            revision, new AutomationProjectDataSourceCreateRequest("First", DataSource.CsvFile, OrderRowTypeName,
                CsvFileName: "SharedRows.csv", CsvContent: "Id\n1"));
        var assetPath = Path.Combine(harness.Root, "version", Constants.TestDataDirectory, "SharedRows.csv");
        var savedBytes = await File.ReadAllBytesAsync(assetPath);
        var current = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
                current.Revision, new AutomationProjectDataSourceCreateRequest("Second", DataSource.CsvFile,
                    OrderRowTypeName, CsvFileName: "sharedrows.csv", CsvContent: "Id\n99")));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.InvalidDataSource));
        Assert.That(await File.ReadAllBytesAsync(assetPath), Is.EqualTo(savedBytes));
        Assert.That((await harness.Service.GetDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            first.DataSourceId)).CsvContent, Is.EqualTo("Id\n1"));
    }

    [Test]
    public async Task CsvPathUpdatePreservesCommittedMetadataAndProvidesAnExactRepairRevision()
    {
        using var harness = new Harness(online: true);
        harness.Assets.AddTestDataSourceAsync(Arg.Any<string>(), Arg.Any<TestDataSource>()).Returns(call =>
        {
            var source = call.Arg<TestDataSource>();
            harness.RemoteSources.Add(source);
            harness.CurrentReferences.TestDataSources[call.ArgAt<string>(0)].Collection.Add(source.DataSourceId);
            return Task.FromResult(source);
        });
        var initial = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var source = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            initial.Revision, new AutomationProjectDataSourceCreateRequest("Rows", DataSource.CsvFile,
                OrderRowTypeName, CsvFileName: "before.csv", CsvContent: "Id\n1"));
        harness.Assets.UpdateTestDataSourceAsync(Arg.Any<TestDataSource>()).Returns(call =>
        {
            var updatedSource = call.Arg<TestDataSource>();
            harness.RemoteSources.RemoveAll(item => item.DataSourceId == updatedSource.DataSourceId);
            harness.RemoteSources.Add(updatedSource);
            return Task.FromResult(updatedSource);
        });
        harness.Assets.SaveTestDataSourceDataAsync(Arg.Any<TestDataSource>())
            .Returns(_ => throw new IOException("simulated upload failure"), _ => Task.CompletedTask);
        var latest = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.UpdateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
                source.DataSourceId, latest.Revision, new AutomationProjectDataSourceUpdateRequest(
                    CsvFileName: "after.csv", CsvContent: "Id\n2")));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataSourcePartialFailure));
        Assert.That(failure.CurrentRevision, Is.Not.Null.And.Not.Empty);
        var committed = await harness.Service.GetDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            source.DataSourceId);
        Assert.That(committed.CsvFileName, Is.EqualTo("after.csv"));
        Assert.That(committed.CsvContent, Is.EqualTo("Id\n2"));
        Assert.That(File.Exists(Path.Combine(harness.Root, "version", Constants.TestDataDirectory, "before.csv")), Is.True);

        var repaired = await harness.Service.UpdateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            source.DataSourceId, failure.CurrentRevision!, new AutomationProjectDataSourceUpdateRequest(
                CsvFileName: "after.csv", CsvContent: "Id\n2"));
        Assert.That(repaired.CsvFileName, Is.EqualTo("after.csv"));
        Assert.That(repaired.CsvContent, Is.EqualTo("Id\n2"));
    }

    [Test]
    public async Task CsvTargetMustMeetDataReaderConstructionConstraint()
    {
        using var harness = new Harness();
        harness.ModelService.ResolveTypeWithinWriteAsync(harness.Project.ProjectId, harness.Version.Version,
            typeof(NoDefaultConstructorRow).FullName!, Arg.Any<CancellationToken>()).Returns((Type?)typeof(NoDefaultConstructorRow));
        var revision = (await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version)).Revision;

        var failure = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
                revision, new AutomationProjectDataSourceCreateRequest("Invalid CSV", DataSource.CsvFile,
                    typeof(NoDefaultConstructorRow).FullName!, CsvFileName: "invalid.csv", CsvContent: "Id\n1")));

        Assert.That(failure!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.InvalidDataSourceTargetType));
        Assert.That(Directory.Exists(Path.Combine(harness.Root, "version", Constants.TestDataDirectory)), Is.False);
    }

    [Test]
    public async Task EmptyDataSourceIsCreatedOnlyByTheExplicitIdempotentInitializationPath()
    {
        using var harness = new Harness();
        var firstRead = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        Assert.That(firstRead.Items, Is.Empty);
        Assert.That(Directory.Exists(Path.Combine(harness.Root, "version", Constants.TestDataDirectory)), Is.False);

        var initialized = await harness.Service.EnsureEmptyDataSourceAsync(harness.Project.ProjectId, harness.Version.Version);
        var reopened = await harness.Service.EnsureEmptyDataSourceAsync(harness.Project.ProjectId, harness.Version.Version);

        Assert.That(initialized.DataSourceId, Is.EqualTo(reopened.DataSourceId));
        Assert.That(initialized.Name, Is.EqualTo("Empty Data Source"));
        Assert.That(initialized.TargetTypeName, Is.EqualTo("EmptyModel"));
        Assert.That(initialized.ScriptContent, Does.Contain("yield return new EmptyModel()"));
        Assert.That((await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version)).Items,
            Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ConcurrentEmptyDataSourceEnsuresReturnOneStandardSource()
    {
        using var harness = new Harness();
        var coordinatorHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCoordinator = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinatorTask = harness.Coordinator.ExecuteAsync(harness.Project.ProjectId, harness.Version.Version, async () =>
        {
            coordinatorHeld.SetResult();
            await releaseCoordinator.Task;
        });
        await coordinatorHeld.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var bothEnsureReadsCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readCount = 0;
        harness.ProjectData.ReadProjectReferencesAsync(harness.Project, harness.Version).Returns(async _ =>
        {
            var currentRead = Interlocked.Increment(ref readCount);
            if (currentRead == 4) bothEnsureReadsCompleted.SetResult();
            return harness.CurrentReferences;
        });

        var ensureTasks = new[]
        {
            harness.Service.EnsureEmptyDataSourceAsync(harness.Project.ProjectId, harness.Version.Version),
            harness.Service.EnsureEmptyDataSourceAsync(harness.Project.ProjectId, harness.Version.Version)
        };
        await bothEnsureReadsCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseCoordinator.SetResult();
        var ensures = await Task.WhenAll(ensureTasks);
        await coordinatorTask;

        Assert.That(ensures.Select(result => result.DataSourceId).Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(1));
        Assert.That(ensures.All(result => result.IsEmptyDataSource), Is.True);
        Assert.That((await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version)).Items,
            Has.Count.EqualTo(1));
    }

    [Test]
    public async Task EnsureEmptyDataSourceDoesNotReturnAnUnrelatedCustomSource()
    {
        using var harness = new Harness();
        var initial = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var custom = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            initial.Revision, new AutomationProjectDataSourceCreateRequest("Custom rows", DataSource.Code, OrderRowTypeName));

        var empty = await harness.Service.EnsureEmptyDataSourceAsync(harness.Project.ProjectId, harness.Version.Version);

        Assert.That(empty.DataSourceId, Is.Not.EqualTo(custom.DataSourceId));
        Assert.That(empty.Name, Is.EqualTo("Empty Data Source"));
        Assert.That(empty.TargetTypeName, Is.EqualTo("EmptyModel"));
        Assert.That(empty.ScriptContent, Does.Contain("yield return new EmptyModel()"));
        Assert.That((await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version)).Items,
            Has.Count.EqualTo(2));
    }

    [Test]
    public async Task RenamingLegacySharedCsvTargetPreservesTheSharedAsset()
    {
        using var harness = new Harness();
        var directory = Path.Combine(harness.Root, "version", Constants.TestDataDirectory);
        Directory.CreateDirectory(directory);
        var sharedBytes = System.Text.Encoding.UTF8.GetBytes("Id\n5");
        await File.WriteAllBytesAsync(Path.Combine(directory, "legacy-shared.csv"), sharedBytes);
        foreach (var sourceId in new[] { "legacy-a", "legacy-b" })
        {
            var source = new TestDataSource
            {
                DataSourceId = sourceId,
                Name = sourceId,
                DataSource = DataSource.CsvFile,
                ScriptFile = $"TestData/{sourceId}.csx",
                MetaData = new CsvDataSourceConfiguration
                {
                    TargetTypeName = OrderRowTypeName,
                    TargetFile = "legacy-shared.csv",
                    HasHeader = true,
                    Delimiter = ','
                }
            };
            harness.WriteSourceMetadata(source);
            harness.CurrentReferences.TestDataSources["Default"].Collection.Add(sourceId);
        }
        var listing = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var first = listing.Items.Single(source => source.DataSourceId == "legacy-a");

        await harness.Service.UpdateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            first.DataSourceId, listing.Revision, new AutomationProjectDataSourceUpdateRequest(CsvFileName: "renamed.csv"));

        Assert.That(await File.ReadAllBytesAsync(Path.Combine(directory, "legacy-shared.csv")), Is.EqualTo(sharedBytes));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(directory, "renamed.csv")), Is.EqualTo("Id\n5"));
    }

    [Test]
    public async Task TargetTypeResolutionRunsInsideTheSharedVersionWriteLock()
    {
        using var harness = new Harness();
        var revision = (await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version)).Revision;
        var resolverEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseResolver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removalEntered = false;
        harness.ModelService.ResolveTypeWithinWriteAsync(harness.Project.ProjectId, harness.Version.Version,
            OrderRowTypeName, Arg.Any<CancellationToken>()).Returns(async _ =>
            {
                resolverEntered.SetResult();
                await releaseResolver.Task;
                return (Type?)typeof(OrderRow);
            });

        var createTask = harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            revision, new AutomationProjectDataSourceCreateRequest("Rows", DataSource.Code, OrderRowTypeName));
        await resolverEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var removalTask = harness.Coordinator.ExecuteAsync(harness.Project.ProjectId, harness.Version.Version, () =>
        {
            removalEntered = true;
            return Task.FromResult(true);
        });
        Assert.That(removalTask.IsCompleted, Is.False);
        Assert.That(removalEntered, Is.False, "A competing model removal must wait while the target type is being resolved and written.");

        releaseResolver.SetResult();
        await createTask;
        await removalTask;
        Assert.That(removalEntered, Is.True);
    }

    [Test]
    public async Task OnlineCreateUsesGroupAddAndRecoversTheSameIdAfterPartialRegistration()
    {
        using var harness = new Harness(online: true);
        var listed = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var addCalls = 0;
        harness.Assets.AddTestDataSourceAsync(Arg.Any<string>(), Arg.Any<TestDataSource>()).Returns(call =>
        {
            addCalls++;
            var group = call.ArgAt<string>(0);
            var source = call.Arg<TestDataSource>();
            if (addCalls == 1)
            {
                harness.RemoteSources.Add(source);
                throw new IOException("simulated metadata accepted before membership failed");
            }
            harness.RemoteSources.RemoveAll(item => item.DataSourceId == source.DataSourceId);
            harness.RemoteSources.Add(source);
            harness.CurrentReferences.TestDataSources[group].Collection.Add(source.DataSourceId);
            return Task.FromResult(source);
        });

        var partial = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
                listed.Revision, new AutomationProjectDataSourceCreateRequest("Online Rows", DataSource.Code, OrderRowTypeName)));
        Assert.That(partial!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataSourcePartialFailure));
        var retainedScriptPath = Path.Combine(harness.Root, "version", Constants.TestDataDirectory, partial.EntityId + ".csx");
        var retainedScript = "// saved user content";
        await File.WriteAllTextAsync(retainedScriptPath, retainedScript);
        var recovered = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            partial.CurrentRevision!, new AutomationProjectDataSourceCreateRequest("Online Rows", DataSource.Code, OrderRowTypeName,
                RecoverySourceId: partial.EntityId));

        Assert.That(recovered.DataSourceId, Is.EqualTo(partial.EntityId));
        Assert.That(await File.ReadAllTextAsync(retainedScriptPath), Is.EqualTo(retainedScript),
            "Recovery must leave an existing source asset untouched.");
        Assert.That(harness.CurrentReferences.TestDataSources["Default"].Collection, Does.Contain(recovered.DataSourceId));
        Assert.That((await harness.Service.GetDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            recovered.DataSourceId)).DataSourceId, Is.EqualTo(recovered.DataSourceId));
        await harness.ReferenceManager.DidNotReceive().MoveTestDataSourceToGroupAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public async Task OnlineDeleteDoesNotReportSuccessUntilMembershipIsRemovedAndSupportsExactRecovery()
    {
        using var harness = new Harness(online: true);
        harness.Assets.AddTestDataSourceAsync(Arg.Any<string>(), Arg.Any<TestDataSource>()).Returns(call =>
        {
            var source = call.Arg<TestDataSource>();
            harness.RemoteSources.Add(source);
            harness.CurrentReferences.TestDataSources[call.ArgAt<string>(0)].Collection.Add(source.DataSourceId);
            return Task.FromResult(source);
        });
        var listed = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var source = await harness.Service.CreateDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            listed.Revision, new AutomationProjectDataSourceCreateRequest("Online Rows", DataSource.Code, OrderRowTypeName));
        harness.Assets.DeleteTestDataSourceAsync(Arg.Any<TestDataSource>()).Returns(call =>
        {
            harness.RemoteSources.RemoveAll(item => item.DataSourceId == call.Arg<TestDataSource>().DataSourceId);
            return Task.CompletedTask;
        });

        var current = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        var partial = await Assert.ThrowsAsync<AutomationProjectManagementException>(async () =>
            await harness.Service.DeleteDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
                source.DataSourceId, current.Revision));
        Assert.That(partial!.Code, Is.EqualTo(AutomationProjectManagementErrorCode.DataSourcePartialFailure));
        Assert.That(partial.Message, Does.Contain("no API to remove"));
        var pending = await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version);
        Assert.That(pending.Warning, Does.Contain(source.DataSourceId));

        harness.CurrentReferences.TestDataSources["Default"].Collection.Remove(source.DataSourceId);
        var repairedRevision = (await harness.Service.ListDataSourcesAsync(harness.Project.ProjectId, harness.Version.Version)).Revision;
        var recovered = await harness.Service.DeleteDataSourceAsync(harness.Project.ProjectId, harness.Version.Version,
            source.DataSourceId, repairedRevision, source.DataSourceId);
        Assert.That(recovered.DataSourceId, Is.EqualTo(source.DataSourceId));
        Assert.That(harness.CurrentReferences.TestDataSources["Default"].Collection, Does.Not.Contain(source.DataSourceId));
    }

    [Test]
    public async Task ClosedProjectCanUseNewSavedTypeForCsvAndFreshResolverFindsIt()
    {
        var relativeDirectory = Path.Combine(".builds", "data-source-model-" + Guid.NewGuid().ToString("N"));
        var inventoryPath = Path.Combine(Environment.CurrentDirectory, relativeDirectory);
        Directory.CreateDirectory(inventoryPath);
        try
        {
            var version = new VersionInfo(new Version(1, 0));
            var project = new AutomationProject { ProjectId = "closed-source-project", Name = "Closed source project", Namespace = "Example" };
            project.AvailableVersions.Add(version);
            var references = new ProjectReferences();
            references.Fixtures.Add("fixture-1");
            references.TestDataSources.Add(new KeyCollectionPair<string>("Group-1"));
            var settings = new ApplicationSettings { AutomationDirectory = relativeDirectory, IsOfflineMode = true };
            var serializer = new JsonSerializer();
            var catalog = Substitute.For<IAutomationProjectCatalog>();
            catalog.GetProjectVersion(project.ProjectId, version.Version).Returns(new AutomationProjectVersionDetail(
                new AutomationProjectSummary(project.ProjectId, project.Name,
                    new[] { new AutomationProjectVersionSummary("1.0", true, false) }, "1.0"),
                new AutomationProjectVersionSummary("1.0", true, false), "revision"));
            var projectData = Substitute.For<IProjectDataManager>();
            projectData.GetProjectById(project.ProjectId).Returns(project);
            projectData.GetProjectVersionRevision(project.ProjectId, version).Returns("revision");
            projectData.ReadProjectReferencesAsync(project, version).Returns(_ => Task.FromResult(references));
            var coordinator = new AutomationProjectWriteCoordinator();
            var applicationFileSystem = Substitute.For<IApplicationFileSystem>();
            applicationFileSystem.GetAutomationProjectWorkingDirectory(project, version)
                .Returns(Path.Combine(inventoryPath, project.ProjectId, version.ToString()));
            var modelService = new AutomationProjectDataModelService(catalog, projectData,
                new WorkspaceManagerFactory(), applicationFileSystem, serializer, settings, coordinator);
            var modelRevision = (await modelService.ListFilesAsync(project.ProjectId, version.Version)).Revision;
            await modelService.AddFilesAsync(project.ProjectId, version.Version, modelRevision,
                new[] { new AutomationProjectDataModelFile("OrderRow.cs",
                    "namespace Example { public class OrderRow { public int Id { get; set; } } }") });

            var managerState = references;
            var manager = Substitute.For<IReferenceManager>();
            manager.SetProjectReferences(Arg.Do<ProjectReferences>(value => managerState = value));
            manager.GetTestDataSources("Group-1").Returns(_ => managerState.TestDataSources["Group-1"].Collection);
            manager.When(value => value.AddTestDataSource("Group-1", Arg.Any<string>())).Do(call =>
            {
                managerState.TestDataSources["Group-1"].Collection.Add(call.ArgAt<string>(1));
                references = managerState;
            });
            manager.When(value => value.SaveProjectReferences()).Do(_ => references = managerState);
            var referenceFactory = Substitute.For<IReferenceManagerFactory>();
            referenceFactory.CreateReferenceManagerForProjectCreationAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IFileSystem>())
                .Returns(Task.FromResult(manager));
            var assets = Substitute.For<IProjectAssetsDataManager>();
            assets.AddTestDataSourceAsync(Arg.Any<string>(), Arg.Any<TestDataSource>())
                .Returns(call => Task.FromResult(call.Arg<TestDataSource>()));
            assets.UpdateTestDataSourceAsync(Arg.Any<TestDataSource>()).Returns(call =>
            {
                var source = call.Arg<TestDataSource>();
                serializer.Serialize(Path.Combine(inventoryPath, project.ProjectId, version.ToString(),
                    Constants.TestDataDirectory, source.DataSourceId + ".dat"), source);
                return Task.FromResult(source);
            });
            var assetsFactory = Substitute.For<IDataManagerFactory>();
            assetsFactory.CreateProjectAssetsDataManager(Arg.Any<AutomationProject>(), Arg.Any<VersionInfo>(), Arg.Any<IProjectFileSystem>())
                .Returns(assets);
            var testCases = Substitute.For<IAutomationProjectTestCaseService>();
            var dataSources = new AutomationProjectDataSourceService(catalog, projectData, assetsFactory,
                referenceFactory, Substitute.For<ITestDataRepositoryClient>(), modelService, testCases,
                serializer, applicationFileSystem, settings, coordinator);

            var sourceRevision = (await dataSources.ListDataSourcesAsync(project.ProjectId, version.Version)).Revision;
            var csv = await dataSources.CreateDataSourceAsync(project.ProjectId, version.Version, sourceRevision,
                new AutomationProjectDataSourceCreateRequest("Orders", DataSource.CsvFile, "Example.OrderRow",
                    CsvFileName: "orders.csv", CsvContent: "Id\n42"));
            Assert.That(csv.TargetTypeName, Is.EqualTo("Example.OrderRow"));
            Assert.That(csv.CsvContent, Is.EqualTo("Id\n42"));

            var testCase = new TestCase
            {
                TestCaseId = "case-1",
                FixtureId = "fixture-1",
                TestDataId = csv.DataSourceId
            };
            var caseDirectory = Path.Combine(inventoryPath, project.ProjectId, version.ToString(),
                Constants.TestCasesDirectory, "fixture-1", "case-1");
            Directory.CreateDirectory(caseDirectory);
            var casePath = Path.Combine(caseDirectory, "case-1.test");
            serializer.Serialize(casePath, testCase);
            var originalCaseBytes = await File.ReadAllBytesAsync(casePath);

            var modelRevisionBeforeRename = (await modelService.ListFilesAsync(project.ProjectId, version.Version)).Revision;
            await modelService.UpdateFilesAsync(project.ProjectId, version.Version, modelRevisionBeforeRename,
                new[] { new AutomationProjectDataModelFile("OrderRow.cs",
                    "namespace Example { public class OrderLine { public int Id { get; set; } } }") },
                allowBreakingChanges: true);
            var dataSourceRevision = (await dataSources.ListDataSourcesAsync(project.ProjectId, version.Version)).Revision;
            var repaired = await dataSources.UpdateDataSourceAsync(project.ProjectId, version.Version, csv.DataSourceId,
                dataSourceRevision, new AutomationProjectDataSourceUpdateRequest(TargetTypeName: "Example.OrderLine"));
            Assert.That(repaired.DataSourceId, Is.EqualTo(csv.DataSourceId));
            Assert.That(repaired.TargetTypeName, Is.EqualTo("Example.OrderLine"));
            Assert.That(repaired.ScriptContent, Does.Contain("Example.OrderLine"));
            Assert.That(await File.ReadAllBytesAsync(casePath), Is.EqualTo(originalCaseBytes),
                "Repairing the target type must preserve the case's saved source assignment and all other case data.");

            var freshResolver = new AutomationProjectDataModelService(catalog, projectData,
                new WorkspaceManagerFactory(), applicationFileSystem, serializer, settings, coordinator);
            Assert.That(await freshResolver.ResolveTypeAsync(project.ProjectId, version.Version, "Example.OrderLine"), Is.Not.Null);
        }
        finally
        {
            if (Directory.Exists(inventoryPath)) Directory.Delete(inventoryPath, recursive: true);
        }
    }

    private sealed class Harness : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "pixel-datasource-" + Guid.NewGuid().ToString("N"));
        private readonly JsonSerializer serializer;
        private ProjectReferences references;
        private ProjectReferences managerReferences;

        public Harness(bool online = false)
        {
            Directory.CreateDirectory(root);
            var versionInfo = new VersionInfo(new Version(1, 0));
            var otherVersionInfo = new VersionInfo(new Version(2, 0));
            Version = versionInfo;
            Project = new AutomationProject { ProjectId = "datasource-project", Name = "Data source project", Namespace = "Sample" };
            Project.AvailableVersions.Add(versionInfo);
            Project.AvailableVersions.Add(otherVersionInfo);
            references = new ProjectReferences();
            references.Fixtures.Add("fixture-1");
            references.TestDataSources.Add(new KeyCollectionPair<string>("Default"));
            var otherReferences = new ProjectReferences();
            otherReferences.TestDataSources.Add(new KeyCollectionPair<string>("Default"));
            managerReferences = references;

            serializer = new JsonSerializer();
            var settings = new ApplicationSettings { AutomationDirectory = root, IsOfflineMode = !online };
            var catalog = Substitute.For<IAutomationProjectCatalog>();
            catalog.GetProjectVersion(Project.ProjectId, Arg.Any<Version>()).Returns(call =>
            {
                var requestedVersion = call.ArgAt<Version>(1);
                return new AutomationProjectVersionDetail(
                    new AutomationProjectSummary(Project.ProjectId, Project.Name,
                        new[] { new AutomationProjectVersionSummary("1.0", true, false),
                            new AutomationProjectVersionSummary("2.0", true, false) }, "2.0"),
                    new AutomationProjectVersionSummary(requestedVersion.ToString(), true, false), "revision");
            });
            var projectData = Substitute.For<IProjectDataManager>();
            ProjectData = projectData;
            projectData.GetProjectById(Project.ProjectId).Returns(Project);
            projectData.GetProjectVersionRevision(Project.ProjectId, Arg.Any<VersionInfo>())
                .Returns(call => "stable-project-revision-" + call.ArgAt<VersionInfo>(1).Version);
            projectData.ReadProjectReferencesAsync(Project, Arg.Any<VersionInfo>()).Returns(call =>
                Task.FromResult(call.ArgAt<VersionInfo>(1).Version.Equals(versionInfo.Version) ? references : otherReferences));

            var assets = Substitute.For<IProjectAssetsDataManager>();
            Assets = assets;
            assets.AddTestDataSourceAsync(Arg.Any<string>(), Arg.Any<TestDataSource>())
                .Returns(call => Task.FromResult(call.Arg<TestDataSource>()));
            assets.UpdateTestDataSourceAsync(Arg.Any<TestDataSource>())
                .Returns(call =>
                {
                    var updatedSource = call.Arg<TestDataSource>();
                    serializer.Serialize(Path.Combine(root, "version", Constants.TestDataDirectory,
                        updatedSource.DataSourceId + ".dat"), updatedSource);
                    return Task.FromResult(updatedSource);
                });
            var assetFactory = Substitute.For<IDataManagerFactory>();
            assetFactory.CreateProjectAssetsDataManager(Arg.Any<AutomationProject>(), Arg.Any<VersionInfo>(), Arg.Any<IProjectFileSystem>())
                .Returns(assets);

            var manager = Substitute.For<IReferenceManager>();
            ReferenceManager = manager;
            manager.SetProjectReferences(Arg.Do<ProjectReferences>(value => managerReferences = value));
            manager.GetTestDataSources(Arg.Any<string>()).Returns(call =>
            {
                var groupName = call.ArgAt<string>(0);
                return managerReferences.TestDataSources.First(group => group.GroupName == groupName).Collection;
            });
            manager.When(value => value.AddTestDataSource(Arg.Any<string>(), Arg.Any<string>())).Do(call =>
            {
                var groupName = call.ArgAt<string>(0);
                managerReferences.TestDataSources.First(group => group.GroupName == groupName)
                    .Collection.Add(call.ArgAt<string>(1));
                references = managerReferences;
            });
            manager.When(value => value.DeleteTestDataSource(Arg.Any<string>(), Arg.Any<string>())).Do(call =>
            {
                var groupName = call.ArgAt<string>(0);
                managerReferences.TestDataSources.First(group => group.GroupName == groupName)
                    .Collection.Remove(call.ArgAt<string>(1));
                if (!online) references = managerReferences;
            });
            manager.AddTestDataSourceGroupAsync(Arg.Any<string>()).Returns(call =>
            {
                managerReferences.TestDataSources.Add(new KeyCollectionPair<string>(call.ArgAt<string>(0)));
                references = managerReferences;
                return Task.CompletedTask;
            });
            manager.RenameTestDataSourceGroupAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
            {
                managerReferences.TestDataSources[call.ArgAt<string>(0)].GroupName = call.ArgAt<string>(1);
                references = managerReferences;
                return Task.CompletedTask;
            });
            manager.MoveTestDataSourceToGroupAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
            {
                managerReferences.TestDataSources[call.ArgAt<string>(1)].Collection.Remove(call.ArgAt<string>(0));
                managerReferences.TestDataSources[call.ArgAt<string>(2)].Collection.Add(call.ArgAt<string>(0));
                references = managerReferences;
                return Task.CompletedTask;
            });
            manager.When(value => value.SaveProjectReferences()).Do(_ =>
            {
                if (!online) references = managerReferences;
            });
            var managerFactory = Substitute.For<IReferenceManagerFactory>();
            managerFactory.CreateReferenceManagerForProjectCreationAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IFileSystem>())
                .Returns(Task.FromResult(manager));

            var fileSystem = Substitute.For<IApplicationFileSystem>();
            fileSystem.GetAutomationProjectWorkingDirectory(Project, versionInfo).Returns(Path.Combine(root, "version"));
            var modelService = Substitute.For<IAutomationProjectDataModelService>();
            ModelService = modelService;
            modelService.ResolveTypeWithinWriteAsync(Project.ProjectId, versionInfo.Version, OrderRowTypeName, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<Type?>(typeof(OrderRow)));
            Cases = Substitute.For<IAutomationProjectTestCaseService>();
            Cases.ListCaseModelsAsync(Arg.Any<string>(), Arg.Any<Version>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<IReadOnlyList<TestCase>>(Array.Empty<TestCase>()));

            var testDataRepository = Substitute.For<ITestDataRepositoryClient>();
            testDataRepository.GetAllForProjectAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTime>())
                .Returns(_ => Task.FromResult<IEnumerable<TestDataSource>>(RemoteSources.ToArray()));
            TestDataRepository = testDataRepository;
            Coordinator = new AutomationProjectWriteCoordinator();
            Service = new AutomationProjectDataSourceService(catalog, projectData, assetFactory, managerFactory,
                testDataRepository, modelService, Cases, serializer, fileSystem, settings,
                Coordinator);
        }

        public AutomationProject Project { get; }
        public VersionInfo Version { get; }
        public IAutomationProjectDataSourceService Service { get; }
        public IProjectAssetsDataManager Assets { get; }
        public IAutomationProjectTestCaseService Cases { get; }
        public IAutomationProjectDataModelService ModelService { get; }
        public IProjectDataManager ProjectData { get; }
        public ITestDataRepositoryClient TestDataRepository { get; }
        public ProjectReferences CurrentReferences => references;
        public List<TestDataSource> RemoteSources { get; } = new();
        public IReferenceManager ReferenceManager { get; }
        public IAutomationProjectWriteCoordinator Coordinator { get; }
        public string Root => root;
        public void WriteSourceMetadata(TestDataSource source) =>
            serializer.Serialize(Path.Combine(root, "version", Constants.TestDataDirectory, source.DataSourceId + ".dat"), source);

        public void Dispose()
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
