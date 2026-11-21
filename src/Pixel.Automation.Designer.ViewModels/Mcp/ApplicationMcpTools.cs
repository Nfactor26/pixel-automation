#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.AppExplorer.ViewModels.Repository;
using Newtonsoft.Json.Linq;
using System.Text.Json;
using System.ComponentModel;
using Serilog;

using static Pixel.Automation.Designer.ViewModels.Mcp.McpToolRunner;

namespace Pixel.Automation.Designer.ViewModels.Mcp;

/// <summary>Application and control tools backed by the Designer repository and shared creation operation.</summary>
[McpServerToolType]
public sealed class ApplicationMcpTools
{
    private readonly ApplicationTypeRegistry typeRegistry;
    private readonly ApplicationSchemaService schemaService;
    private readonly ApplicationRepositoryQueryService queryService;
    private readonly ApplicationCreationService creationService;
    private readonly IApplicationExplorerUpdater explorerUpdater;
    private readonly McpToolRunner toolRunner;

    public ApplicationMcpTools(ApplicationTypeRegistry typeRegistry, ApplicationSchemaService schemaService,
        ApplicationRepositoryQueryService queryService, ApplicationCreationService creationService,
        IApplicationExplorerUpdater explorerUpdater, McpToolRunner toolRunner)
    {
        this.typeRegistry = typeRegistry;
        this.schemaService = schemaService;
        this.queryService = queryService;
        this.creationService = creationService;
        this.explorerUpdater = explorerUpdater;
        this.toolRunner = toolRunner;
    }

    [McpServerTool(Name = "create_application", UseStructuredContent = true),
        Description("Create and persist an installed application with optional validated settings and one Home screen.")]
    public Task<CallToolResult> CreateApplication(
        [Description("Stable key of an installed application type.")] string typeKey,
        [Description("Name for the new application.")] string applicationName,
        [Description("Optional settings object matching the selected type's settings schema. ApplicationName is supplied separately.")] JsonElement? settings = null) =>
        toolRunner.RunAsync("create_application", typeKey, async () =>
        {
            if (string.IsNullOrWhiteSpace(applicationName))
                throw McpToolRunner.CreateToolError("InvalidApplicationName", "Application name must not be empty or whitespace.", typeKey);

            JObject? settingsObject = null;
            if (settings.HasValue)
            {
                if (settings.Value.ValueKind != JsonValueKind.Object)
                    throw McpToolRunner.CreateToolError("InvalidApplicationSettings", "Settings must be a JSON object.", typeKey);
                settingsObject = JObject.Parse(settings.Value.GetRawText());
            }

            var created = await creationService.CreateAsync(typeKey, applicationName, settingsObject).ConfigureAwait(false);
            var explorerUpdated = true;
            string? warning = null;
            try
            {
                // MCP creation refreshes the explorer without changing the user's selection.
                await explorerUpdater.AddCreatedApplicationAsync(created.Application, selectApplication: false).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                explorerUpdated = false;
                warning = $"The application was saved, but the Designer explorer could not refresh. Retrieve application '{created.Application.ApplicationId}' by ID; do not repeat creation.";
                Log.Error(exception, "Explorer refresh failed after application {ApplicationId} and Home screen {HomeScreenId} were saved.",
                    created.Application.ApplicationId, created.HomeScreenId);
            }

            return new CreatedApplicationResult(created.Application.ApplicationId, created.Application.ApplicationName,
                typeKey, created.HomeScreenId, created.SettingsJson, explorerUpdated, warning);
        });

    [McpServerTool(Name = "list_application_types", UseStructuredContent = true),
        Description("List installed application types, or return settings and control identity schemas for one type.")]
    public CallToolResult ListApplicationTypes(
        [Description("Optional stable application type key. Omit it to list compact type summaries.")] string? typeKey = null) =>
        toolRunner.Run("list_application_types", typeKey, () =>
        {
            if (string.IsNullOrWhiteSpace(typeKey))
            {
                return new ApplicationTypesResult(typeRegistry.Applications
                    .OrderBy(application => application.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(application => application.TypeKey, StringComparer.Ordinal)
                    .Select(ToTypeSummary).ToArray(), ToJsonElement((object?)null));
            }

            if (!typeRegistry.TryResolve(typeKey, out var applicationType))
                throw CreateToolError("UnknownApplicationType", $"Application type '{typeKey}' is not installed.", typeKey);

            var settingsSchema = ToJsonElement(schemaService.GetApplicationSettingsSchema(typeKey, includeDefaults: true));
            var identities = schemaService.GetControlIdentitySchemas(typeKey, includeDefaults: true)
                .Select(identity => new IdentitySchemaResult(ApplicationTypeRegistry.GetTypeKey(identity.IdentityType),
                    ToJsonElement(identity.Schema))).ToArray();
            return new ApplicationTypesResult(new[] { ToTypeSummary(applicationType) },
                ToJsonElement(new ApplicationTypeSchemaResult(ToTypeSummary(applicationType), settingsSchema, identities)));
        });

    [McpServerTool(Name = "list_applications", UseStructuredContent = true),
        Description("List non-deleted applications with optional name filtering and zero-based paging.")]
    public CallToolResult ListApplications(
        [Description("Optional case-insensitive substring to match in the application name.")] string? nameFilter = null,
        [Description("Zero-based page number.")] int page = 0,
        [Description("Number of results to return (1-100). Defaults to 50.")] int pageSize = ApplicationRepositoryQueryService.DefaultPageSize) =>
        toolRunner.Run("list_applications", null, () => ToPage(queryService.ListApplications(nameFilter, page, pageSize), ToApplicationSummary));

    [McpServerTool(Name = "get_application", UseStructuredContent = true),
        Description("Read an application by ID, including saved settings and screen summaries.")]
    public CallToolResult GetApplication(
        [Description("Explicit application ID.")] string applicationId) =>
        toolRunner.Run("get_application", applicationId, () =>
        {
            var detail = queryService.GetApplication(applicationId);
            return new ApplicationDetailResult(ToApplicationSummary(detail.Application), ToJsonElement(detail.Settings),
                detail.Screens.Select(screen => new ApplicationScreenResult(screen.ScreenId, screen.Name, screen.ControlCount)).ToArray());
        });

    [McpServerTool(Name = "list_controls", UseStructuredContent = true),
        Description("List active controls by application or screen, with each control's single screen owner.")]
    public CallToolResult ListControls(
        [Description("Explicit application ID.")] string applicationId,
        [Description("Optional screen ID to limit the listing.")] string? screenId = null,
        [Description("Optional case-insensitive substring to match in the control name.")] string? nameFilter = null,
        [Description("Zero-based page number.")] int page = 0,
        [Description("Number of results to return (1-100). Defaults to 50.")] int pageSize = ApplicationRepositoryQueryService.DefaultPageSize) =>
        toolRunner.Run("list_controls", applicationId, () => ToPage(queryService.ListControls(applicationId, screenId, nameFilter, page, pageSize), ToControlSummary));

    [McpServerTool(Name = "get_control", UseStructuredContent = true),
        Description("Read an active control by ID, optionally selecting an exact numeric version.")]
    public CallToolResult GetControl(
        [Description("Explicit application ID.")] string applicationId,
        [Description("Explicit control ID.")] string controlId,
        [Description("Optional exact version such as 1.9. Malformed versions return InvalidVersion.")] string? version = null) =>
        toolRunner.Run("get_control", controlId, () =>
        {
            Version? exactVersion = null;
            if (version != null && !Version.TryParse(version, out exactVersion))
                throw CreateToolError("InvalidVersion", $"Version '{version}' is not a valid numeric version.", controlId);
            var detail = queryService.GetControl(applicationId, controlId, exactVersion);
            return new ControlDetailResult(ToControlSummary(detail.Control), ToJsonElement(detail.Identity));
        });

    private static ApplicationTypeSummaryResult ToTypeSummary(ApplicationTypeInfo application) =>
        new(application.TypeKey, application.ApplicationType.Name, application.DisplayName, application.Description,
            application.SupportedPlatforms.ToArray());

    private static ApplicationSummaryResult ToApplicationSummary(ApplicationSummary application) =>
        new(application.ApplicationId, application.Name, application.TypeKey, application.TypeName,
            application.DisplayName, application.Description, application.SupportedPlatforms.ToArray(), application.ScreenCount);

    private static ControlSummaryResult ToControlSummary(ControlSummary control) =>
        new(control.ApplicationId, control.ControlId, control.Name, control.GroupName, control.Version,
            control.IdentityTypeKey, control.ScreenId, control.ScreenName);

    private static PageResult<TResult> ToPage<TSource, TResult>(RepositoryPage<TSource> page, Func<TSource, TResult> convert) =>
        new(page.Items.Select(convert).ToArray(), page.Page, page.PageSize, page.TotalCount, page.HasMore);
}

public sealed record CreatedApplicationResult(
    [property: System.Text.Json.Serialization.JsonPropertyName("applicationId")] string ApplicationId,
    [property: System.Text.Json.Serialization.JsonPropertyName("applicationName")] string ApplicationName,
    [property: System.Text.Json.Serialization.JsonPropertyName("typeKey")] string TypeKey,
    [property: System.Text.Json.Serialization.JsonPropertyName("homeScreenId")] string HomeScreenId,
    [property: System.Text.Json.Serialization.JsonPropertyName("settings")] JsonElement Settings,
    [property: System.Text.Json.Serialization.JsonPropertyName("explorerUpdated")] bool ExplorerUpdated,
    [property: System.Text.Json.Serialization.JsonPropertyName("warning")] string? Warning);
