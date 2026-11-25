#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.ComponentModel;

using static Pixel.Automation.Mcp.McpToolRunner;

namespace Pixel.Automation.Mcp;

/// <summary>Application and control tools backed by the Designer repository and shared creation operation.</summary>
[McpServerToolType]
public sealed class ApplicationMcpTools
{
    private readonly IApplicationTypeRegistry typeRegistry;
    private readonly ApplicationSchemaService schemaService;
    private readonly ApplicationRepositoryQueryService queryService;
    private readonly IApplicationCreationService creationService;
    private readonly IApplicationScreenCreationService screenCreationService;
    private readonly IApplicationControlRegistrationService controlRegistrationService;
    private readonly IApplicationUpdateService updateService;
    private readonly ApplicationPostCreateCallback? postCreateCallback;
    private readonly ApplicationPostUpdateCallback? postUpdateCallback;
    private readonly ApplicationPostScreenCreateCallback? postScreenCreateCallback;
    private readonly ApplicationPostControlCreateCallback? postControlCreateCallback;
    private readonly McpToolRunner toolRunner;
    private readonly ILogger<ApplicationMcpTools> logger;

    public ApplicationMcpTools(IApplicationTypeRegistry typeRegistry, ApplicationSchemaService schemaService,
        ApplicationRepositoryQueryService queryService, IApplicationCreationService creationService,
        IApplicationUpdateService updateService, IApplicationScreenCreationService screenCreationService,
        IApplicationControlRegistrationService controlRegistrationService,
        McpToolRunner toolRunner, ILogger<ApplicationMcpTools> logger,
        ApplicationPostCreateCallback? postCreateCallback = null,
        ApplicationPostUpdateCallback? postUpdateCallback = null,
        ApplicationPostScreenCreateCallback? postScreenCreateCallback = null,
        ApplicationPostControlCreateCallback? postControlCreateCallback = null)
    {
        this.typeRegistry = typeRegistry;
        this.schemaService = schemaService;
        this.queryService = queryService;
        this.creationService = creationService;
        this.screenCreationService = screenCreationService;
        this.controlRegistrationService = controlRegistrationService;
        this.updateService = updateService;
        this.toolRunner = toolRunner;
        this.logger = logger;
        this.postCreateCallback = postCreateCallback;
        this.postUpdateCallback = postUpdateCallback;
        this.postScreenCreateCallback = postScreenCreateCallback;
        this.postControlCreateCallback = postControlCreateCallback;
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

            if (settings.HasValue)
            {
                if (settings.Value.ValueKind != JsonValueKind.Object)
                    throw McpToolRunner.CreateToolError("InvalidApplicationSettings", "Settings must be a JSON object.", typeKey);
            }

            var created = await creationService.CreateAsync(typeKey, applicationName, settings).ConfigureAwait(false);
            bool? explorerUpdated = postCreateCallback == null ? null : true;
            string? warning = null;
            if (postCreateCallback != null)
            {
                try
                {
                    await postCreateCallback(created.Application).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    explorerUpdated = false;
                    warning = $"The application was saved, but the Designer explorer could not refresh. Retrieve application '{created.Application.ApplicationId}' by ID; do not repeat creation.";
                    logger.LogError(exception, "Post-create callback failed after application {ApplicationId} and Home screen {HomeScreenId} were saved.",
                        created.Application.ApplicationId, created.HomeScreenId);
                }
            }

            return new CreatedApplicationResult(created.Application.ApplicationId, created.Application.ApplicationName,
                typeKey, created.HomeScreenId, created.Settings, explorerUpdated, warning);
        });

    [McpServerTool(Name = "update_application", UseStructuredContent = true),
        Description("Update an application's name and/or settings using the revision returned by get_application.")]
    public Task<CallToolResult> UpdateApplication(
        [Description("Explicit application ID.")] string applicationId,
        [Description("Opaque settingsRevision read from get_application. Updates with stale revisions are rejected.")] string expectedRevision,
        [Description("Optional new application name. Omit to preserve the current name.")] string? applicationName = null,
        [Description("Optional partial settings object matching this application's settings schema.")] JsonElement? settingsPatch = null) =>
        toolRunner.RunAsync("update_application", applicationId, async () =>
        {
            var updated = await updateService.UpdateAsync(applicationId, expectedRevision, applicationName, settingsPatch)
                .ConfigureAwait(false);
            bool? explorerUpdated = postUpdateCallback == null ? null : true;
            string? warning = null;
            if (postUpdateCallback != null)
            {
                try
                {
                    await postUpdateCallback(updated.Application, updated.Revision).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    explorerUpdated = false;
                    warning = $"The application was saved, but the Designer explorer could not refresh. Retrieve application '{updated.ApplicationId}' and revision '{updated.Revision}'; do not repeat this update without reading it first.";
                    logger.LogError(exception, "Post-update callback failed after application {ApplicationId} was saved at revision {Revision}.",
                        updated.ApplicationId, updated.Revision);
                }
            }

            return new UpdatedApplicationResult(updated.ApplicationId, updated.ApplicationName, updated.Revision,
                updated.Settings, explorerUpdated, warning);
        });

    [McpServerTool(Name = "add_screen", UseStructuredContent = true),
        Description("Create and persist a screen on an application using the Designer screen naming rules.")]
    public Task<CallToolResult> AddScreen(
        [Description("Explicit application ID. The current application selection is not required.")] string applicationId,
          [Description("Screen name: the full value must contain at least three ASCII letters and be unique without regard to case.")] string screenName) =>
        toolRunner.RunAsync("add_screen", applicationId, async () =>
        {
            var created = await screenCreationService.CreateAsync(applicationId, screenName).ConfigureAwait(false);
            bool? explorerUpdated = postScreenCreateCallback == null ? null : true;
            string? warning = created.Warning;
            if (postScreenCreateCallback != null)
            {
                try
                {
                    await postScreenCreateCallback(created.ApplicationId, created.ScreenId).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    explorerUpdated = false;
                    warning = AppendWarning(warning,
                        $"The screen was saved with ID '{created.ScreenId}', but the Designer explorer could not refresh the committed snapshot. Read application '{created.ApplicationId}' before retrying.");
                    logger.LogError(exception, "Post-screen callback failed after screen {ScreenId} was saved on application {ApplicationId}.",
                        created.ScreenId, created.ApplicationId);
                }
            }

            return new CreatedScreenResult(created.ApplicationId, created.ScreenId, created.ScreenName,
                created.PersistenceOutcome, explorerUpdated, warning);
        });

    [McpServerTool(Name = "add_control", UseStructuredContent = true),
        Description("Register a plugin-defined control identity on an application's screen.")]
    public Task<CallToolResult> AddControl(
        [Description("Explicit application ID that owns the control.")] string applicationId,
        [Description("Explicit screen ID belonging to the application.")] string screenId,
        [Description("Display name for the registered control.")] string controlName,
        [Description("Native identity values matching a registered identity schema for the application's plugin.")] JsonElement identity) =>
        toolRunner.RunAsync("add_control", applicationId, async () =>
        {
            if (string.IsNullOrWhiteSpace(applicationId))
                throw CreateToolError("InvalidApplicationId", "Application ID must not be empty or whitespace.", applicationId);
            if (string.IsNullOrWhiteSpace(screenId))
                throw CreateToolError("InvalidScreenId", "Screen ID must not be empty or whitespace.", applicationId);
            if (string.IsNullOrWhiteSpace(controlName))
                throw CreateToolError("InvalidControlName", "Control name must not be empty or whitespace.", applicationId);

            var application = queryService.GetApplication(applicationId);
            if (!application.Screens.Any(screen => string.Equals(screen.ScreenId, screenId, StringComparison.Ordinal)))
                throw new McpToolException(new ToolErrorResult("ScreenNotInApplication",
                    $"Screen '{screenId}' does not belong to application '{applicationId}'.", screenId, screenId,
                    ApplicationId: applicationId));

            var typeKey = application.Application.TypeKey;
            if (!typeRegistry.TryResolve(typeKey, out _))
                throw CreateToolError("UnsupportedApplicationType",
                    $"Application type '{typeKey}' is not installed.", applicationId);
            var identitySchemas = schemaService.GetControlIdentitySchemas(typeKey);
            if (identitySchemas.Count == 0)
                throw CreateToolError("UnsupportedApplicationType",
                    $"Application type '{typeKey}' does not register a control identity.", applicationId);

            IControlIdentity nativeIdentity;
            try
            {
                nativeIdentity = schemaService.CreateControlIdentity(typeKey, identity);
            }
            catch (ControlIdentitySelectionException exception)
            {
                var errorCode = exception.Reason switch
                {
                    ControlIdentitySelectionFailureReason.IdentityTypeRequired => "IdentityTypeRequired",
                    ControlIdentitySelectionFailureReason.UnknownIdentityKind => "UnknownIdentityKind",
                    ControlIdentitySelectionFailureReason.InvalidDiscriminatorValue => "InvalidControlIdentity",
                    _ => "InvalidControlIdentity"
                };
                throw CreateToolError(errorCode, exception.Message, applicationId);
            }
            catch (ApplicationValueConversionException exception)
            {
                throw CreateToolError("InvalidControlIdentity", exception.Message, applicationId);
            }
            catch (ArgumentException exception)
            {
                throw CreateToolError("InvalidControlIdentity", exception.Message, applicationId);
            }

            var control = new ControlDescription(nativeIdentity)
            {
                ControlName = controlName,
                Version = new Version(1, 0)
            };
            var registered = await controlRegistrationService.RegisterAsync(applicationId, screenId, control)
                .ConfigureAwait(false);

            bool? explorerUpdated = postControlCreateCallback == null ? null : false;
            var warning = registered.Warning;
            if (postControlCreateCallback != null)
            {
                try
                {
                    explorerUpdated = await postControlCreateCallback(applicationId, screenId,
                        registered.ControlId, registered.Version).ConfigureAwait(false);
                    if (explorerUpdated != true)
                        warning = AppendWarning(warning,
                            $"Control '{registered.ControlId}' version '{registered.Version}' was saved, but Designer could not verify the committed control and screen membership for its explorer. Read the control by ID before retrying.");
                }
                catch (Exception exception)
                {
                    explorerUpdated = false;
                    warning = AppendWarning(warning,
                        $"Control '{registered.ControlId}' version '{registered.Version}' was saved, but the Designer explorer could not refresh. Read control '{registered.ControlId}' before retrying.");
                    logger.LogError(exception,
                        "Post-control callback failed after control {ControlId} version {Version} was saved on screen {ScreenId} of application {ApplicationId}.",
                        registered.ControlId, registered.Version, screenId, applicationId);
                }
            }

            return new RegisteredControlResult(registered.ApplicationId, registered.ScreenId, registered.ControlId,
                registered.Version.ToString(), registered.PersistenceOutcome, explorerUpdated, warning);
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
                    .Select(ToTypeSummary).ToArray(), SelectedType: null);
            }

            if (!typeRegistry.TryResolve(typeKey, out var applicationType))
                throw CreateToolError("UnknownApplicationType", $"Application type '{typeKey}' is not installed.", typeKey);

            var settingsSchema = schemaService.GetApplicationSettingsSchema(typeKey, includeDefaults: true);
            var identities = schemaService.GetControlIdentitySchemas(typeKey, includeDefaults: true)
                .Select(identity => new IdentitySchemaResult(ApplicationTypeRegistry.GetTypeKey(identity.IdentityType),
                    identity.Schema)).ToArray();
            return new ApplicationTypesResult(new[] { ToTypeSummary(applicationType) },
                new ApplicationTypeSchemaResult(ToTypeSummary(applicationType), settingsSchema, identities));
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
            return new ApplicationDetailResult(ToApplicationSummary(detail.Application), detail.Settings,
                detail.SettingsRevision,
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
            return new ControlDetailResult(ToControlSummary(detail.Control), detail.Identity);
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

    private static string AppendWarning(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : $"{current} {next}";
}
