#nullable enable
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Persistence.Services.Client;
using System.IO;
using System.Text.Json;

namespace Pixel.Automation.Applications;

/// <summary>A deterministic, zero-based page of repository results.</summary>
public sealed record RepositoryPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount, bool HasMore);

/// <summary>Compact metadata for one non-deleted application.</summary>
public sealed record ApplicationSummary(string ApplicationId, string Name, string TypeKey, string TypeName,
    string DisplayName, string Description, IReadOnlyList<string> SupportedPlatforms, int ScreenCount);

/// <summary>A screen and the number of distinct controls currently active on it.</summary>
public sealed record ApplicationScreenSummary(string ScreenId, string Name, int ControlCount);

/// <summary>Application metadata, detached settings and screen summaries.</summary>
public sealed record ApplicationDetail(ApplicationSummary Application, JsonElement Settings, string SettingsRevision,
    IReadOnlyList<ApplicationScreenSummary> Screens);

/// <summary>Compact details for one active control and its single owning screen.</summary>
public sealed record ControlSummary(string ApplicationId, string ControlId, string Name, string GroupName,
    string Version, string IdentityTypeKey, string ScreenId, string ScreenName);

/// <summary>A control summary and its detached, writable identity projection.</summary>
public sealed record ControlDetail(ControlSummary Control, JsonElement Identity);

/// <summary>Stable error categories returned by repository queries.</summary>
public enum RepositoryQueryErrorCode
{
    /// <summary>The requested zero-based page is negative.</summary>
    InvalidPage,
    /// <summary>The requested page size is outside the supported range.</summary>
    InvalidPageSize,
    /// <summary>The requested application ID is not present in committed data.</summary>
    UnknownApplication,
    /// <summary>The saved application type is not installed or does not match its runtime object.</summary>
    UnsupportedApplicationType,
    /// <summary>The requested screen is unknown.</summary>
    UnknownScreen,
    /// <summary>The requested screen belongs to another application.</summary>
    ScreenBelongsToAnotherApplication,
    /// <summary>The requested control is missing, deleted or not registered to the application.</summary>
    UnknownControl,
    /// <summary>The requested exact revision does not exist.</summary>
    VersionNotFound,
    /// <summary>A control ID is listed on more than one distinct screen in the application.</summary>
    InconsistentControlMembership
}

/// <summary>Describes a failed repository query with a stable code and target identifier.</summary>
public sealed class RepositoryQueryException : Exception
{
    public RepositoryQueryErrorCode Code { get; }
    public string TargetId { get; }

    public RepositoryQueryException(RepositoryQueryErrorCode code, string targetId, string message)
        : base(message)
    {
        Code = code;
        TargetId = targetId;
    }
}

/// <summary>Reads committed application and control data from the configured application repository.</summary>
/// <remarks>Every public call reads current saved application membership. Revision data is cached only during that call.</remarks>
public sealed class ApplicationRepositoryQueryService
{
    /// <summary>Default number of results returned by a paged query.</summary>
    public const int DefaultPageSize = 50;
    /// <summary>Maximum number of results returned by a paged query.</summary>
    public const int MaximumPageSize = 100;

    private readonly IApplicationDataManager dataManager;
    private readonly IApplicationTypeRegistry typeRegistry;
    private readonly ApplicationSchemaService schemaService;

    /// <summary>Creates a query service backed by the configured data manager and installed type/schema services.</summary>
    public ApplicationRepositoryQueryService(IApplicationDataManager dataManager,
        IApplicationTypeRegistry typeRegistry, ApplicationSchemaService schemaService)
    {
        this.dataManager = dataManager ?? throw new ArgumentNullException(nameof(dataManager));
        this.typeRegistry = typeRegistry ?? throw new ArgumentNullException(nameof(typeRegistry));
        this.schemaService = schemaService ?? throw new ArgumentNullException(nameof(schemaService));
    }

    /// <summary>Lists non-deleted applications in stable name and ID order.</summary>
    /// <param name="nameFilter">Optional case-insensitive substring filter on the application name.</param>
    /// <param name="page">Zero-based page number.</param>
    /// <param name="pageSize">Number of results, from one through <see cref="MaximumPageSize"/>.</param>
    /// <returns>A page of compact application summaries.</returns>
    public RepositoryPage<ApplicationSummary> ListApplications(string? nameFilter = null,
        int page = 0, int pageSize = DefaultPageSize)
    {
        ValidatePage(page, pageSize);
        IEnumerable<ApplicationDescription> applications = LoadApplications().Where(application => !application.IsDeleted);
        if (!string.IsNullOrWhiteSpace(nameFilter))
            applications = applications.Where(application => (application.ApplicationName ?? string.Empty)
                .Contains(nameFilter, StringComparison.OrdinalIgnoreCase));

        var ordered = applications.Select(ToSummary)
            .OrderBy(application => application.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(application => application.ApplicationId, StringComparer.Ordinal)
            .ToArray();
        return CreatePage(ordered, page, pageSize);
    }

    /// <summary>Gets a detached application detail including committed settings and active control counts by screen.</summary>
    /// <param name="applicationId">The explicit repository application ID.</param>
    /// <returns>The application summary, settings and screen summaries.</returns>
    public ApplicationDetail GetApplication(string applicationId)
    {
        var application = GetCommittedApplication(applicationId);
        var summary = ToSummary(application);
        if (!typeRegistry.TryResolve(summary.TypeKey, out var typeInfo)
            || application.ApplicationDetails == null
            || !typeInfo.ApplicationType.IsInstanceOfType(application.ApplicationDetails))
        {
            throw new RepositoryQueryException(RepositoryQueryErrorCode.UnsupportedApplicationType, summary.TypeKey,
                $"Application type '{summary.TypeKey}' is not installed or does not match the saved application.");
        }

        var settings = schemaService.GetApplicationSettingsValues(summary.TypeKey, application.ApplicationDetails);
        var settingsRevision = ApplicationUpdateService.ComputeRevision(application, summary.TypeKey, settings);
        var revisions = new ControlRevisionSnapshot(this, application);
        var activeControlIds = revisions.GetActiveControls().Keys.ToHashSet(StringComparer.Ordinal);
        var screens = application.Screens.Select(screen => ToScreenSummary(screen, activeControlIds)).ToArray();
        return new ApplicationDetail(summary, settings, settingsRevision, screens);
    }

    /// <summary>Lists one latest, non-deleted revision for each control in an application or screen.</summary>
    /// <remarks>Each result has one owning screen. Duplicate IDs on that screen collapse into one membership. IDs owned by multiple screens cause <see cref="RepositoryQueryErrorCode.InconsistentControlMembership"/>.</remarks>
    /// <param name="applicationId">The explicit repository application ID.</param>
    /// <param name="screenId">Optional screen ID to restrict which controls are listed.</param>
    /// <param name="nameFilter">Optional case-insensitive substring filter on the control name.</param>
    /// <param name="page">Zero-based page number.</param>
    /// <param name="pageSize">Number of results, from one through <see cref="MaximumPageSize"/>.</param>
    /// <returns>A page of control summaries, each with one screen owner.</returns>
    public RepositoryPage<ControlSummary> ListControls(string applicationId, string? screenId = null,
        string? nameFilter = null, int page = 0, int pageSize = DefaultPageSize)
    {
        ValidatePage(page, pageSize);
        var applications = LoadApplications();
        var application = FindApplication(applications, applicationId);
        var screens = application.Screens.ToArray();
        ApplicationScreen[] requestedScreens;
        if (screenId == null)
        {
            requestedScreens = screens;
        }
        else
        {
            requestedScreens = screens.Where(screen => string.Equals(screen.ScreenId, screenId, StringComparison.Ordinal)).ToArray();
            if (requestedScreens.Length == 0)
            {
                var belongsToAnotherApplication = applications.Any(other => !other.IsDeleted
                    && !string.Equals(other.ApplicationId, applicationId, StringComparison.Ordinal)
                    && other.Screens.Any(screen => string.Equals(screen.ScreenId, screenId, StringComparison.Ordinal)));
                var code = belongsToAnotherApplication ? RepositoryQueryErrorCode.ScreenBelongsToAnotherApplication : RepositoryQueryErrorCode.UnknownScreen;
                var reason = belongsToAnotherApplication ? "belongs to another application" : "does not exist";
                throw new RepositoryQueryException(code, screenId, $"Screen '{screenId}' {reason} in application '{applicationId}'.");
            }
        }

        var memberships = screens.SelectMany(screen => screen.AvailableControls.Distinct(StringComparer.Ordinal)
                .Select(controlId => (Screen: screen, ControlId: controlId)))
            .GroupBy(item => item.ControlId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Screen)
                .DistinctBy(screen => screen.ScreenId, StringComparer.Ordinal)
                .OrderBy(screen => screen.ScreenId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var visibleScreenIds = requestedScreens.Select(screen => screen.ScreenId).ToHashSet(StringComparer.Ordinal);
        var candidateIds = memberships.Where(pair => pair.Value.Any(screen => visibleScreenIds.Contains(screen.ScreenId)))
            .Select(pair => pair.Key).OrderBy(id => id, StringComparer.Ordinal);
        var revisions = new ControlRevisionSnapshot(this, application);

        var controls = new List<ControlSummary>();
        foreach (var controlId in candidateIds)
        {
            var owningScreens = memberships[controlId];
            EnsureSingleScreenOwner(application, controlId, owningScreens);
            if (!revisions.TryGetActiveControl(controlId, out var latest)) continue;
            if (!string.IsNullOrWhiteSpace(nameFilter)
                && !(latest.ControlName ?? string.Empty).Contains(nameFilter, StringComparison.OrdinalIgnoreCase)) continue;

            var owningScreen = owningScreens.Single();
            controls.Add(ToControlSummary(latest, owningScreen));
        }

        var ordered = controls.OrderBy(control => control.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(control => control.ControlId, StringComparer.Ordinal).ToArray();
        return CreatePage(ordered, page, pageSize);
    }

    /// <summary>Gets a control's latest active revision or the requested exact revision.</summary>
    /// <remarks>The control must have exactly one distinct screen owner, even if its ID appears repeatedly on that screen.</remarks>
    /// <param name="applicationId">The explicit repository application ID.</param>
    /// <param name="controlId">The explicit repository control ID.</param>
    /// <param name="exactVersion">Optional exact numeric version. When omitted, the latest version is read.</param>
    /// <returns>The requested revision summary and its detached identity.</returns>
    public ControlDetail GetControl(string applicationId, string controlId, Version? exactVersion = null)
    {
        var application = GetCommittedApplication(applicationId);
        var screenMemberships = application.Screens.Where(screen => screen.AvailableControls.Contains(controlId, StringComparer.Ordinal))
            .DistinctBy(screen => screen.ScreenId, StringComparer.Ordinal)
            .OrderBy(screen => screen.ScreenId, StringComparer.Ordinal).ToArray();
        if (screenMemberships.Length == 0)
            throw new RepositoryQueryException(RepositoryQueryErrorCode.UnknownControl, controlId,
                $"Control '{controlId}' is not registered to application '{applicationId}'.");
        EnsureSingleScreenOwner(application, controlId, screenMemberships);

        var revisions = new ControlRevisionSnapshot(this, application);
        var versions = revisions.GetVersions(controlId);
        if (versions.Length == 0 || versions[^1].IsDeleted)
            throw UnknownControl(applicationId, controlId);

        ControlDescription requested;
        if (exactVersion == null)
        {
            requested = versions[^1];
        }
        else
        {
            requested = versions.FirstOrDefault(control => control.Version.Equals(exactVersion))
                ?? throw new RepositoryQueryException(RepositoryQueryErrorCode.VersionNotFound, exactVersion.ToString(),
                    $"Control '{controlId}' has no version '{exactVersion}'.");
            if (requested.IsDeleted) throw UnknownControl(applicationId, controlId);
        }

        var identity = requested.ControlDetails;
        if (identity == null)
            throw new RepositoryQueryException(RepositoryQueryErrorCode.UnsupportedApplicationType, controlId,
                $"Control '{controlId}' does not contain a registered identity.");
        var typeInfo = GetApplicationTypeInfo(application);
        if (typeInfo == null)
            throw new RepositoryQueryException(RepositoryQueryErrorCode.UnsupportedApplicationType, applicationId,
                $"Application type '{application.ApplicationDetails?.GetType().FullName}' is not installed.");
        var identityValues = schemaService.GetControlIdentityValues(typeInfo.TypeKey, identity);
        var owningScreen = screenMemberships.Single();
        var summary = ToControlSummary(requested, owningScreen);
        return new ControlDetail(summary, identityValues);
    }

    private ApplicationDescription[] LoadApplications() => dataManager.GetAllApplications().ToArray();

    private ApplicationDescription GetCommittedApplication(string applicationId)
    {
        if (string.IsNullOrWhiteSpace(applicationId) || applicationId is "." or ".."
            || Path.GetFileName(applicationId) != applicationId)
            throw UnknownApplication(applicationId);

        var application = dataManager.GetSavedApplication(applicationId);

        return application != null && !application.IsDeleted
            ? application
            : throw UnknownApplication(applicationId);
    }

    private static RepositoryQueryException UnknownApplication(string applicationId) =>
        new(RepositoryQueryErrorCode.UnknownApplication, applicationId,
            $"Application '{applicationId}' was not found.");

    private static ApplicationDescription FindApplication(IEnumerable<ApplicationDescription> applications, string applicationId)
    {
        var application = applications.FirstOrDefault(candidate => !candidate.IsDeleted
            && string.Equals(candidate.ApplicationId, applicationId, StringComparison.Ordinal));
        return application ?? throw new RepositoryQueryException(RepositoryQueryErrorCode.UnknownApplication, applicationId,
            $"Application '{applicationId}' was not found.");
    }

    private ApplicationSummary ToSummary(ApplicationDescription application)
    {
        var typeInfo = GetApplicationTypeInfo(application);
        var runtimeType = application.ApplicationDetails?.GetType();
        var typeKey = typeInfo?.TypeKey ?? (runtimeType == null ? application.ApplicationType : ApplicationTypeRegistry.GetTypeKey(runtimeType));
        return new ApplicationSummary(application.ApplicationId, application.ApplicationName ?? string.Empty,
            typeKey ?? string.Empty, runtimeType?.Name ?? application.ApplicationType ?? string.Empty,
            typeInfo?.DisplayName ?? application.ApplicationType ?? runtimeType?.Name ?? string.Empty,
            typeInfo?.Description ?? application.ApplicationType ?? runtimeType?.Name ?? string.Empty,
            (application.SupportedPlatforms ?? typeInfo?.SupportedPlatforms ?? Array.Empty<string>()).ToArray(),
            application.Screens.Count);
    }

    private ApplicationTypeInfo? GetApplicationTypeInfo(ApplicationDescription application)
    {
        var runtimeType = application.ApplicationDetails?.GetType();
        if (runtimeType == null) return null;
        var typeKey = ApplicationTypeRegistry.GetTypeKey(runtimeType);
        return typeRegistry.TryResolve(typeKey, out var typeInfo) && typeInfo.ApplicationType == runtimeType ? typeInfo : null;
    }

    private static ApplicationScreenSummary ToScreenSummary(ApplicationScreen screen, IReadOnlySet<string> activeControlIds)
    {
        // Membership is the persisted index; only distinct IDs with a live latest revision contribute to the count.
        var count = screen.AvailableControls.Distinct(StringComparer.Ordinal).Count(activeControlIds.Contains);
        return new ApplicationScreenSummary(screen.ScreenId, screen.ScreenName, count);
    }

    private static void EnsureSingleScreenOwner(ApplicationDescription application, string controlId,
        IReadOnlyCollection<ApplicationScreen> screens)
    {
        if (screens.Count <= 1) return;
        var screenIds = string.Join(", ", screens.Select(screen => $"'{screen.ScreenId}' ({screen.ScreenName})"));
        throw new RepositoryQueryException(RepositoryQueryErrorCode.InconsistentControlMembership, controlId,
            $"Control '{controlId}' in application '{application.ApplicationId}' is listed on multiple screens: {screenIds}.");
    }

    private IEnumerable<ControlDescription> GetControlVersions(string applicationId, string controlId)
    {
        try
        {
            return dataManager.GetAllVersionsOfControl(applicationId, controlId).ToArray();
        }
        catch (DirectoryNotFoundException)
        {
            return Array.Empty<ControlDescription>();
        }
    }

    private ControlSummary ToControlSummary(ControlDescription control, ApplicationScreen screen) =>
        new(control.ApplicationId, control.ControlId, control.ControlName ?? string.Empty, control.GroupName ?? string.Empty,
            control.Version.ToString(), control.ControlDetails == null ? string.Empty : ApplicationTypeRegistry.GetTypeKey(control.ControlDetails.GetType()),
            screen.ScreenId, screen.ScreenName);

    private static RepositoryQueryException UnknownControl(string applicationId, string controlId) =>
        new(RepositoryQueryErrorCode.UnknownControl, controlId, $"Control '{controlId}' was not found in application '{applicationId}'.");

    private static void ValidatePage(int page, int pageSize)
    {
        if (page < 0)
            throw new RepositoryQueryException(RepositoryQueryErrorCode.InvalidPage, page.ToString(), "Page must be zero or greater.");
        if (pageSize < 1 || pageSize > MaximumPageSize)
            throw new RepositoryQueryException(RepositoryQueryErrorCode.InvalidPageSize, pageSize.ToString(),
                $"Page size must be between 1 and {MaximumPageSize}.");
    }

    private static RepositoryPage<T> CreatePage<T>(T[] orderedItems, int page, int pageSize)
    {
        var offset = (long)page * pageSize;
        var items = offset >= orderedItems.Length ? Array.Empty<T>() : orderedItems.Skip((int)offset).Take(pageSize).ToArray();
        return new RepositoryPage<T>(items, page, pageSize, orderedItems.Length, offset + items.Length < orderedItems.Length);
    }

    /// <summary>Caches revisions only for one query so related projections reuse reads without hiding later saves.</summary>
    private sealed class ControlRevisionSnapshot
    {
        private readonly ApplicationRepositoryQueryService queryService;
        private readonly ApplicationDescription application;
        private readonly Dictionary<string, ControlDescription[]> versionsByControlId = new(StringComparer.Ordinal);
        private Dictionary<string, ControlDescription>? activeControls;

        public ControlRevisionSnapshot(ApplicationRepositoryQueryService queryService, ApplicationDescription application)
        {
            this.queryService = queryService;
            this.application = application;
        }

        public ControlDescription[] GetVersions(string controlId)
        {
            if (!versionsByControlId.TryGetValue(controlId, out var versions))
            {
                // Revision folders are read once per distinct membership ID, then sorted numerically by Version.
                versions = queryService.GetControlVersions(application.ApplicationId, controlId)
                    .Where(control => control.Version != null
                        && string.Equals(control.ApplicationId, application.ApplicationId, StringComparison.Ordinal)
                        && string.Equals(control.ControlId, controlId, StringComparison.Ordinal))
                    .OrderBy(control => control.Version)
                    .ThenBy(control => control.ControlName, StringComparer.Ordinal)
                    .ToArray();
                versionsByControlId.Add(controlId, versions);
            }
            return versions;
        }

        public IReadOnlyDictionary<string, ControlDescription> GetActiveControls()
        {
            if (activeControls != null) return activeControls;

            activeControls = new Dictionary<string, ControlDescription>(StringComparer.Ordinal);
            var controlIds = application.Screens.SelectMany(screen => screen.AvailableControls)
                .Distinct(StringComparer.Ordinal);
            foreach (var controlId in controlIds)
            {
                if (TryGetActiveControl(controlId, out var latest))
                    activeControls.Add(controlId, latest);
            }
            return activeControls;
        }

        public bool TryGetActiveControl(string controlId, out ControlDescription latest)
        {
            var versions = GetVersions(controlId);
            // Missing revisions and a deleted latest revision are not active controls.
            if (versions.Length == 0 || versions[^1].IsDeleted)
            {
                latest = null!;
                return false;
            }
            latest = versions[^1];
            return true;
        }
    }
}
