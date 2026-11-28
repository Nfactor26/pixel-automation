#nullable enable
using ModelContextProtocol.Client;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Mcp;
using Pixel.Automation.Projects;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using System.IO;
using RuntimeJsonSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;
using System.Net.Sockets;
using System.Text.Json;

namespace Pixel.Automation.Mcp.Tests;

[TestFixture]
public sealed class AutomationProjectMcpToolsFixture
{
    private const string BearerToken = "automation-project-test-token";

    [Test]
    public async Task ProjectToolsDiscoverAndReadExactVersionsWithoutAnEditorSession()
    {
        var projectDataManager = Substitute.For<IProjectDataManager>();
        var projects = new[]
        {
            CreateProject("open-project", "Open project", ("1.0", false), ("1.1", true), ("2.0", true)),
            CreateProject("closed-project", "Closed project", ("0.9", false), ("1.0", false))
        };
        projectDataManager.GetAllProjects().Returns(_ => projects);
        projectDataManager.GetProjectById("open-project").Returns(projects[0]);
        projectDataManager.GetProjectVersionRevision("open-project", Arg.Any<VersionInfo>()).Returns("revision-open-1.0");
        var catalog = new AutomationProjectCatalog(projectDataManager);
        var managementService = Substitute.For<IAutomationProjectManagementService>();
        var emptyDataSourceDetail = new AutomationProjectDataSourceDetail("open-project", "1.0", "empty-revision",
            "empty-source", "Empty Data Source", "Default", DataSource.Code, "EmptyModel",
            "TestData/empty-source.csx", "IEnumerable<EmptyModel> GetDataRows() { yield return new EmptyModel(); }",
            null, null, false, null, true);
        managementService.EnsureEmptyDataSourceAsync("open-project", new Version(1, 0), Arg.Any<CancellationToken>())
            .Returns(emptyDataSourceDetail);
        var createdDetail = new AutomationProjectVersionDetail(
            new AutomationProjectSummary("created-project", "Created project",
                new[] { new AutomationProjectVersionSummary("1.0.0.0", true, false) }, "1.0.0.0"),
            new AutomationProjectVersionSummary("1.0.0.0", true, false), "created-revision");
        managementService.CreateProjectAsync("Created project", Arg.Any<CancellationToken>()).Returns(createdDetail);
        managementService.CreateProjectAsync("Partial project", Arg.Any<CancellationToken>()).Returns<Task<AutomationProjectVersionDetail>>(_ =>
            throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.ScaffoldPartialFailure,
                "Initial asset persistence failed.", "partial-project"));
        managementService.SaveProjectAsync("open-project", new Version(1, 0), "revision-open-1.0",
            Arg.Any<CancellationToken>()).Returns(createdDetail);
        managementService.PublishProjectAsync("open-project", new Version(1, 0), "revision-open-1.0",
            Arg.Any<CancellationToken>()).Returns(new AutomationProjectPublishResult("open-project", "1.0",
                "published-revision", "Sample.v1.0", true, null, Array.Empty<string>()));
        managementService.ReloadProjectAsync("open-project", new Version(1, 0), "revision-open-1.0",
            Arg.Any<CancellationToken>()).Returns<Task<AutomationProjectVersionDetail>>(_ =>
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.DirtyReloadConflict,
                    "The target has unsaved edits.", "open-project"));
        var projectReferences = new AutomationProjectReferencesDetail("open-project", "1.0", "revision-open-1.0",
            new[] { "common.dll" }, new[] { "model.dll" }, new[] { "script-editor.dll" },
            new[] { "script-engine.dll" }, new[] { "System" }, new[] { "allowed" });
        var clearedReferences = projectReferences with { Revision = "references-revision", ScriptImports = Array.Empty<string>() };
        managementService.GetProjectReferencesAsync("open-project", new Version(1, 0), Arg.Any<CancellationToken>())
            .Returns(projectReferences);
        managementService.UpdateProjectReferencesAsync("open-project", new Version(1, 0), "revision-open-1.0",
            Arg.Any<EditorReferencesUpdate>(), Arg.Any<CancellationToken>()).Returns(clearedReferences);
        managementService.ListControlReferencesAsync("open-project", new Version(1, 0), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<AutomationProjectControlReference>>(new[]
            {
                new AutomationProjectControlReference("app-1", "control-1", "1.0")
            });
        managementService.SetControlReferenceVersionAsync("open-project", new Version(1, 0), "revision-open-1.0",
            "app-1", "control-1", new Version(2, 0), Arg.Any<CancellationToken>()).Returns(createdDetail);
        var fixtureSummary = new AutomationProjectFixtureSummary("fixture-1", "Smoke", "Default", null,
            1, false, 0, 1, 0, new Dictionary<string, string>());
        var fixtureDetail = new AutomationProjectFixtureDetail("open-project", "1.0", "fixture-revision",
            "fixture-1", "Smoke", "Default", null, 1, false, 0, 1, Array.Empty<string>(),
            new Dictionary<string, string>());
        managementService.ListTestFixturesAsync("open-project", new Version(1, 0), Arg.Any<CancellationToken>())
            .Returns(new AutomationProjectFixtureList("open-project", "1.0", "fixture-revision", new[] { fixtureSummary }));
        managementService.GetTestFixtureAsync("open-project", new Version(1, 0), "fixture-1", Arg.Any<CancellationToken>())
            .Returns(fixtureDetail);
        managementService.CreateTestFixtureAsync("open-project", new Version(1, 0), "revision-open-1.0",
            Arg.Any<AutomationProjectFixtureCreateRequest>(), Arg.Any<CancellationToken>()).Returns(fixtureDetail);
        managementService.UpdateTestFixtureAsync("open-project", new Version(1, 0), "revision-open-1.0", "fixture-1",
            Arg.Any<AutomationProjectFixtureUpdateRequest>(), Arg.Any<CancellationToken>()).Returns(fixtureDetail);
        managementService.DeleteTestFixtureAsync("open-project", new Version(1, 0), "revision-open-1.0", "fixture-1",
            false, Arg.Any<CancellationToken>()).Returns(createdDetail);
        var caseSummary = new AutomationProjectTestCaseSummary("case-1", "fixture-1", "Smoke case", null,
            1, false, 19, 7, "Default", null, new Dictionary<string, string>());
        var caseDetail = new AutomationProjectTestCaseDetail("open-project", "1.0", "fixture-1", "case-1",
            "case-revision", "Smoke case", null, 1, false, 19, 7, "Default", null, new Dictionary<string, string>());
        managementService.ListTestCasesAsync("open-project", new Version(1, 0), "fixture-1", Arg.Any<CancellationToken>())
            .Returns(new AutomationProjectTestCaseList("open-project", "1.0", "fixture-1", "cases-revision", new[] { caseSummary }));
        managementService.GetTestCaseAsync("open-project", new Version(1, 0), "fixture-1", "case-1", Arg.Any<CancellationToken>()).Returns(caseDetail);
        managementService.CreateTestCaseAsync("open-project", new Version(1, 0), "fixture-1", "cases-revision",
            Arg.Any<AutomationProjectTestCaseCreateRequest>(), Arg.Any<CancellationToken>()).Returns(caseDetail);
        managementService.UpdateTestCaseAsync("open-project", new Version(1, 0), "fixture-1", "case-1", "case-revision",
            Arg.Any<AutomationProjectTestCaseUpdateRequest>(), Arg.Any<CancellationToken>()).Returns(caseDetail);
        managementService.AssignTestCaseDataSourceAsync("open-project", new Version(1, 0), "fixture-1", "case-1",
            "empty-source", "case-revision", Arg.Any<CancellationToken>()).Returns(caseDetail with { TestDataId = "empty-source" });
        managementService.DeleteTestCaseAsync("open-project", new Version(1, 0), "fixture-1", "case-1", "case-revision",
            null, Arg.Any<CancellationToken>()).Returns(createdDetail);
        var modelFiles = new AutomationProjectDataModelFileList("open-project", "1.0", "model-revision",
            new[] { new AutomationProjectDataModelFileSummary("OrderRow.cs", "file-revision") });
        managementService.ListDataModelFilesAsync("open-project", new Version(1, 0), Arg.Any<CancellationToken>())
            .Returns(modelFiles);
        managementService.GetDataModelFileAsync("open-project", new Version(1, 0), "OrderRow.cs", Arg.Any<CancellationToken>())
            .Returns(new AutomationProjectDataModelFileResult("open-project", "1.0", "OrderRow.cs", "model-revision", "namespace Example {}"));
        managementService.AddDataModelFilesAsync("open-project", new Version(1, 0), "model-revision",
            Arg.Any<IReadOnlyList<AutomationProjectDataModelFile>>(), false, Arg.Any<CancellationToken>())
            .Returns(new AutomationProjectDataModelWriteResult("open-project", "1.0", "added-revision",
                new[] { "OrderRow.cs" }, new AutomationProjectDataModelImpact(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>())));
        managementService.UpdateDataModelFilesAsync("open-project", new Version(1, 0), "added-revision",
            Arg.Any<IReadOnlyList<AutomationProjectDataModelFile>>(), false, Arg.Any<CancellationToken>())
            .Returns(new AutomationProjectDataModelWriteResult("open-project", "1.0", "updated-revision",
                new[] { "OrderRow.cs" }, new AutomationProjectDataModelImpact(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>())));
        managementService.DeleteTestFixtureAsync("open-project", new Version(1, 0), "revision-open-1.0", "fixture-populated",
            false, Arg.Any<CancellationToken>()).Returns<Task<AutomationProjectVersionDetail>>(_ =>
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.FixtureDeletionConfirmationRequired,
                    "Explicit confirmation is required.", "open-project", entityId: "fixture-populated"));
        managementService.DeleteTestFixtureAsync("open-project", new Version(1, 0), "prior-revision", "fixture-partial",
            false, Arg.Any<CancellationToken>()).Returns<Task<AutomationProjectVersionDetail>>(_ =>
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.FixturePartialFailure,
                    "Deletion is incomplete; retry with currentRevision.", "open-project", entityId: "fixture-partial",
                    currentRevision: "recovery-revision"));
        var port = GetAvailablePort();
        await using var endpoint = await McpEndpoint.StartAsync(new McpEndpointOptions(port, BearerToken),
            configureServices: services => services.AddAutomationProjectMcpServices(catalog, managementService),
            configureAdditionalTools: serverBuilder => serverBuilder.AddAutomationProjectMcpTools());

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint.EndpointUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
        });
        await using var client = await McpClient.CreateAsync(transport);

        var tools = await client.ListToolsAsync();
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("list_automation_projects"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("get_automation_project"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("create_automation_project"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("save_automation_project"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("publish_automation_project"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("reload_automation_project"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("get_automation_project_references"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("update_automation_project_references"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("list_automation_project_control_references"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("set_automation_project_control_reference_version"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("list_test_fixtures"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("get_test_fixture"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("create_test_fixture"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("update_test_fixture"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("delete_test_fixture"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("list_test_cases"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("get_test_case"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("create_test_case"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("update_test_case"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("delete_test_case"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("assign_test_case_data_source"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("list_automation_data_model_files"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("get_automation_data_model_file"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("add_automation_data_model_files"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("update_automation_data_model_files"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("list_test_data_sources"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("ensure_test_data_source_empty"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("get_test_data_source"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("create_test_data_source"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("update_test_data_source"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("rename_test_data_source"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("delete_test_data_source"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("list_test_data_source_groups"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("create_test_data_source_group"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("rename_test_data_source_group"));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("move_test_data_source"));

        var ensureEmpty = await client.CallToolAsync("ensure_test_data_source_empty", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project",
            ["version"] = "1.0"
        });
        Assert.That(ensureEmpty.IsError, Is.Not.True);
        Assert.That(GetStructuredJson(ensureEmpty).GetProperty("dataSourceId").GetString(), Is.EqualTo("empty-source"));
        await managementService.Received(1).EnsureEmptyDataSourceAsync("open-project", new Version(1, 0), Arg.Any<CancellationToken>());

        var modelList = await client.CallToolAsync("list_automation_data_model_files", new Dictionary<string, object?>
        { ["projectId"] = "open-project", ["version"] = "1.0" });
        Assert.That(GetStructuredJson(modelList).GetProperty("revision").GetString(), Is.EqualTo("model-revision"));
        var modelFile = await client.CallToolAsync("get_automation_data_model_file", new Dictionary<string, object?>
        { ["projectId"] = "open-project", ["version"] = "1.0", ["fileName"] = "OrderRow.cs" });
        Assert.That(GetStructuredJson(modelFile).GetProperty("content").GetString(), Does.Contain("namespace Example"));
        var modelAdd = await client.CallToolAsync("add_automation_data_model_files", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["expectedRevision"] = "model-revision",
            ["files"] = new[] { new Dictionary<string, object?> { ["fileName"] = "OrderRow.cs", ["content"] = "namespace Example {}" } }
        });
        Assert.That(GetStructuredJson(modelAdd).GetProperty("revision").GetString(), Is.EqualTo("added-revision"));
        var modelUpdate = await client.CallToolAsync("update_automation_data_model_files", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["expectedRevision"] = "added-revision",
            ["files"] = new[] { new Dictionary<string, object?> { ["fileName"] = "OrderRow.cs", ["content"] = "namespace Example { public class OrderRow {} }" } }
        });
        Assert.That(GetStructuredJson(modelUpdate).GetProperty("revision").GetString(), Is.EqualTo("updated-revision"));

        var cases = await client.CallToolAsync("list_test_cases", new Dictionary<string, object?>
        { ["projectId"] = "open-project", ["version"] = "1.0", ["fixtureId"] = "fixture-1" });
        Assert.That(GetStructuredJson(cases).GetProperty("items")[0].GetProperty("testCaseId").GetString(), Is.EqualTo("case-1"));
        var readCase = await client.CallToolAsync("get_test_case", new Dictionary<string, object?>
        { ["projectId"] = "open-project", ["version"] = "1.0", ["fixtureId"] = "fixture-1", ["testCaseId"] = "case-1" });
        Assert.That(GetStructuredJson(readCase).GetProperty("revision").GetString(), Is.EqualTo("case-revision"));
        var createdCase = await client.CallToolAsync("create_test_case", new Dictionary<string, object?>
        { ["projectId"] = "open-project", ["version"] = "1.0", ["fixtureId"] = "fixture-1", ["expectedRevision"] = "cases-revision", ["displayName"] = "Smoke case" });
        Assert.That(GetStructuredJson(createdCase).GetProperty("testCaseId").GetString(), Is.EqualTo("case-1"));
        var updatedCase = await client.CallToolAsync("update_test_case", new Dictionary<string, object?>
        { ["projectId"] = "open-project", ["version"] = "1.0", ["fixtureId"] = "fixture-1", ["testCaseId"] = "case-1", ["expectedRevision"] = "case-revision", ["isMuted"] = true });
        Assert.That(GetStructuredJson(updatedCase).GetProperty("testCaseId").GetString(), Is.EqualTo("case-1"));
        var assignedCase = await client.CallToolAsync("assign_test_case_data_source", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["fixtureId"] = "fixture-1",
            ["testCaseId"] = "case-1", ["dataSourceId"] = "empty-source", ["expectedRevision"] = "case-revision"
        });
        Assert.That(GetStructuredJson(assignedCase).GetProperty("testDataId").GetString(), Is.EqualTo("empty-source"));
        await managementService.Received(1).AssignTestCaseDataSourceAsync("open-project", new Version(1, 0),
            "fixture-1", "case-1", "empty-source", "case-revision", Arg.Any<CancellationToken>());
        var deletedCase = await client.CallToolAsync("delete_test_case", new Dictionary<string, object?>
        { ["projectId"] = "open-project", ["version"] = "1.0", ["fixtureId"] = "fixture-1", ["testCaseId"] = "case-1", ["expectedRevision"] = "case-revision" });
        Assert.That(deletedCase.IsError, Is.Not.True);

        var fixtures = await client.CallToolAsync("list_test_fixtures", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0"
        });
        Assert.That(GetStructuredJson(fixtures).GetProperty("items")[0].GetProperty("fixtureId").GetString(),
            Is.EqualTo("fixture-1"));
        var fixture = await client.CallToolAsync("get_test_fixture", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["fixtureId"] = "fixture-1"
        });
        Assert.That(GetStructuredJson(fixture).GetProperty("displayName").GetString(), Is.EqualTo("Smoke"));
        var createdFixture = await client.CallToolAsync("create_test_fixture", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["expectedRevision"] = "revision-open-1.0",
            ["displayName"] = "Smoke"
        });
        Assert.That(GetStructuredJson(createdFixture).GetProperty("fixtureId").GetString(), Is.EqualTo("fixture-1"));
        var updatedFixture = await client.CallToolAsync("update_test_fixture", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["expectedRevision"] = "revision-open-1.0",
            ["fixtureId"] = "fixture-1", ["isMuted"] = true
        });
        Assert.That(GetStructuredJson(updatedFixture).GetProperty("fixtureId").GetString(), Is.EqualTo("fixture-1"));
        var deletedFixture = await client.CallToolAsync("delete_test_fixture", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["expectedRevision"] = "revision-open-1.0",
            ["fixtureId"] = "fixture-1", ["confirmDeleteOwnedTests"] = false
        });
        Assert.That(deletedFixture.IsError, Is.Not.True);
        var unconfirmedDelete = await client.CallToolAsync("delete_test_fixture", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["expectedRevision"] = "revision-open-1.0",
            ["fixtureId"] = "fixture-populated", ["confirmDeleteOwnedTests"] = false
        });
        AssertToolError(unconfirmedDelete, "TestFixtureDeletionConfirmationRequired");
        var partialDelete = await client.CallToolAsync("delete_test_fixture", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["expectedRevision"] = "prior-revision",
            ["fixtureId"] = "fixture-partial", ["confirmDeleteOwnedTests"] = false
        });
        AssertToolError(partialDelete, "TestFixturePersistencePartialFailure");
        Assert.That(GetToolError(partialDelete).GetProperty("currentRevision").GetString(), Is.EqualTo("recovery-revision"));

        var createdProject = await client.CallToolAsync("create_automation_project", new Dictionary<string, object?>
        {
            ["name"] = "Created project"
        });
        Assert.That(createdProject.IsError, Is.Not.True);
        Assert.That(GetStructuredJson(createdProject).GetProperty("project").GetProperty("projectId").GetString(),
            Is.EqualTo("created-project"));

        var partialCreate = await client.CallToolAsync("create_automation_project", new Dictionary<string, object?>
        {
            ["name"] = "Partial project"
        });
        AssertToolError(partialCreate, "AutomationProjectScaffoldPersistencePartialFailure");
        Assert.That(GetToolError(partialCreate).GetProperty("message").GetString(), Does.Contain("get_automation_project"));
        Assert.That(GetToolError(partialCreate).GetProperty("message").GetString(), Does.Contain("save_automation_project"));

        var savedProject = await client.CallToolAsync("save_automation_project", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project",
            ["version"] = "1.0",
            ["expectedRevision"] = "revision-open-1.0"
        });
        Assert.That(savedProject.IsError, Is.Not.True);
        Assert.That(GetStructuredJson(savedProject).GetProperty("revision").GetString(), Is.EqualTo("created-revision"));

        var publishedProject = await client.CallToolAsync("publish_automation_project", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project",
            ["version"] = "1.0",
            ["expectedRevision"] = "revision-open-1.0"
        });
        Assert.That(publishedProject.IsError, Is.Not.True);
        Assert.That(GetStructuredJson(publishedProject).GetProperty("assemblyName").GetString(), Is.EqualTo("Sample.v1.0"));
        await managementService.Received(1).PublishProjectAsync("open-project", new Version(1, 0),
            "revision-open-1.0", Arg.Any<CancellationToken>());

        var readReferences = await client.CallToolAsync("get_automation_project_references", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0"
        });
        Assert.That(GetStructuredJson(readReferences).GetProperty("codeEditorReferences")[0].GetString(), Is.EqualTo("model.dll"));

        var updateReferences = await client.CallToolAsync("update_automation_project_references", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["expectedRevision"] = "revision-open-1.0",
            ["scriptImports"] = Array.Empty<string>()
        });
        Assert.That(GetStructuredJson(updateReferences).GetProperty("scriptImports").GetArrayLength(), Is.EqualTo(0));

        var controlReferences = await client.CallToolAsync("list_automation_project_control_references", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0"
        });
        Assert.That(GetStructuredJson(controlReferences).GetProperty("items")[0].GetProperty("controlId").GetString(), Is.EqualTo("control-1"));

        var selectedControlVersion = await client.CallToolAsync("set_automation_project_control_reference_version", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project", ["version"] = "1.0", ["expectedRevision"] = "revision-open-1.0",
            ["applicationId"] = "app-1", ["controlId"] = "control-1", ["controlVersion"] = "2.0"
        });
        Assert.That(selectedControlVersion.IsError, Is.Not.True);

        var dirtyReload = await client.CallToolAsync("reload_automation_project", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project",
            ["version"] = "1.0",
            ["expectedRevision"] = "revision-open-1.0"
        });
        AssertToolError(dirtyReload, "AutomationProjectDirtyReloadConflict");

        var listed = await client.CallToolAsync("list_automation_projects");
        Assert.That(listed.IsError, Is.Not.True);
        var listedProjects = GetStructuredJson(listed).GetProperty("items").EnumerateArray().ToArray();
        Assert.That(listedProjects.Select(project => project.GetProperty("projectId").GetString()),
            Is.EqualTo(new[] { "closed-project", "open-project" }));

        var openProject = listedProjects.Single(project => project.GetProperty("projectId").GetString() == "open-project");
        Assert.That(openProject.GetProperty("latestActiveVersion").GetString(), Is.EqualTo("2.0"));
        var listedVersions = openProject.GetProperty("availableVersions").EnumerateArray().ToArray();
        Assert.That(listedVersions.Select(version => version.GetProperty("version").GetString()),
            Is.EqualTo(new[] { "1.0", "1.1", "2.0" }));
        Assert.That(listedVersions[0].GetProperty("isActive").GetBoolean(), Is.False);
        Assert.That(listedVersions[0].GetProperty("isPublished").GetBoolean(), Is.True);
        Assert.That(listedVersions[2].GetProperty("isActive").GetBoolean(), Is.True);
        Assert.That(listedVersions[2].GetProperty("isPublished").GetBoolean(), Is.False);

        var closedProject = listedProjects.Single(project => project.GetProperty("projectId").GetString() == "closed-project");
        Assert.That(closedProject.GetProperty("latestActiveVersion").ValueKind, Is.EqualTo(JsonValueKind.Null));

        var exactVersion = await client.CallToolAsync("get_automation_project", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project",
            ["version"] = "1.0"
        });
        Assert.That(exactVersion.IsError, Is.Not.True);
        var detail = GetStructuredJson(exactVersion);
        Assert.That(detail.GetProperty("project").GetProperty("projectId").GetString(), Is.EqualTo("open-project"));
        Assert.That(detail.GetProperty("requestedVersion").GetProperty("version").GetString(), Is.EqualTo("1.0"));
        Assert.That(detail.GetProperty("revision").GetString(), Is.EqualTo("revision-open-1.0"));
        Assert.That(detail.GetProperty("requestedVersion").GetProperty("isActive").GetBoolean(), Is.False);

        var unknownProject = await client.CallToolAsync("get_automation_project", new Dictionary<string, object?>
        {
            ["projectId"] = "missing-project",
            ["version"] = "1.0"
        });
        AssertToolError(unknownProject, "UnknownAutomationProject");

        var unknownVersion = await client.CallToolAsync("get_automation_project", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project",
            ["version"] = "9.9"
        });
        AssertToolError(unknownVersion, "UnknownAutomationProjectVersion");

        var malformedVersion = await client.CallToolAsync("get_automation_project", new Dictionary<string, object?>
        {
            ["projectId"] = "open-project",
            ["version"] = "latest"
        });
        AssertToolError(malformedVersion, "InvalidAutomationProjectVersion");
        Assert.That(GetToolError(malformedVersion).GetProperty("message").GetString(), Does.Contain("1.0"));

        var pathLikeProjectId = await client.CallToolAsync("get_automation_project", new Dictionary<string, object?>
        {
            ["projectId"] = "..\\outside",
            ["version"] = "1.0"
        });
        AssertToolError(pathLikeProjectId, "InvalidAutomationProjectId");

        projectDataManager.Received(1).GetAllProjects();
        projectDataManager.Received(2).GetProjectById("open-project");
        projectDataManager.Received(1).GetProjectById("missing-project");
        await projectDataManager.DidNotReceiveWithAnyArgs().AddProjectAsync(default!);
        await projectDataManager.DidNotReceiveWithAnyArgs().DownloadProjectDataFilesAsync(default!, default!);
    }

    [Test]
    public async Task ExactVersionReadUsesOnlyTheRequestedLocalProjectFile()
    {
        var inventoryRoot = Path.Combine(Path.GetTempPath(), "Pixel.Automation.Mcp.Tests", Guid.NewGuid().ToString("N"));
        var automationDirectory = Path.Combine(inventoryRoot, "Automations");
        Directory.CreateDirectory(automationDirectory);
        try
        {
            WriteProject(automationDirectory, CreateProject("healthy-project", "Healthy project", ("1.0", true)));
            WriteMalformedProject(automationDirectory, "unrelated-project");
            WriteMalformedProject(automationDirectory, "damaged-project");

            var settings = new ApplicationSettings
            {
                AutomationDirectory = automationDirectory,
                IsOfflineMode = true
            };
            var dataManager = new ProjectDataManager(new RuntimeJsonSerializer(),
                Substitute.For<IAutomationsRepositoryClient>(),
                Substitute.For<IReferencesRepositoryClient>(),
                Substitute.For<IProjectFilesRepositoryClient>(),
                new ApplicationFileSystem(settings), settings);
            var catalog = new AutomationProjectCatalog(dataManager);
            var port = GetAvailablePort();
            await using var endpoint = await McpEndpoint.StartAsync(new McpEndpointOptions(port, BearerToken),
                configureServices: services => services.AddAutomationProjectMcpServices(catalog),
                configureAdditionalTools: serverBuilder => serverBuilder.AddAutomationProjectMcpTools());

            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint.EndpointUri,
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
            });
            await using var client = await McpClient.CreateAsync(transport);

            var healthyRead = await client.CallToolAsync("get_automation_project", new Dictionary<string, object?>
            {
                ["projectId"] = "healthy-project",
                ["version"] = "1.0"
            });
            Assert.That(healthyRead.IsError, Is.Not.True);
            Assert.That(GetStructuredJson(healthyRead).GetProperty("requestedVersion").GetProperty("version").GetString(),
                Is.EqualTo("1.0"));

            var damagedRead = await client.CallToolAsync("get_automation_project", new Dictionary<string, object?>
            {
                ["projectId"] = "damaged-project",
                ["version"] = "1.0"
            });
            AssertToolError(damagedRead, "InternalError");
        }
        finally
        {
            if (Directory.Exists(inventoryRoot))
            {
                Directory.Delete(inventoryRoot, recursive: true);
            }
        }
    }

    private static void WriteProject(string automationDirectory, AutomationProject project)
    {
        var projectDirectory = Path.Combine(automationDirectory, project.ProjectId);
        Directory.CreateDirectory(projectDirectory);
        new RuntimeJsonSerializer().Serialize(Path.Combine(projectDirectory, $"{project.ProjectId}.atm"), project);
    }

    private static void WriteMalformedProject(string automationDirectory, string projectId)
    {
        var projectDirectory = Path.Combine(automationDirectory, projectId);
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, $"{projectId}.atm"), "{ invalid metadata");
    }

    private static AutomationProject CreateProject(string projectId, string name,
        params (string Version, bool IsActive)[] versions)
    {
        var project = new AutomationProject { ProjectId = projectId, Name = name, Namespace = name.Replace(" ", string.Empty) };
        foreach (var (version, isActive) in versions)
            project.AvailableVersions.Add(new VersionInfo(new Version(version)) { IsActive = isActive });
        return project;
    }

    private static JsonElement GetStructuredJson(ModelContextProtocol.Protocol.CallToolResult result)
    {
        Assert.That(result.StructuredContent.HasValue, Is.True);
        return result.StructuredContent!.Value;
    }

    private static JsonElement GetToolError(ModelContextProtocol.Protocol.CallToolResult result)
    {
        Assert.That(result.IsError, Is.True);
        return JsonDocument.Parse(result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Single().Text)
            .RootElement.Clone();
    }

    private static void AssertToolError(ModelContextProtocol.Protocol.CallToolResult result, string code) =>
        Assert.That(GetToolError(result).GetProperty("code").GetString(), Is.EqualTo(code));

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }
}
