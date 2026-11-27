#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pixel.Automation.Projects;
using System.ComponentModel;

namespace Pixel.Automation.Mcp;

/// <summary>Automation project metadata returned by list_automation_projects.</summary>
public sealed record AutomationProjectsResult(IReadOnlyList<AutomationProjectSummary> Items);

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

    private async Task<CallToolResult> RunManagementAsync(string toolName, string? targetId,
        Func<Task<AutomationProjectVersionDetail>> action) =>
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
