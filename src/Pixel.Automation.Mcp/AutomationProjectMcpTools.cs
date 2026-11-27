#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pixel.Automation.Projects;
using System.ComponentModel;

namespace Pixel.Automation.Mcp;

/// <summary>Automation project metadata returned by list_automation_projects.</summary>
public sealed record AutomationProjectsResult(IReadOnlyList<AutomationProjectSummary> Items);
public sealed record AutomationControlReferencesResult(IReadOnlyList<AutomationProjectControlReference> Items);
public sealed record AutomationTestFixturesResult(string ProjectId, string Version, string Revision,
    IReadOnlyList<AutomationProjectFixtureSummary> Items);
public sealed record AutomationTestCasesResult(string ProjectId, string Version, string FixtureId, string Revision,
    IReadOnlyList<AutomationProjectTestCaseSummary> Items);
public sealed record AutomationDataModelFilesResult(string ProjectId, string Version, string Revision,
    IReadOnlyList<AutomationProjectDataModelFileSummary> Files, string? PendingRecoveryId = null, string? Warning = null);

/// <summary>Read-only automation project discovery and exact-version tools.</summary>
[McpServerToolType]
public sealed class AutomationProjectMcpTools
{
    private readonly IAutomationProjectCatalog catalog;
    private readonly McpToolRunner toolRunner;
    private readonly IAutomationProjectManagementService? managementService;

    /// <summary>Creates the project tool adapter using the local metadata catalog.</summary>
    public AutomationProjectMcpTools(IAutomationProjectCatalog catalog, McpToolRunner toolRunner,
        IAutomationProjectManagementService? managementService = null)
    {
        this.catalog = catalog;
        this.toolRunner = toolRunner;
        this.managementService = managementService;
    }

    [McpServerTool(Name = "list_automation_projects", UseStructuredContent = true),
        Description("List locally available automation projects, versions, publication state, and latest active versions.")]
    public CallToolResult ListAutomationProjects() =>
        toolRunner.Run("list_automation_projects", null, () =>
            new AutomationProjectsResult(catalog.ListProjects()));

    [McpServerTool(Name = "get_automation_project", UseStructuredContent = true),
        Description("Read an automation project and one exact available version by project ID and numeric version.")]
    public CallToolResult GetAutomationProject(
        [Description("Explicit automation project ID.")] string projectId,
        [Description("Exact numeric project version, for example 1.0.")] string version) =>
        toolRunner.Run("get_automation_project", projectId, () =>
        {
            if (string.IsNullOrWhiteSpace(projectId))
                throw McpToolRunner.CreateToolError("InvalidAutomationProjectId",
                    "Project ID must not be empty or whitespace.", projectId);
            if (Path.IsPathRooted(projectId) || projectId is "." or ".." ||
                projectId.IndexOfAny(new[] { '/', '\\', '<', '>', ':', '"', '|', '?', '*' }) >= 0 ||
                projectId.EndsWith('.') || projectId.EndsWith(' '))
                throw McpToolRunner.CreateToolError("InvalidAutomationProjectId",
                    "Project ID must be a single safe identifier without path separators.", projectId);
            if (!Version.TryParse(version, out var parsedVersion))
                throw McpToolRunner.CreateToolError("InvalidAutomationProjectVersion",
                    $"Version '{version}' is not a valid numeric version. Supply a value such as '1.0'.", projectId);

            try
            {
                return catalog.GetProjectVersion(projectId, parsedVersion);
            }
            catch (ArgumentException exception)
            {
                throw McpToolRunner.CreateToolError("InvalidAutomationProjectId", exception.Message, projectId);
            }
            catch (AutomationProjectCatalogException exception)
            {
                var errorCode = exception.Code switch
                {
                    AutomationProjectCatalogErrorCode.UnknownProject => "UnknownAutomationProject",
                    AutomationProjectCatalogErrorCode.UnknownVersion => "UnknownAutomationProjectVersion",
                    _ => "InternalError"
                };
                throw McpToolRunner.CreateToolError(errorCode, exception.Message, projectId);
            }
        });

    [McpServerTool(Name = "create_automation_project", UseStructuredContent = true),
        Description("Create a Designer automation project using its standard initial version and scaffolding without opening an editor tab.")]
    public Task<CallToolResult> CreateAutomationProject(
        [Description("Project name; must satisfy Designer's project naming rules.")] string name,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("create_automation_project", name, () =>
            RequireManagementService().CreateProjectAsync(name, cancellationToken));

    [McpServerTool(Name = "save_automation_project", UseStructuredContent = true),
        Description("Save one exact project version, including its open fixture and case edits, if the expected revision is current.")]
    public Task<CallToolResult> SaveAutomationProject(
        [Description("Automation project ID.")] string projectId,
        [Description("Exact numeric project version, for example 1.0.0.0.")] string version,
        [Description("Revision returned by get_automation_project or the last successful write.")] string expectedRevision,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("save_automation_project", projectId, () =>
            RequireManagementService().SaveProjectAsync(projectId, ParseVersion(version, projectId), expectedRevision,
                cancellationToken));

    [McpServerTool(Name = "reload_automation_project", UseStructuredContent = true),
        Description("Reload one exact project version when it has no unsaved edits and the expected revision is current.")]
    public Task<CallToolResult> ReloadAutomationProject(
        [Description("Automation project ID.")] string projectId,
        [Description("Exact numeric project version, for example 1.0.0.0.")] string version,
        [Description("Revision returned by get_automation_project or the last successful write.")] string expectedRevision,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("reload_automation_project", projectId, () =>
            RequireManagementService().ReloadProjectAsync(projectId, ParseVersion(version, projectId), expectedRevision,
                cancellationToken));

    [McpServerTool(Name = "get_automation_project_references", UseStructuredContent = true),
        Description("Read the editor-reference collections for one exact automation project version.")]
    public Task<CallToolResult> GetAutomationProjectReferences(
        [Description("Automation project ID.")] string projectId,
        [Description("Exact numeric project version, for example 1.0.0.0.")] string version,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("get_automation_project_references", projectId, () =>
            RequireManagementService().GetProjectReferencesAsync(projectId, ParseVersion(version, projectId), cancellationToken));

    [McpServerTool(Name = "update_automation_project_references", UseStructuredContent = true),
        Description("Update selected editor-reference collections for one exact project version. Omitted collections are retained; empty collections are cleared.")]
    public Task<CallToolResult> UpdateAutomationProjectReferences(
        [Description("Automation project ID.")] string projectId,
        [Description("Exact numeric project version.")] string version,
        [Description("Current reference revision returned by get_automation_project_references or the last successful reference write.")] string expectedRevision,
        [Description("Common assembly references; omit to retain or pass an empty array to clear.")] string[]? commonEditorReferences = null,
        [Description("Code editor assembly references; omit to retain or pass an empty array to clear.")] string[]? codeEditorReferences = null,
        [Description("Script editor assembly references; omit to retain or pass an empty array to clear.")] string[]? scriptEditorReferences = null,
        [Description("Script engine assembly references; omit to retain or pass an empty array to clear.")] string[]? scriptEngineReferences = null,
        [Description("Script imports; omit to retain or pass an empty array to clear.")] string[]? scriptImports = null,
        [Description("Whitelisted script references; omit to retain or pass an empty array to clear.")] string[]? whiteListedReferences = null,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("update_automation_project_references", projectId, () =>
            RequireManagementService().UpdateProjectReferencesAsync(projectId, ParseVersion(version, projectId), expectedRevision,
                new EditorReferencesUpdate(commonEditorReferences, codeEditorReferences, scriptEditorReferences,
                    scriptEngineReferences, scriptImports, whiteListedReferences), cancellationToken));

    [McpServerTool(Name = "list_automation_project_control_references", UseStructuredContent = true),
        Description("List selected control versions referenced by one exact project version.")]
    public Task<CallToolResult> ListAutomationProjectControlReferences(
        [Description("Automation project ID.")] string projectId,
        [Description("Exact numeric project version.")] string version,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("list_automation_project_control_references", projectId, async () =>
            new AutomationControlReferencesResult(await RequireManagementService().ListControlReferencesAsync(projectId,
                ParseVersion(version, projectId), cancellationToken).ConfigureAwait(false)));

    [McpServerTool(Name = "set_automation_project_control_reference_version", UseStructuredContent = true),
        Description("Change the selected version of an existing application control reference in one project version.")]
    public Task<CallToolResult> SetAutomationProjectControlReferenceVersion(
        [Description("Automation project ID.")] string projectId,
        [Description("Exact numeric project version.")] string version,
        [Description("Current reference revision returned by get_automation_project_references or the last successful reference write.")] string expectedRevision,
        [Description("Application ID containing the control.")] string applicationId,
        [Description("Existing referenced control ID.")] string controlId,
        [Description("Exact available control revision to select.")] string controlVersion,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("set_automation_project_control_reference_version", projectId, () =>
            RequireManagementService().SetControlReferenceVersionAsync(projectId, ParseVersion(version, projectId),
                expectedRevision, applicationId, controlId, ParseVersion(controlVersion, projectId), cancellationToken));

    [McpServerTool(Name = "list_test_fixtures", UseStructuredContent = true),
        Description("List fixture definitions that belong to one exact automation project version.")]
    public Task<CallToolResult> ListTestFixtures(string projectId, string version,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("list_test_fixtures", projectId, async () =>
        {
            var result = await RequireManagementService().ListTestFixturesAsync(projectId,
                ParseVersion(version, projectId), cancellationToken).ConfigureAwait(false);
            return new AutomationTestFixturesResult(result.ProjectId, result.Version, result.Revision, result.Items);
        });

    [McpServerTool(Name = "get_test_fixture", UseStructuredContent = true),
        Description("Read one fixture definition only when its ID belongs to the exact project ID and version.")]
    public Task<CallToolResult> GetTestFixture(string projectId, string version, string fixtureId,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("get_test_fixture", projectId, () =>
            RequireManagementService().GetTestFixtureAsync(projectId, ParseVersion(version, projectId), fixtureId,
                cancellationToken));

    [McpServerTool(Name = "create_test_fixture", UseStructuredContent = true),
        Description("Create the standard empty fixture scaffold in one exact project version. Supply expectedRevision from get_automation_project_references or the latest successful fixture write. Omitted metadata uses Designer defaults. To resume a reported partial create, supply its exact recoveryFixtureId.")]
    public Task<CallToolResult> CreateTestFixture(string projectId, string version, string expectedRevision,
        string? displayName = null, string? category = null, string? description = null, int? order = null,
        bool? isMuted = null, int? postDelay = null, int? delayFactor = null,
        Dictionary<string, string>? tags = null, string? recoveryFixtureId = null, CancellationToken cancellationToken = default) =>
        RunManagementAsync("create_test_fixture", projectId, () =>
            RequireManagementService().CreateTestFixtureAsync(projectId, ParseVersion(version, projectId), expectedRevision,
                new AutomationProjectFixtureCreateRequest(displayName, category, description, order, isMuted, postDelay,
                    delayFactor, tags, recoveryFixtureId), cancellationToken));

    [McpServerTool(Name = "update_test_fixture", UseStructuredContent = true),
        Description("Update only supplied fixture metadata fields in one exact project version. Use expectedRevision from get_test_fixture. Fixture identity, setup, teardown, scripts, process, cases, and usage records are retained.")]
    public Task<CallToolResult> UpdateTestFixture(string projectId, string version,
        [Description("Per-fixture revision returned by get_test_fixture.")] string expectedRevision,
        string fixtureId, string? displayName = null, string? category = null, string? description = null,
        int? order = null, bool? isMuted = null, int? postDelay = null, int? delayFactor = null,
        Dictionary<string, string>? tags = null, CancellationToken cancellationToken = default) =>
        RunManagementAsync("update_test_fixture", projectId, () =>
            RequireManagementService().UpdateTestFixtureAsync(projectId, ParseVersion(version, projectId), expectedRevision,
                fixtureId, new AutomationProjectFixtureUpdateRequest(displayName, category, description, order, isMuted,
                    postDelay, delayFactor, tags), cancellationToken));

    [McpServerTool(Name = "delete_test_fixture", UseStructuredContent = true),
        Description("Delete a fixture from one exact project version. This also deletes all owned test cases and their files; confirmDeleteOwnedTests must be true for a populated fixture. Use get_test_fixture revision, or currentRevision from a partial-delete error for recovery.")]
    public Task<CallToolResult> DeleteTestFixture(string projectId, string version,
        [Description("Per-fixture revision from get_test_fixture, or the recovery token from a partial-delete error.")] string expectedRevision,
        string fixtureId, bool confirmDeleteOwnedTests = false, CancellationToken cancellationToken = default) =>
        RunManagementAsync("delete_test_fixture", projectId, () =>
            RequireManagementService().DeleteTestFixtureAsync(projectId, ParseVersion(version, projectId), expectedRevision,
                fixtureId, confirmDeleteOwnedTests, cancellationToken));

    [McpServerTool(Name = "list_test_cases", UseStructuredContent = true),
        Description("List test case definitions belonging to one fixture in an exact project version. Use the returned revision when creating a case.")]
    public Task<CallToolResult> ListTestCases(string projectId, string version, string fixtureId,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("list_test_cases", projectId, async () =>
        {
            var result = await RequireManagementService().ListTestCasesAsync(projectId, ParseVersion(version, projectId), fixtureId, cancellationToken).ConfigureAwait(false);
            return new AutomationTestCasesResult(result.ProjectId, result.Version, result.FixtureId, result.Revision, result.Items);
        });

    [McpServerTool(Name = "get_test_case", UseStructuredContent = true),
        Description("Read one test case only when its ID belongs to the supplied fixture in the exact project version.")]
    public Task<CallToolResult> GetTestCase(string projectId, string version, string fixtureId, string testCaseId,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("get_test_case", projectId, () => RequireManagementService().GetTestCaseAsync(projectId,
            ParseVersion(version, projectId), fixtureId, testCaseId, cancellationToken));

    [McpServerTool(Name = "create_test_case", UseStructuredContent = true),
        Description("Create the standard empty case scaffold under one exact fixture. A data source is not required. Use the revision from list_test_cases or get_test_fixture; retry a partial create with its exact recoveryCaseId.")]
    public Task<CallToolResult> CreateTestCase(string projectId, string version, string fixtureId, string expectedRevision,
        string? displayName = null, string? description = null, int? order = null, bool? isMuted = null,
        int? postDelay = null, int? delayFactor = null, Pixel.Automation.Core.Enums.Priority? priority = null,
        Dictionary<string, string>? tags = null, string? recoveryCaseId = null, CancellationToken cancellationToken = default) =>
        RunManagementAsync("create_test_case", projectId, () => RequireManagementService().CreateTestCaseAsync(projectId,
            ParseVersion(version, projectId), fixtureId, expectedRevision,
            new AutomationProjectTestCaseCreateRequest(displayName, description, order, isMuted, postDelay, delayFactor, priority, tags, recoveryCaseId), cancellationToken));

    [McpServerTool(Name = "update_test_case", UseStructuredContent = true),
        Description("Update only supplied case metadata in one exact fixture. Use revision from get_test_case. Workflow, scripts, data-source assignment, usage records, identity, and parent are retained.")]
    public Task<CallToolResult> UpdateTestCase(string projectId, string version, string fixtureId, string testCaseId,
        [Description("Exact case revision returned by get_test_case.")] string expectedRevision,
        string? displayName = null, string? description = null, int? order = null, bool? isMuted = null,
        int? postDelay = null, int? delayFactor = null, Pixel.Automation.Core.Enums.Priority? priority = null,
        Dictionary<string, string>? tags = null, CancellationToken cancellationToken = default) =>
        RunManagementAsync("update_test_case", projectId, () => RequireManagementService().UpdateTestCaseAsync(projectId,
            ParseVersion(version, projectId), fixtureId, testCaseId, expectedRevision,
            new AutomationProjectTestCaseUpdateRequest(displayName, description, order, isMuted, postDelay, delayFactor, priority, tags), cancellationToken));

    [McpServerTool(Name = "delete_test_case", UseStructuredContent = true),
        Description("Delete one case from its exact fixture. Use get_test_case revision. Retry a partial delete with recoveryCaseId set to the same testCaseId.")]
    public Task<CallToolResult> DeleteTestCase(string projectId, string version, string fixtureId, string testCaseId,
        [Description("Exact case revision returned by get_test_case, or currentRevision for a partial delete retry.")] string expectedRevision,
        string? recoveryCaseId = null, CancellationToken cancellationToken = default) =>
        RunManagementAsync("delete_test_case", projectId, () => RequireManagementService().DeleteTestCaseAsync(projectId,
            ParseVersion(version, projectId), fixtureId, testCaseId, expectedRevision, recoveryCaseId, cancellationToken));

    [McpServerTool(Name = "list_automation_data_model_files", UseStructuredContent = true),
        Description("List top-level C# data-model files for one exact project version and return their write revision.")]
    public Task<CallToolResult> ListAutomationDataModelFiles(string projectId, string version,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("list_automation_data_model_files", projectId, async () =>
        {
            var result = await RequireManagementService().ListDataModelFilesAsync(projectId,
                ParseVersion(version, projectId), cancellationToken).ConfigureAwait(false);
            return new AutomationDataModelFilesResult(result.ProjectId, result.Version, result.Revision, result.Files,
                result.PendingRecoveryId, result.Warning);
        });

    [McpServerTool(Name = "get_automation_data_model_file", UseStructuredContent = true),
        Description("Read one top-level C# data-model file from an exact project version.")]
    public Task<CallToolResult> GetAutomationDataModelFile(string projectId, string version, string fileName,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("get_automation_data_model_file", projectId, () =>
            RequireManagementService().GetDataModelFileAsync(projectId, ParseVersion(version, projectId),
                fileName, cancellationToken));

    [McpServerTool(Name = "add_automation_data_model_files", UseStructuredContent = true),
        Description("Add a batch of new top-level .cs model files and compile the complete candidate together. Use the revision from list_automation_data_model_files. A compiling breaking model change is rejected unless allowBreakingChanges is true on an active version.")]
    public Task<CallToolResult> AddAutomationDataModelFiles(string projectId, string version, string expectedRevision,
        AutomationProjectDataModelFile[] files, bool allowBreakingChanges = false,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("add_automation_data_model_files", projectId, () =>
            RequireManagementService().AddDataModelFilesAsync(projectId, ParseVersion(version, projectId),
                expectedRevision, files, allowBreakingChanges, cancellationToken));

    [McpServerTool(Name = "update_automation_data_model_files", UseStructuredContent = true),
        Description("Update existing top-level .cs model files and compile the complete candidate together. Use the revision from list_automation_data_model_files. Set create=true on an entry to add that file in the same batch. Breaking changes are rejected unless allowBreakingChanges is true on an active version.")]
    public Task<CallToolResult> UpdateAutomationDataModelFiles(string projectId, string version, string expectedRevision,
        AutomationProjectDataModelFile[] files, bool allowBreakingChanges = false,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("update_automation_data_model_files", projectId, () =>
            RequireManagementService().UpdateDataModelFilesAsync(projectId, ParseVersion(version, projectId),
                expectedRevision, files, allowBreakingChanges, cancellationToken));

    [McpServerTool(Name = "reconcile_automation_data_model_files", UseStructuredContent = true),
        Description("Replay the exact failed service-backed data-model batch identified by its recoveryId. Use the ID returned by DataModelPersistencePartialFailure; replaying the batch is idempotent.")]
    public Task<CallToolResult> ReconcileAutomationDataModelFiles(string projectId, string version, string recoveryId,
        CancellationToken cancellationToken = default) =>
        RunManagementAsync("reconcile_automation_data_model_files", projectId, () =>
            RequireManagementService().ReconcileDataModelFilesAsync(projectId, ParseVersion(version, projectId),
                recoveryId, cancellationToken));

    private async Task<CallToolResult> RunManagementAsync<T>(string toolName, string? targetId,
        Func<Task<T>> action) =>
        await toolRunner.RunAsync(toolName, targetId, async () =>
        {
            try
            {
                return await action().ConfigureAwait(false);
            }
            catch (AutomationProjectManagementException exception)
            {
                var message = exception.Code == AutomationProjectManagementErrorCode.ScaffoldPartialFailure
                    ? exception.Message + " Recover by calling get_automation_project, then retry save_automation_project " +
                        "for this project ID and version with the returned revision."
                    : exception.Message;
                throw McpToolRunner.CreateToolError(MapManagementError(exception.Code), message,
                    exception.ProjectId ?? targetId, exception.CurrentRevision);
            }
        }).ConfigureAwait(false);

    private IAutomationProjectManagementService RequireManagementService() => managementService ??
        throw McpToolRunner.CreateToolError("AutomationProjectWritesUnavailable",
            "Automation project write tools are not configured by this host.", null);

    private static string MapManagementError(AutomationProjectManagementErrorCode code) => code switch
    {
        AutomationProjectManagementErrorCode.InvalidName => "InvalidAutomationProjectName",
        AutomationProjectManagementErrorCode.CreateFailed => "AutomationProjectCreateFailed",
        AutomationProjectManagementErrorCode.ScaffoldFailed => "AutomationProjectScaffoldFailed",
        AutomationProjectManagementErrorCode.ScaffoldCleanupFailed => "AutomationProjectScaffoldCleanupFailed",
        AutomationProjectManagementErrorCode.ScaffoldPartialFailure => "AutomationProjectScaffoldPersistencePartialFailure",
        AutomationProjectManagementErrorCode.DirtyReloadConflict => "AutomationProjectDirtyReloadConflict",
        AutomationProjectManagementErrorCode.RevisionRequired => "AutomationProjectRevisionRequired",
        AutomationProjectManagementErrorCode.RevisionConflict => "AutomationProjectRevisionConflict",
        AutomationProjectManagementErrorCode.InvalidProjectId => "InvalidAutomationProjectId",
        AutomationProjectManagementErrorCode.InvalidVersion => "InvalidAutomationProjectVersion",
        AutomationProjectManagementErrorCode.PersistenceFailure => "AutomationProjectPersistenceFailure",
        AutomationProjectManagementErrorCode.UnknownProject => "UnknownAutomationProject",
        AutomationProjectManagementErrorCode.UnknownVersion => "UnknownAutomationProjectVersion",
        AutomationProjectManagementErrorCode.InvalidProjectReferences => "InvalidAutomationProjectReference",
        AutomationProjectManagementErrorCode.UnknownApplication => "UnknownApplication",
        AutomationProjectManagementErrorCode.UnknownControl => "UnknownControl",
        AutomationProjectManagementErrorCode.UnknownControlVersion => "UnknownControlVersion",
        AutomationProjectManagementErrorCode.UnknownControlReference => "UnknownControlReference",
        AutomationProjectManagementErrorCode.ReferenceRefreshDeferred => "AutomationProjectReferenceRefreshDeferred",
        AutomationProjectManagementErrorCode.UnknownFixture => "UnknownTestFixture",
        AutomationProjectManagementErrorCode.InvalidFixtureId => "InvalidTestFixtureId",
        AutomationProjectManagementErrorCode.InvalidFixtureMetadata => "InvalidTestFixtureMetadata",
        AutomationProjectManagementErrorCode.DuplicateFixtureName => "DuplicateTestFixtureName",
        AutomationProjectManagementErrorCode.FixtureDeletionConfirmationRequired => "TestFixtureDeletionConfirmationRequired",
        AutomationProjectManagementErrorCode.UnsavedFixtureConflict => "TestFixtureUnsavedChangesConflict",
        AutomationProjectManagementErrorCode.FixturePartialFailure => "TestFixturePersistencePartialFailure",
        AutomationProjectManagementErrorCode.FixtureRecoveryNotFound => "TestFixtureRecoveryNotFound",
        AutomationProjectManagementErrorCode.FixtureRecoveryIdentityMismatch => "TestFixtureRecoveryIdentityMismatch",
        AutomationProjectManagementErrorCode.UnknownTestCase => "UnknownTestCase",
        AutomationProjectManagementErrorCode.InvalidTestCaseId => "InvalidTestCaseId",
        AutomationProjectManagementErrorCode.InvalidTestCaseMetadata => "InvalidTestCaseMetadata",
        AutomationProjectManagementErrorCode.DuplicateTestCaseName => "DuplicateTestCaseName",
        AutomationProjectManagementErrorCode.UnsavedTestCaseConflict => "TestCaseUnsavedChangesConflict",
        AutomationProjectManagementErrorCode.TestCasePartialFailure => "TestCasePersistencePartialFailure",
        AutomationProjectManagementErrorCode.TestCaseRecoveryNotFound => "TestCaseRecoveryNotFound",
        AutomationProjectManagementErrorCode.TestCaseRecoveryIdentityMismatch => "TestCaseRecoveryIdentityMismatch",
        AutomationProjectManagementErrorCode.InvalidDataModelFileName => "InvalidDataModelFileName",
        AutomationProjectManagementErrorCode.InvalidDataModelFiles => "InvalidDataModelFiles",
        AutomationProjectManagementErrorCode.DuplicateDataModelFile => "DuplicateDataModelFile",
        AutomationProjectManagementErrorCode.UnknownDataModelFile => "UnknownDataModelFile",
        AutomationProjectManagementErrorCode.DataModelCompilationFailed => "DataModelCompilationFailed",
        AutomationProjectManagementErrorCode.BreakingDataModelChange => "BreakingDataModelChange",
        AutomationProjectManagementErrorCode.BreakingDataModelChangeNotAllowed => "BreakingDataModelChangeNotAllowed",
        AutomationProjectManagementErrorCode.DirtyDataModelBuffer => "DataModelDirtyBufferConflict",
        AutomationProjectManagementErrorCode.DataModelPersistencePartialFailure => "DataModelPersistencePartialFailure",
        AutomationProjectManagementErrorCode.PublishedVersionNotEditable => "PublishedVersionNotEditable",
        AutomationProjectManagementErrorCode.DataModelReconciliationRequired => "DataModelReconciliationRequired",
        AutomationProjectManagementErrorCode.DataModelRecoveryStateInvalid => "DataModelRecoveryStateInvalid",
        AutomationProjectManagementErrorCode.DataModelRecoveryNotFound => "DataModelRecoveryNotFound",
        _ => "InternalError"
    };

    private static Version ParseVersion(string version, string? projectId)
    {
        if (!Version.TryParse(version, out var parsedVersion))
            throw McpToolRunner.CreateToolError("InvalidAutomationProjectVersion",
                $"Version '{version}' is not a valid numeric version. Supply a value such as '1.0.0.0'.", projectId);
        return parsedVersion;
    }
}
