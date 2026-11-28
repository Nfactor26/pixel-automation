#nullable enable
using Caliburn.Micro;
using ModelContextProtocol.Client;
using NUnit.Framework;
using NSubstitute;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Designer.ViewModels;
using Pixel.Automation.Designer.ViewModels.Mcp;
using Pixel.Automation.Mcp;
using Pixel.Automation.Projects;
using Pixel.Automation.Reference.Manager;
using Pixel.Automation.Reference.Manager.Contracts;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Scripting.CodeGeneration;
using Pixel.Scripting.Common.CSharp;
using Pixel.Scripting.Editor.Core.Contracts;
using Pixel.Scripting.Engine.CSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using JsonSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
public sealed class AutomationProjectPhaseTwoEndToEndFixture
{
    private const string BearerToken = "phase-two-offline-test-token";

    [Test, Explicit("Launches the Release WPF Designer composition root against a disposable inventory.")]
    public async Task ReleaseDesignerMcpFlowCreatesPublishesAndReadsBackAfterRestart()
    {
        var repositoryRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var builtDesignerDirectory = Path.Combine(repositoryRoot, ".builds", "Release", "Designer", "net10.0-windows");
        Assert.That(File.Exists(Path.Combine(builtDesignerDirectory, "pixel-design.exe")), Is.True,
            "Build Designer in Release before running this acceptance test.");

        var inventoryRoot = Path.Combine(Path.GetTempPath(), "Pixel.Designer.Mcp.Acceptance", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(inventoryRoot);
        var designerDirectory = Path.Combine(inventoryRoot, "Designer");
        StageDesignerBuildArtifacts(builtDesignerDirectory, designerDirectory);
        Directory.CreateDirectory(Path.Combine(designerDirectory, "Applications"));
        Directory.CreateDirectory(Path.Combine(designerDirectory, "Automations"));
        Directory.CreateDirectory(Path.Combine(designerDirectory, "logs"));
        var configPath = Path.Combine(designerDirectory, "appsettings.json");
        var configuration = JsonNode.Parse(await File.ReadAllTextAsync(configPath))!.AsObject();
        configuration["applicationSettings"]!["applicationDirectory"] = "Applications";
        configuration["applicationSettings"]!["automationDirectory"] = "Automations";
        configuration["applicationSettings"]!["isOfflineMode"] = "true";
        foreach (var referenceListName in new[] { "defaultEditorReferences", "defaultCodeReferences",
                     "defaultScriptReferences" })
        {
            var referenceList = configuration["applicationSettings"]![referenceListName]!.AsArray();
            for (var index = 0; index < referenceList.Count; index++)
            {
                var reference = referenceList[index]!.GetValue<string>();
                if (reference.StartsWith("./", StringComparison.Ordinal))
                {
                    referenceList[index] = Path.GetFullPath(Path.Combine(designerDirectory, reference[2..]));
                }
            }
        }
        var trustedPlatformAssemblies = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")?.ToString() ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Where(File.Exists)
            .Select(path => (JsonNode?)JsonValue.Create(path)).ToArray();
        configuration["applicationSettings"]!["defaultEditorReferences"] = new JsonArray(trustedPlatformAssemblies);
        configuration["userSettings"]!["showConsoleWindow"] = false;
        configuration["mcp"]!["enabled"] = true;
        var port = GetAvailablePort();
        configuration["mcp"]!["port"] = port;
        await File.WriteAllTextAsync(configPath, configuration.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var token = Guid.NewGuid().ToString("N");
        Process? designer = null;
        var completed = false;
        string projectId = string.Empty;
        string fixtureId = string.Empty;
        string caseId = string.Empty;
        string sourceId = string.Empty;
        string publishedAssemblyName = string.Empty;
        try
        {
            designer = StartDesigner(designerDirectory, token);
            await WaitForListenerAsync(port, designer);
            await using (var client = await CreateExternalClientAsync(port, token))
            {
                var discovery = await ReadAsync(client, "list_automation_projects");
                Assert.That(discovery.GetProperty("items").GetArrayLength(), Is.EqualTo(0));
                var project = await ReadAsync(client, "create_automation_project", Args(("name", "Live Flow Project")));
                projectId = project.GetProperty("project").GetProperty("projectId").GetString()!;
                const string version = "1.0.0.0";

                var references = await ReadAsync(client, "get_automation_project_references",
                    Args(("projectId", projectId), ("version", version)));
                await ReadAsync(client, "update_automation_project_references", Args(("projectId", projectId),
                    ("version", version), ("expectedRevision", references.GetProperty("revision").GetString()!),
                    ("scriptImports", new[] { "System", "System.Linq" })));
                var fixtures = await ReadAsync(client, "list_test_fixtures", Args(("projectId", projectId), ("version", version)));
                var fixture = await ReadAsync(client, "create_test_fixture", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", fixtures.GetProperty("revision").GetString()!), ("displayName", "Live Fixture")));
                fixtureId = fixture.GetProperty("fixtureId").GetString()!;
                var cases = await ReadAsync(client, "list_test_cases", Args(("projectId", projectId), ("version", version), ("fixtureId", fixtureId)));
                var testCase = await ReadAsync(client, "create_test_case", Args(("projectId", projectId), ("version", version),
                    ("fixtureId", fixtureId), ("expectedRevision", cases.GetProperty("revision").GetString()!),
                    ("displayName", "Live Case")));
                caseId = testCase.GetProperty("testCaseId").GetString()!;
                var model = await ReadAsync(client, "list_automation_data_model_files", Args(("projectId", projectId), ("version", version)));
                await ReadAsync(client, "add_automation_data_model_files", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", model.GetProperty("revision").GetString()!),
                    ("files", new[] { new Dictionary<string, object?>
                    {
                        ["fileName"] = "OrderRow.cs",
                        ["content"] = "namespace LiveFlow { public class OrderRow { public int Id { get; set; } } }"
                    } })));
                var dataSources = await ReadAsync(client, "list_test_data_sources", Args(("projectId", projectId), ("version", version)));
                var source = await ReadAsync(client, "create_test_data_source", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", dataSources.GetProperty("revision").GetString()!), ("name", "Live Orders"),
                    ("dataSource", "CsvFile"), ("targetTypeName", "LiveFlow.OrderRow"),
                    ("csvFileName", "orders.csv"), ("csvContent", "Id\n17"), ("hasHeader", true), ("delimiter", ",")));
                sourceId = source.GetProperty("dataSourceId").GetString()!;
                var savedCase = await ReadAsync(client, "get_test_case", Args(("projectId", projectId), ("version", version),
                    ("fixtureId", fixtureId), ("testCaseId", caseId)));
                await ReadAsync(client, "assign_test_case_data_source", Args(("projectId", projectId), ("version", version),
                    ("fixtureId", fixtureId), ("testCaseId", caseId), ("dataSourceId", sourceId),
                    ("expectedRevision", savedCase.GetProperty("revision").GetString()!)));
                var beforeSave = await ReadAsync(client, "get_automation_project", Args(("projectId", projectId), ("version", version)));
                await ReadAsync(client, "save_automation_project", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", beforeSave.GetProperty("revision").GetString()!)));
                var beforeReload = await ReadAsync(client, "get_automation_project", Args(("projectId", projectId), ("version", version)));
                await ReadAsync(client, "reload_automation_project", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", beforeReload.GetProperty("revision").GetString()!)));
                var beforePublish = await ReadAsync(client, "get_automation_project", Args(("projectId", projectId), ("version", version)));
                var published = await ReadAsync(client, "publish_automation_project", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", beforePublish.GetProperty("revision").GetString()!)));
                Assert.That(published.GetProperty("isPublished").GetBoolean(), Is.True);
                Assert.That(published.GetProperty("successorVersion").GetString(), Is.EqualTo("2.0.0.0"));
                publishedAssemblyName = published.GetProperty("assemblyName").GetString()!;
                var projectPath = Path.Combine(designerDirectory, "Automations", projectId);
                Assert.That(Directory.Exists(projectPath), Is.True);
                await File.WriteAllTextAsync(Path.Combine(inventoryRoot, "project-id.txt"), projectId);
            }

            designer.Kill(entireProcessTree: true);
            await designer.WaitForExitAsync();
            designer.Dispose();
            designer = StartDesigner(designerDirectory, token);
            await WaitForListenerAsync(port, designer);
            await using var restartedClient = await CreateExternalClientAsync(port, token);
            var restartedProjectId = await File.ReadAllTextAsync(Path.Combine(inventoryRoot, "project-id.txt"));
            var publishedVersion = await ReadAsync(restartedClient, "get_automation_project",
                Args(("projectId", restartedProjectId), ("version", "1.0.0.0")));
            var successorVersion = await ReadAsync(restartedClient, "get_automation_project",
                Args(("projectId", restartedProjectId), ("version", "2.0.0.0")));
            Assert.That(publishedVersion.GetProperty("requestedVersion").GetProperty("isPublished").GetBoolean(), Is.True);
            Assert.That(successorVersion.GetProperty("requestedVersion").GetProperty("isPublished").GetBoolean(), Is.False);

            foreach (var version in new[] { "1.0.0.0", "2.0.0.0" })
            {
                var fixtures = await ReadAsync(restartedClient, "list_test_fixtures",
                    Args(("projectId", projectId), ("version", version)));
                Assert.That(fixtures.GetProperty("items").EnumerateArray().Select(item =>
                    item.GetProperty("fixtureId").GetString()), Is.EquivalentTo(new[] { fixtureId }));
                var cases = await ReadAsync(restartedClient, "list_test_cases",
                    Args(("projectId", projectId), ("version", version), ("fixtureId", fixtureId)));
                Assert.That(cases.GetProperty("items").EnumerateArray().Select(item =>
                    item.GetProperty("testCaseId").GetString()), Is.EquivalentTo(new[] { caseId }));
                var assignedCase = await ReadAsync(restartedClient, "get_test_case",
                    Args(("projectId", projectId), ("version", version), ("fixtureId", fixtureId), ("testCaseId", caseId)));
                Assert.That(assignedCase.GetProperty("testDataId").GetString(), Is.EqualTo(sourceId));
                var sources = await ReadAsync(restartedClient, "list_test_data_sources",
                    Args(("projectId", projectId), ("version", version)));
                Assert.That(sources.GetProperty("items").EnumerateArray().Select(item =>
                    item.GetProperty("dataSourceId").GetString()), Does.Contain(sourceId));
                var savedSource = await ReadAsync(restartedClient, "get_test_data_source",
                    Args(("projectId", projectId), ("version", version), ("dataSourceId", sourceId)));
                Assert.That(savedSource.GetProperty("dataSourceId").GetString(), Is.EqualTo(sourceId));
                var versionDirectory = Path.Combine(designerDirectory, "Automations", projectId, version);
                Assert.That(File.Exists(Path.Combine(versionDirectory, "DataModel", "OrderRow.cs")), Is.True);
                Assert.That(File.Exists(Path.Combine(versionDirectory, "TestData", "orders.csv")), Is.True);
            }

            var publishedReferences = await ReadAsync(restartedClient, "get_automation_project_references",
                Args(("projectId", projectId), ("version", "1.0.0.0")));
            var publishedWrite = await restartedClient.CallToolAsync("update_automation_project_references", Args(
                ("projectId", projectId), ("version", "1.0.0.0"),
                ("expectedRevision", publishedReferences.GetProperty("revision").GetString()!),
                ("scriptImports", Array.Empty<string>())));
            Assert.That(publishedWrite.IsError, Is.True);
            Assert.That(GetToolError(publishedWrite).GetProperty("code").GetString(), Is.EqualTo("PublishedVersionNotEditable"));
            Assert.That(publishedAssemblyName, Is.Not.Null.And.Not.Empty);
            Assert.That(File.Exists(Path.Combine(designerDirectory, "Automations", projectId, "1.0.0.0", "References",
                publishedAssemblyName + ".dll")), Is.True, "The published versioned model assembly should exist.");
            completed = true;
        }
        finally
        {
            if (designer is { HasExited: false })
            {
                designer.Kill(entireProcessTree: true);
                await designer.WaitForExitAsync();
            }
            designer?.Dispose();
            if (completed && Directory.Exists(inventoryRoot)) await DeleteDisposableInventoryAsync(inventoryRoot);
            else TestContext.Progress.WriteLine($"Disposable Designer acceptance inventory retained for diagnostics: {inventoryRoot}");
        }
    }

    [Test]
    public async Task FullProjectFlowSurvivesFreshServicesAndKeepsUnrelatedEditorUntouched()
    {
        var inventoryRoot = Path.Combine(Path.GetTempPath(), "Pixel.Automation.PhaseTwo", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(inventoryRoot);
        string? createdProjectId = null;
        string? createdFixtureId = null;
        string? createdCaseId = null;
        string? createdSourceId = null;
        try
        {
            var settings = CreateSettings(Path.Combine(inventoryRoot, "Automations"));
            Directory.CreateDirectory(settings.AutomationDirectory);
            var services = CreateServices(settings);
            var preexistingProject = SeedPreexistingWorkflowProject(settings, services.Serializer);
            await using (var session = await StartClientAsync(services))
            {
                var client = session.Client;
                var projectsBefore = await ReadAsync(client, "list_automation_projects");
                Assert.That(projectsBefore.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
                Assert.That(projectsBefore.GetProperty("items").EnumerateArray().Any(item =>
                    item.GetProperty("projectId").GetString() == preexistingProject.Project.ProjectId), Is.True);

                var created = await ReadAsync(client, "create_automation_project", Args(("name", "Phase Two Flow")));
                var projectId = createdProjectId = created.GetProperty("project").GetProperty("projectId").GetString()!;
                const string version = "1.0.0.0";
                var dataDirectory = settings.AutomationDirectory;
                var project = services.Persistence.GetProjectById(projectId);
                Assert.That(project, Is.Not.Null);
                var projectFileSystem = new ProjectFileSystem(services.Serializer, settings);
                projectFileSystem.Initialize(project!, project!.LatestActiveVersion);

                var savedReferences = await services.Persistence.ReadProjectReferencesAsync(project, project.LatestActiveVersion);
                savedReferences.ControlReferences.Add(new ControlReference("sample-app", "sample-control", new Version(1, 0)));
                savedReferences.PrefabReferences.Add(new PrefabReference("sample-app", "sample-prefab", new VersionInfo(new Version(1, 0))));
                services.Serializer.Serialize(projectFileSystem.ReferencesFile, savedReferences);

                var editorReferences = await ReadAsync(client, "get_automation_project_references",
                    Args(("projectId", projectId), ("version", version)));
                var updatedEditorReferences = await ReadAsync(client, "update_automation_project_references", Args(
                    ("projectId", projectId), ("version", version),
                    ("expectedRevision", editorReferences.GetProperty("revision").GetString()!),
                    ("scriptImports", new[] { "System", "System.Linq" })));
                Assert.That(updatedEditorReferences.GetProperty("scriptImports").GetArrayLength(), Is.EqualTo(2));

                var controlReferences = await ReadAsync(client, "list_automation_project_control_references",
                    Args(("projectId", projectId), ("version", version)));
                Assert.That(controlReferences.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
                var controlRevision = await ReadAsync(client, "get_automation_project_references",
                    Args(("projectId", projectId), ("version", version)));
                await ReadAsync(client, "set_automation_project_control_reference_version", Args(
                    ("projectId", projectId), ("version", version),
                    ("expectedRevision", controlRevision.GetProperty("revision").GetString()!),
                    ("applicationId", "sample-app"), ("controlId", "sample-control"), ("controlVersion", "2.0")));

                var fixtureList = await ReadAsync(client, "list_test_fixtures", Args(("projectId", projectId), ("version", version)));
                var fixture = await ReadAsync(client, "create_test_fixture", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", fixtureList.GetProperty("revision").GetString()!), ("displayName", "Smoke Fixture")));
                var fixtureId = createdFixtureId = fixture.GetProperty("fixtureId").GetString()!;
                var caseList = await ReadAsync(client, "list_test_cases", Args(("projectId", projectId), ("version", version), ("fixtureId", fixtureId)));
                var testCase = await ReadAsync(client, "create_test_case", Args(("projectId", projectId), ("version", version),
                    ("fixtureId", fixtureId), ("expectedRevision", caseList.GetProperty("revision").GetString()!),
                    ("displayName", "Order smoke")));
                var caseId = createdCaseId = testCase.GetProperty("testCaseId").GetString()!;

                var modelFiles = await ReadAsync(client, "list_automation_data_model_files", Args(("projectId", projectId), ("version", version)));
                var modelRevision = modelFiles.GetProperty("revision").GetString()!;
                var modelResult = await ReadAsync(client, "add_automation_data_model_files", Args(
                    ("projectId", projectId), ("version", version), ("expectedRevision", modelRevision),
                    ("files", new[] { new Dictionary<string, object?>
                    {
                        ["fileName"] = "OrderRow.cs",
                        ["content"] = "namespace PhaseTwo { public class OrderRow { public int Id { get; set; } } }"
                    } })));
                Assert.That(modelResult.GetProperty("files").EnumerateArray().Any(file => file.GetString() == "OrderRow.cs"), Is.True);

                var sources = await ReadAsync(client, "list_test_data_sources", Args(("projectId", projectId), ("version", version)));
                var source = await ReadAsync(client, "create_test_data_source", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", sources.GetProperty("revision").GetString()!), ("name", "Order rows"),
                    ("dataSource", "CsvFile"), ("targetTypeName", "PhaseTwo.OrderRow"),
                    ("csvFileName", "orders.csv"), ("csvContent", "Id\n42"), ("hasHeader", true), ("delimiter", ",")));
                var sourceId = createdSourceId = source.GetProperty("dataSourceId").GetString()!;
                Assert.That(source.GetProperty("targetTypeName").GetString(), Is.EqualTo("PhaseTwo.OrderRow"));

                var caseDetail = await ReadAsync(client, "get_test_case", Args(("projectId", projectId), ("version", version),
                    ("fixtureId", fixtureId), ("testCaseId", caseId)));
                await ReadAsync(client, "assign_test_case_data_source", Args(("projectId", projectId), ("version", version),
                    ("fixtureId", fixtureId), ("testCaseId", caseId), ("dataSourceId", sourceId),
                    ("expectedRevision", caseDetail.GetProperty("revision").GetString()!)));

                var beforeSave = await ReadAsync(client, "get_automation_project", Args(("projectId", projectId), ("version", version)));
                await ReadAsync(client, "save_automation_project", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", beforeSave.GetProperty("revision").GetString()!)));
                var beforeReload = await ReadAsync(client, "get_automation_project", Args(("projectId", projectId), ("version", version)));
                await ReadAsync(client, "reload_automation_project", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", beforeReload.GetProperty("revision").GetString()!)));
                var beforePublish = await ReadAsync(client, "get_automation_project", Args(("projectId", projectId), ("version", version)));
                var published = await ReadAsync(client, "publish_automation_project", Args(("projectId", projectId), ("version", version),
                    ("expectedRevision", beforePublish.GetProperty("revision").GetString()!)));
                Assert.That(published.GetProperty("isPublished").GetBoolean(), Is.True);
                Assert.That(published.GetProperty("successorVersion").GetString(), Is.EqualTo("2.0.0.0"));

                var blocked = await client.CallToolAsync("update_automation_project_references", Args(
                    ("projectId", projectId), ("version", version), ("expectedRevision", "ignored"),
                    ("scriptImports", Array.Empty<string>())));
                Assert.That(blocked.IsError, Is.True);
                Assert.That(GetToolError(blocked).GetProperty("code").GetString(), Is.EqualTo("PublishedVersionNotEditable"));

                var localProject = services.Persistence.GetProjectById(projectId)!;
                Assert.That(localProject.AvailableVersions.Select(item => item.Version.ToString()),
                    Does.Contain("1.0.0.0").And.Contain("2.0.0.0"));
                Assert.That(File.Exists(Path.Combine(projectFileSystem.DataModelDirectory, "OrderRow.cs")), Is.True);
                Assert.That(services.Persistence.GetProjectVersionRevision(projectId, localProject.AvailableVersions[0]), Is.Not.Empty);
                Assert.That(services.DirtyEditor.HasUnsavedChanges, Is.True, "An unrelated dirty editor must not be touched.");
                await services.DirtyEditor.DidNotReceive().SaveProjectAsync();
            }

            var restarted = CreateServices(settings);
            await using var restartedSession = await StartClientAsync(restarted);
            var discovered = await ReadAsync(restartedSession.Client, "list_automation_projects");
            Assert.That(discovered.GetProperty("items").EnumerateArray().Any(item =>
                item.GetProperty("projectId").GetString() == createdProjectId), Is.True);
            var restartedProject = restarted.Persistence.GetAllProjects().Single(item => item.ProjectId == createdProjectId);
            Assert.That(restartedProject.ProjectId, Is.EqualTo(createdProjectId));
            var publishedVersion = await ReadAsync(restartedSession.Client, "get_automation_project",
                Args(("projectId", restartedProject.ProjectId), ("version", "1.0.0.0")));
            var successorVersion = await ReadAsync(restartedSession.Client, "get_automation_project",
                Args(("projectId", restartedProject.ProjectId), ("version", "2.0.0.0")));
            Assert.That(publishedVersion.GetProperty("requestedVersion").GetProperty("isPublished").GetBoolean(), Is.True);
            Assert.That(successorVersion.GetProperty("requestedVersion").GetProperty("isPublished").GetBoolean(), Is.False);

            var publishedReferences = await restarted.Persistence.ReadProjectReferencesAsync(restartedProject,
                restartedProject.AvailableVersions.Single(item => item.Version.ToString() == "1.0.0.0"));
            Assert.That(publishedReferences.ControlReferences.Single().Version, Is.EqualTo(new Version(2, 0)));
            Assert.That(publishedReferences.PrefabReferences, Has.Count.EqualTo(1));

            var publishedData = new ProjectFileSystem(restarted.Serializer, settings);
            publishedData.Initialize(restartedProject, restartedProject.AvailableVersions.Single(item => item.Version.ToString() == "1.0.0.0"));
            var fixtureMembership = await restarted.FixtureService.ListFixturesAsync(restartedProject.ProjectId, new Version(1, 0, 0, 0));
            Assert.That(fixtureMembership.Items.Single().FixtureId, Is.EqualTo(createdFixtureId));
            var caseMembership = await restarted.CaseService.ListCasesAsync(restartedProject.ProjectId, new Version(1, 0, 0, 0), fixtureMembership.Items.Single().FixtureId);
            Assert.That(caseMembership.Items.Single().TestCaseId, Is.EqualTo(createdCaseId));
            var assignedCase = await restarted.CaseService.GetCaseAsync(restartedProject.ProjectId, new Version(1, 0, 0, 0),
                fixtureMembership.Items.Single().FixtureId, caseMembership.Items.Single().TestCaseId);
            Assert.That(assignedCase.TestDataId, Is.EqualTo(createdSourceId));
            var sourceDetail = await restarted.DataSourceService.GetDataSourceAsync(restartedProject.ProjectId,
                new Version(1, 0, 0, 0), createdSourceId!);
            Assert.That(sourceDetail.DataSourceId, Is.EqualTo(createdSourceId));
            Assert.That(File.Exists(Path.Combine(publishedData.DataModelDirectory, "OrderRow.cs")), Is.True);
            var successorFixtureMembership = await restarted.FixtureService.ListFixturesAsync(restartedProject.ProjectId,
                new Version(2, 0, 0, 0));
            Assert.That(successorFixtureMembership.Items.Single().FixtureId, Is.EqualTo(createdFixtureId));
            var successorCases = await restarted.CaseService.ListCasesAsync(restartedProject.ProjectId,
                new Version(2, 0, 0, 0), createdFixtureId!);
            Assert.That(successorCases.Items.Single().TestCaseId, Is.EqualTo(createdCaseId));
            var successorCase = await restarted.CaseService.GetCaseAsync(restartedProject.ProjectId, new Version(2, 0, 0, 0),
                createdFixtureId!, createdCaseId!);
            Assert.That(successorCase.TestDataId, Is.EqualTo(createdSourceId));
            var preservedProject = restarted.Persistence.GetProjectById(preexistingProject.Project.ProjectId)!;
            var preservedVersion = preservedProject.AvailableVersions.Single();
            var preservedFileSystem = new ProjectFileSystem(restarted.Serializer, settings);
            preservedFileSystem.Initialize(preservedProject, preservedVersion);
            Assert.That(await File.ReadAllTextAsync(preservedFileSystem.ProcessFile), Is.EqualTo(preexistingProject.WorkflowJson));
            var preservedReferences = await restarted.Persistence.ReadProjectReferencesAsync(preservedProject, preservedVersion);
            Assert.That(preservedReferences.PrefabReferences.Single().PrefabId, Is.EqualTo("legacy-prefab"));
        }
        finally
        {
            if (Directory.Exists(inventoryRoot)) Directory.Delete(inventoryRoot, recursive: true);
        }
    }

    private static Harness CreateServices(ApplicationSettings settings)
    {
        var serializer = new JsonSerializer();
        var applicationFileSystem = new ApplicationFileSystem(settings);
        var projectsClient = Substitute.For<IAutomationsRepositoryClient>();
        var referenceRepository = Substitute.For<IReferencesRepositoryClient>();
        var projectFiles = Substitute.For<IProjectFilesRepositoryClient>();
        var persistence = new ProjectDataManager(serializer, projectsClient, referenceRepository, projectFiles,
            applicationFileSystem, settings);
        var catalog = new AutomationProjectCatalog(persistence);
        var coordinator = new AutomationProjectWriteCoordinator();
        var fixtures = Substitute.For<IFixturesRepositoryClient>();
        var tests = Substitute.For<ITestsRepositoryClient>();
        var testData = Substitute.For<ITestDataRepositoryClient>();
        var assetsFactory = new DataManagerFactory(settings, applicationFileSystem, serializer, projectFiles, fixtures,
            tests, testData);
        var referenceFactory = new ReferenceManagerFactory(settings, referenceRepository);
        var dataModelService = new AutomationProjectDataModelService(catalog, persistence, new WorkspaceManagerFactory(),
            applicationFileSystem, serializer, settings, coordinator);
        var caseService = new AutomationProjectTestCaseService(catalog, persistence, assetsFactory, serializer,
            applicationFileSystem, settings, coordinator, testData);
        var fixtureService = new AutomationProjectFixtureService(catalog, persistence, assetsFactory, referenceFactory,
            serializer, applicationFileSystem, settings, coordinator);
        var dataSourceService = new AutomationProjectDataSourceService(catalog, persistence, assetsFactory, referenceFactory,
            testData, dataModelService, caseService, serializer, applicationFileSystem, settings, coordinator);
        var controlCatalog = Substitute.For<IAutomationControlVersionCatalog>();
        controlCatalog.GetControlVersions("sample-app", "sample-control")
            .Returns(new AutomationControlVersionCatalogEntry(true, new[] { new Version(1, 0), new Version(2, 0) }));
        var referenceService = new AutomationProjectReferenceService(catalog, persistence, referenceFactory, controlCatalog,
            coordinator, serializer, settings);
        var publishService = new AutomationProjectPublishService(catalog, persistence, assetsFactory, dataModelService,
            new ScriptEngineFactory(), applicationFileSystem, settings, serializer, coordinator);
        var classGenerator = new CodeGenerator();
        var creationService = new AutomationProjectCreationService(catalog, serializer, persistence, applicationFileSystem,
            classGenerator, referenceFactory, settings);
        var registry = new DesignerAutomationProjectSessionRegistry();
        var dirtyProject = new AutomationProject { ProjectId = "unrelated-dirty", Name = "Unrelated dirty", Namespace = "Unrelated" };
        dirtyProject.AvailableVersions.Add(new VersionInfo(new Version(1, 0)) { IsActive = true });
        var dirtyEditor = Substitute.For<Pixel.Automation.Editor.Core.Interfaces.IAutomationEditor>();
        dirtyEditor.CurrentProject.Returns(dirtyProject);
        dirtyEditor.CurrentVersion.Returns(dirtyProject.LatestActiveVersion);
        dirtyEditor.HasUnsavedChanges.Returns(true);
        registry.Attach(() => new[] { dirtyEditor });
        var platformProvider = Substitute.For<IPlatformProvider>();
        platformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        var home = Substitute.For<IHome>();
        var management = new DesignerAutomationProjectManagementService(catalog, registry, creationService, home,
            platformProvider, coordinator, referenceService, fixtureService, caseService, dataModelService,
            dataSourceService, publishService);
        return new Harness(persistence, serializer, catalog, fixtureService, caseService, dataSourceService, dirtyEditor, management);
    }

    private static ApplicationSettings CreateSettings(string automationDirectory) => new()
    {
        AutomationDirectory = automationDirectory,
        ApplicationDirectory = Path.Combine(Path.GetDirectoryName(automationDirectory)!, "Applications"),
        IsOfflineMode = true,
        DefaultEditorReferences = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")?.ToString()?.Split(Path.PathSeparator)
            .Where(File.Exists).ToArray() ?? Array.Empty<string>(),
        DefaultCodeReferences = new[] { typeof(TestDataSource).Assembly.Location, typeof(TestDataSource).Assembly.Location },
        DefaultScriptReferences = new[] { typeof(TestDataSource).Assembly.Location, typeof(TestDataSource).Assembly.Location },
        DefaultScriptImports = new[] { "System", "System.Linq" },
        WhiteListedReferences = new[] { "System.Runtime", "System.Private.CoreLib" }
    };

    private static (AutomationProject Project, string WorkflowJson) SeedPreexistingWorkflowProject(
        ApplicationSettings settings, JsonSerializer serializer)
    {
        var project = new AutomationProject
        {
            ProjectId = Guid.NewGuid().ToString(),
            Name = "Preexisting Workflow Project",
            Namespace = "Preexisting.Workflow"
        };
        var version = new VersionInfo(new Version(1, 0, 0, 0)) { IsActive = true };
        project.AvailableVersions.Add(version);
        var applicationFileSystem = new ApplicationFileSystem(settings);
        Directory.CreateDirectory(applicationFileSystem.GetAutomationProjectDirectory(project));
        serializer.Serialize(applicationFileSystem.GetAutomationProjectFile(project), project);
        var projectFileSystem = new ProjectFileSystem(serializer, settings);
        projectFileSystem.Initialize(project, version);
        Directory.CreateDirectory(projectFileSystem.WorkingDirectory);
        var processRoot = new Entity("persisted workflow root", "workflow");
        serializer.Serialize(projectFileSystem.ProcessFile, processRoot);
        var references = new ProjectReferences();
        references.PrefabReferences.Add(new PrefabReference("legacy-app", "legacy-prefab", new VersionInfo(new Version(3, 0))));
        serializer.Serialize(projectFileSystem.ReferencesFile, references);
        return (project, serializer.Serialize(processRoot));
    }

    private static async Task<ClientSession> StartClientAsync(Harness services)
    {
        var port = GetAvailablePort();
        var endpoint = await McpEndpoint.StartAsync(new McpEndpointOptions(port, BearerToken),
            configureServices: collection => collection.AddAutomationProjectMcpServices(services.Catalog, services.Management),
            configureAdditionalTools: builder => builder.AddAutomationProjectMcpTools());
        try
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint.EndpointUri,
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
            });
            return new ClientSession(await McpClient.CreateAsync(transport), endpoint);
        }
        catch
        {
            await endpoint.DisposeAsync();
            throw;
        }
    }

    private static Dictionary<string, object?> Args(params (string Name, object? Value)[] values) =>
        values.ToDictionary(value => value.Name, value => value.Value);

    private static async Task<JsonElement> ReadAsync(McpClient client, string name,
        IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var result = await client.CallToolAsync(name, arguments);
        Assert.That(result.IsError, Is.Not.True, $"{name} returned an MCP error: {GetToolError(result).GetRawText()}");
        Assert.That(result.StructuredContent.HasValue, Is.True, $"{name} did not return structured content.");
        return result.StructuredContent!.Value;
    }

    private static JsonElement GetToolError(ModelContextProtocol.Protocol.CallToolResult result)
    {
        var text = result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Single().Text;
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static Process StartDesigner(string workingDirectory, string token)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(workingDirectory, "pixel-design.exe"))
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        startInfo.Environment["PIXEL_DESIGNER_MCP_BEARER_TOKEN"] = token;
        return Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the Release Designer process.");
    }

    private static async Task WaitForListenerAsync(int port, Process designer)
    {
        var timeout = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < timeout)
        {
            if (designer.HasExited) throw new InvalidOperationException($"Designer exited during startup with code {designer.ExitCode}.");
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(System.Net.IPAddress.Loopback, port);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(250);
            }
        }
        throw new TimeoutException($"Designer MCP endpoint did not start on loopback port {port}.");
    }

    private static async Task<McpClient> CreateExternalClientAsync(int port, string token)
    {
        Exception? lastFailure = null;
        var timeout = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < timeout)
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{port}/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" }
            });
            try
            {
                return await McpClient.CreateAsync(transport);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or SocketException)
            {
                lastFailure = exception;
                await Task.Delay(300);
            }
        }
        throw new TimeoutException("The Designer MCP endpoint did not accept SDK discovery after its listener became available.", lastFailure);
    }

    private static void StageDesignerBuildArtifacts(string source, string destination)
    {
        var sourceInfo = new DirectoryInfo(source);
        if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("The Release Designer build directory cannot be a reparse point.");

        Directory.CreateDirectory(destination);
        var requiredDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Extensions", "Plugins", "refs", "Resources", "runtimes", "Scripts"
        };
        var excludedMutableDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Applications", "Automations", "logs", "log", "Temp", "tmp", "UserData", "LocalData", ".playwright"
        };
        var requiredRootFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "appsettings.json", "Plugins.json", "playwright.ps1"
        };

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly))
        {
            var fileInfo = new FileInfo(file);
            if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0 ||
                !(requiredRootFiles.Contains(fileInfo.Name) ||
                  fileInfo.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                  fileInfo.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                  fileInfo.Name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                  fileInfo.Name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            File.Copy(file, Path.Combine(destination, fileInfo.Name), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.TopDirectoryOnly))
        {
            var directoryInfo = new DirectoryInfo(directory);
            if ((directoryInfo.Attributes & FileAttributes.ReparsePoint) != 0 ||
                excludedMutableDirectories.Contains(directoryInfo.Name) ||
                !requiredDirectories.Contains(directoryInfo.Name))
            {
                continue;
            }
            CopyBuildDirectory(directory, Path.Combine(destination, directoryInfo.Name), excludedMutableDirectories);
        }
    }

    private static void CopyBuildDirectory(string source, string destination,
        IReadOnlySet<string> excludedMutableDirectories)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly))
        {
            var fileInfo = new FileInfo(file);
            if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0 ||
                fileInfo.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            File.Copy(file, Path.Combine(destination, fileInfo.Name), overwrite: true);
        }
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.TopDirectoryOnly))
        {
            var directoryInfo = new DirectoryInfo(directory);
            if ((directoryInfo.Attributes & FileAttributes.ReparsePoint) != 0 ||
                excludedMutableDirectories.Contains(directoryInfo.Name))
            {
                continue;
            }
            CopyBuildDirectory(directory, Path.Combine(destination, directoryInfo.Name), excludedMutableDirectories);
        }
    }

    private static async Task DeleteDisposableInventoryAsync(string inventoryRoot)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(inventoryRoot, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                await Task.Delay(250);
            }
            catch (UnauthorizedAccessException) when (attempt < 4)
            {
                await Task.Delay(250);
            }
        }

        Directory.Delete(inventoryRoot, recursive: true);
    }

    private sealed record Harness(IProjectDataManager Persistence, JsonSerializer Serializer, IAutomationProjectCatalog Catalog,
        IAutomationProjectFixtureService FixtureService, IAutomationProjectTestCaseService CaseService,
        IAutomationProjectDataSourceService DataSourceService,
        Pixel.Automation.Editor.Core.Interfaces.IAutomationEditor DirtyEditor,
        IAutomationProjectManagementService Management);

    private sealed class ClientSession : IAsyncDisposable
    {
        private readonly McpEndpoint endpoint;
        public McpClient Client { get; }

        public ClientSession(McpClient client, McpEndpoint endpoint)
        {
            Client = client;
            this.endpoint = endpoint;
        }

        public async ValueTask DisposeAsync()
        {
            try { await Client.DisposeAsync(); }
            finally { await endpoint.DisposeAsync(); }
        }
    }
}
