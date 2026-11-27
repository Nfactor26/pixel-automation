#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pixel.Automation.Projects;
using System.ComponentModel;

namespace Pixel.Automation.Mcp;

/// <summary>Automation project metadata returned by list_automation_projects.</summary>
public sealed record AutomationProjectsResult(IReadOnlyList<AutomationProjectSummary> Items);
public sealed record AutomationControlReferencesResult(IReadOnlyList<AutomationProjectControlReference> Items);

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
                    exception.ProjectId ?? targetId);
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
