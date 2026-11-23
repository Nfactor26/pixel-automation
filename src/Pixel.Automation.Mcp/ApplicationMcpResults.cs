#nullable enable
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pixel.Automation.Mcp;

public sealed record CreatedApplicationResult(
    [property: JsonPropertyName("applicationId")] string ApplicationId,
    [property: JsonPropertyName("applicationName")] string ApplicationName,
    [property: JsonPropertyName("typeKey")] string TypeKey,
    [property: JsonPropertyName("homeScreenId")] string HomeScreenId,
    [property: JsonPropertyName("settings")] JsonElement Settings,
    [property: JsonPropertyName("explorerUpdated")] bool? ExplorerUpdated,
    [property: JsonPropertyName("warning")] string? Warning);

public sealed record ApplicationTypesResult(
    [property: JsonPropertyName("items")] IReadOnlyList<ApplicationTypeSummaryResult> Items,
    [property: JsonPropertyName("selectedType")] ApplicationTypeSchemaResult? SelectedType);

public sealed record ApplicationTypeSummaryResult(
    [property: JsonPropertyName("typeKey")] string TypeKey,
    [property: JsonPropertyName("typeName")] string TypeName,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("supportedPlatforms")] IReadOnlyList<string> SupportedPlatforms);

public sealed record ApplicationTypeSchemaResult(
    [property: JsonPropertyName("applicationType")] ApplicationTypeSummaryResult ApplicationType,
    [property: JsonPropertyName("settingsSchema")] JsonElement SettingsSchema,
    [property: JsonPropertyName("controlIdentitySchemas")] IReadOnlyList<IdentitySchemaResult> ControlIdentitySchemas);

public sealed record IdentitySchemaResult(
    [property: JsonPropertyName("identityTypeKey")] string IdentityTypeKey,
    [property: JsonPropertyName("schema")] JsonElement Schema);

public sealed record ApplicationSummaryResult(
    [property: JsonPropertyName("applicationId")] string ApplicationId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("typeKey")] string TypeKey,
    [property: JsonPropertyName("typeName")] string TypeName,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("supportedPlatforms")] IReadOnlyList<string> SupportedPlatforms,
    [property: JsonPropertyName("screenCount")] int ScreenCount);

public sealed record ApplicationScreenResult(
    [property: JsonPropertyName("screenId")] string ScreenId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("controlCount")] int ControlCount);

public sealed record ApplicationDetailResult(
    [property: JsonPropertyName("application")] ApplicationSummaryResult Application,
    [property: JsonPropertyName("settings")] JsonElement Settings,
    [property: JsonPropertyName("settingsRevision")] string SettingsRevision,
    [property: JsonPropertyName("screens")] IReadOnlyList<ApplicationScreenResult> Screens);

public sealed record UpdatedApplicationResult(
    [property: JsonPropertyName("applicationId")] string ApplicationId,
    [property: JsonPropertyName("applicationName")] string ApplicationName,
    [property: JsonPropertyName("settingsRevision")] string SettingsRevision,
    [property: JsonPropertyName("settings")] JsonElement Settings,
    [property: JsonPropertyName("explorerUpdated")] bool? ExplorerUpdated,
    [property: JsonPropertyName("warning")] string? Warning);

public sealed record CreatedScreenResult(
    [property: JsonPropertyName("applicationId")] string ApplicationId,
    [property: JsonPropertyName("screenId")] string ScreenId,
    [property: JsonPropertyName("screenName")] string ScreenName,
    [property: JsonPropertyName("persistenceOutcome")] string PersistenceOutcome,
    [property: JsonPropertyName("explorerUpdated")] bool? ExplorerUpdated,
    [property: JsonPropertyName("warning")] string? Warning);

public sealed record RegisteredControlResult(
    [property: JsonPropertyName("applicationId")] string ApplicationId,
    [property: JsonPropertyName("screenId")] string ScreenId,
    [property: JsonPropertyName("controlId")] string ControlId,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("persistenceOutcome")] string PersistenceOutcome,
    [property: JsonPropertyName("explorerUpdated")] bool? ExplorerUpdated,
    [property: JsonPropertyName("warning")] string? Warning);

public sealed record ControlSummaryResult(
    [property: JsonPropertyName("applicationId")] string ApplicationId,
    [property: JsonPropertyName("controlId")] string ControlId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("groupName")] string GroupName,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("identityTypeKey")] string IdentityTypeKey,
    [property: JsonPropertyName("screenId")] string ScreenId,
    [property: JsonPropertyName("screenName")] string ScreenName);

public sealed record ControlDetailResult(
    [property: JsonPropertyName("control")] ControlSummaryResult Control,
    [property: JsonPropertyName("identity")] JsonElement Identity);
