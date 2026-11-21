#nullable enable
using Newtonsoft.Json.Linq;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Persistence.Services.Client;
using System.Text.Json;

namespace Pixel.Automation.AppExplorer.ViewModels.Application;

/// <summary>Describes a successfully persisted application and its initial Home screen.</summary>
public sealed record ApplicationCreationResult(ApplicationDescription Application, string HomeScreenId, JObject Settings,
    JsonElement SettingsJson);

/// <summary>Stable failure information for an application creation request.</summary>
public sealed class ApplicationCreationException : Exception
{
    public string Code { get; }
    public string? TargetId { get; }

    public ApplicationCreationException(string code, string message, string? targetId = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        TargetId = targetId;
    }
}

/// <summary>Creates and persists applications using the same schema and persistence path as the Designer.</summary>
public sealed class ApplicationCreationService
{
    private readonly ApplicationTypeRegistry typeRegistry;
    private readonly ApplicationSchemaService schemaService;
    private readonly IApplicationDataManager dataManager;

    public ApplicationCreationService(ApplicationTypeRegistry typeRegistry, ApplicationSchemaService schemaService,
        IApplicationDataManager dataManager)
    {
        this.typeRegistry = typeRegistry ?? throw new ArgumentNullException(nameof(typeRegistry));
        this.schemaService = schemaService ?? throw new ArgumentNullException(nameof(schemaService));
        this.dataManager = dataManager ?? throw new ArgumentNullException(nameof(dataManager));
    }

    /// <summary>Validates, constructs and persists an installed application with exactly one Home screen.</summary>
    /// <param name="typeKey">Stable key of a discovered application type.</param>
    /// <param name="applicationName">Requested name. Null preserves a constructor default or generates the Designer's numeric name.</param>
    /// <param name="settings">Optional editable settings, excluding the first-class ApplicationName field.</param>
    public async Task<ApplicationCreationResult> CreateAsync(string typeKey, string? applicationName, JObject? settings = null)
    {
        if (string.IsNullOrWhiteSpace(typeKey) || !typeRegistry.TryResolve(typeKey, out var typeInfo))
            throw new ApplicationCreationException("UnknownApplicationType", $"Application type '{typeKey}' is not installed.", typeKey);
        if (applicationName != null && string.IsNullOrWhiteSpace(applicationName))
            throw new ApplicationCreationException("InvalidApplicationName", "Application name must not be empty or whitespace.", typeKey);

        var values = settings == null ? new JObject() : (JObject)settings.DeepClone();
        if (values.Property(nameof(IApplication.ApplicationName), StringComparison.Ordinal) != null)
            throw new ApplicationCreationException("InvalidApplicationSettings",
                "ApplicationName is supplied separately and cannot be included in settings.", typeKey);
        if (applicationName != null)
            values[nameof(IApplication.ApplicationName)] = applicationName;

        IApplication application;
        try
        {
            application = (IApplication)schemaService.CreateApplication(typeKey, values);
        }
        catch (ApplicationValueConversionException exception)
        {
            throw new ApplicationCreationException("InvalidApplicationSettings", exception.Message, typeKey, exception);
        }
        catch (Exception exception)
        {
            throw new ApplicationCreationException("ApplicationCreationFailed",
                $"Could not construct application type '{typeKey}'.", typeKey, exception);
        }

        if (string.IsNullOrWhiteSpace(application.ApplicationName))
            application.ApplicationName = (dataManager.GetAllApplications().Count(saved => !saved.IsDeleted) + 1)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);

        var description = new ApplicationDescription(application)
        {
            ApplicationType = typeInfo.ApplicationType.Name,
            SupportedPlatforms = typeInfo.SupportedPlatforms.ToArray()
        };
        var homeScreen = new ApplicationScreen("Home");
        description.Screens.Add(homeScreen);

        // Project the response before persistence so a projection error cannot hide an already saved ID.
        JObject savedSettings;
        JsonElement settingsJson;
        try
        {
            savedSettings = schemaService.GetApplicationSettingsValues(typeKey, application);
            using var settingsDocument = JsonDocument.Parse(savedSettings.ToString(Newtonsoft.Json.Formatting.None));
            settingsJson = settingsDocument.RootElement.Clone();
        }
        catch (Exception exception)
        {
            throw new ApplicationCreationException("ApplicationCreationFailed",
                $"Could not prepare settings for application type '{typeKey}'.", typeKey, exception);
        }

        try
        {
            await dataManager.AddApplicationAsync(description).ConfigureAwait(false);
        }
        catch (Exception persistenceException)
        {
            var reconciliation = await ReconcileFailureAsync(description.ApplicationId, persistenceException).ConfigureAwait(false);
            throw reconciliation;
        }

        return new ApplicationCreationResult(description, homeScreen.ScreenId, savedSettings, settingsJson);
    }

    private async Task<ApplicationCreationException> ReconcileFailureAsync(string applicationId, Exception persistenceException)
    {
        try
        {
            var savedApplication = await dataManager.GetApplicationForReconciliationAsync(applicationId).ConfigureAwait(false);
            var message = savedApplication == null
                ? $"Persistence failed for application '{applicationId}'. Reconciliation found no saved application; do not retry until the repository is checked."
                : $"Persistence reported a failure for application '{applicationId}', but reconciliation found it saved. Do not retry this creation.";
            return new ApplicationCreationException("ApplicationPersistenceFailed", message, applicationId, persistenceException);
        }
        catch (Exception reconciliationException)
        {
            return new ApplicationCreationException("ApplicationPersistenceStateUnknown",
                $"Persistence failed for application '{applicationId}' and reconciliation also failed. Check this ID before retrying.",
                applicationId, new AggregateException(persistenceException, reconciliationException));
        }
    }
}
