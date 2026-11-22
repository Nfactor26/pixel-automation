#nullable enable
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Persistence.Services.Client;
using System.Security.Cryptography;
using System.Text.Json;

namespace Pixel.Automation.Applications;

/// <summary>A detached application copy and the revision observed when editing began.</summary>
public sealed record ApplicationUpdateDraft(ApplicationDescription Application, string Revision);

/// <summary>The saved application projection and its new opaque settings revision.</summary>
public sealed record ApplicationUpdateResult(string ApplicationId, string ApplicationName, string Revision,
    JsonElement Settings, ApplicationDescription Application);

/// <summary>Stable errors raised while updating committed application settings.</summary>
public sealed class ApplicationUpdateException : Exception
{
    public string Code { get; }
    public string TargetId { get; }

    public ApplicationUpdateException(string code, string targetId, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        TargetId = targetId;
    }
}

/// <summary>Updates application name and plugin settings with revision checks and configured persistence.</summary>
public sealed class ApplicationUpdateService : IApplicationUpdateService
{
    private readonly IApplicationDataManager dataManager;
    private readonly IApplicationTypeRegistry typeRegistry;
    private readonly ApplicationSchemaService schemaService;
    private readonly ISerializer serializer;
    private readonly IApplicationWriteCoordinator writeCoordinator;

    public ApplicationUpdateService(IApplicationDataManager dataManager, IApplicationTypeRegistry typeRegistry,
        ApplicationSchemaService schemaService, ISerializer serializer, IApplicationWriteCoordinator writeCoordinator)
    {
        this.dataManager = dataManager ?? throw new ArgumentNullException(nameof(dataManager));
        this.typeRegistry = typeRegistry ?? throw new ArgumentNullException(nameof(typeRegistry));
        this.schemaService = schemaService ?? throw new ArgumentNullException(nameof(schemaService));
        this.serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        this.writeCoordinator = writeCoordinator ?? throw new ArgumentNullException(nameof(writeCoordinator));
    }

    /// <summary>Creates a detached property-grid model with the revision captured at edit start.</summary>
    public Task<ApplicationUpdateDraft> GetDraftAsync(string applicationId)
    {
        return writeCoordinator.ExecuteAsync(applicationId, () =>
        {
            var current = FindApplication(applicationId);
            var typeKey = GetTypeKey(current);
            return Task.FromResult(new ApplicationUpdateDraft(Clone(current), ComputeRevision(current, typeKey)));
        });
    }

    /// <summary>Reads the current committed revision for an inline rename operation.</summary>
    public Task<string> GetRevisionAsync(string applicationId)
    {
        return writeCoordinator.ExecuteAsync(applicationId, () =>
        {
            var current = FindApplication(applicationId);
            return Task.FromResult(ComputeRevision(current, GetTypeKey(current)));
        });
    }

    /// <summary>Validates and saves a detached property-grid draft against its captured revision.</summary>
    public Task<ApplicationUpdateResult> SaveDraftAsync(string applicationId, string expectedRevision, ApplicationDescription draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!string.Equals(applicationId, draft.ApplicationId, StringComparison.Ordinal))
            throw new ApplicationUpdateException("InvalidApplicationDraft", applicationId,
                "The draft application ID does not match the requested application.");

        var typeKey = GetTypeKey(draft);
        JsonElement settings;
        try
        {
            settings = schemaService.GetApplicationSettingsValues(typeKey, draft.ApplicationDetails);
        }
        catch (Exception exception)
        {
            throw new ApplicationUpdateException("InvalidApplicationDraft", applicationId,
                $"Could not read editable settings from the application draft '{applicationId}'.", exception);
        }

        return UpdateAsync(applicationId, expectedRevision, draft.ApplicationName, settings);
    }

    /// <summary>Applies a patch to the current saved copy and persists it only if the expected revision is current.</summary>
    public async Task<ApplicationUpdateResult> UpdateAsync(string applicationId, string expectedRevision,
        string? applicationName = null, JsonElement? settingsPatch = null)
    {
        if (string.IsNullOrWhiteSpace(applicationId))
            throw new ApplicationUpdateException("UnknownApplication", applicationId ?? string.Empty, "Application ID is required.");
        if (string.IsNullOrWhiteSpace(expectedRevision))
            throw new ApplicationUpdateException("InvalidApplicationRevision", applicationId, "Expected application revision is required.");
        if (applicationName != null && string.IsNullOrWhiteSpace(applicationName))
            throw new ApplicationUpdateException("InvalidApplicationName", applicationId, "Application name must not be empty or whitespace.");

        return await writeCoordinator.ExecuteAsync(applicationId, async () =>
        {
            var current = FindApplication(applicationId);
            var typeKey = GetTypeKey(current);
            var currentRevision = ComputeRevision(current, typeKey);
            if (!string.Equals(expectedRevision, currentRevision, StringComparison.Ordinal))
                throw new ApplicationUpdateException("ApplicationRevisionConflict", applicationId,
                    $"Application '{applicationId}' changed after this edit began. Read it again and retry with revision '{currentRevision}'.");

            var updated = Clone(current);
            try
            {
                updated.ApplicationDetails = schemaService.ApplyApplicationSettingsPatch(typeKey,
                    updated.ApplicationDetails, applicationName, settingsPatch);
            }
            catch (ApplicationValueConversionException exception)
            {
                throw new ApplicationUpdateException("InvalidApplicationPatch", applicationId, exception.Message, exception);
            }

            // Prepare response projection and revision before writing so a post-save projection failure cannot hide success.
            JsonElement settings;
            string revision;
            try
            {
                settings = schemaService.GetApplicationSettingsValues(typeKey, updated.ApplicationDetails);
                revision = ComputeRevision(updated, typeKey, settings);
            }
            catch (Exception exception)
            {
                throw new ApplicationUpdateException("ApplicationUpdateFailed", applicationId,
                    $"Could not prepare the updated application result for '{applicationId}'.", exception);
            }

            try
            {
                await dataManager.UpdateApplicationAsync(updated).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                throw new ApplicationUpdateException("ApplicationPersistenceFailed", applicationId,
                    $"Could not persist changes to application '{applicationId}'. Check its saved state before retrying.", exception);
            }

            return new ApplicationUpdateResult(applicationId, updated.ApplicationName, revision, settings, updated);
        }).ConfigureAwait(false);
    }

    /// <summary>Creates the canonical revision used by both query and update operations.</summary>
    internal static string ComputeRevision(ApplicationDescription application, string typeKey, JsonElement settings)
    {
        var revisionData = new
        {
            application.ApplicationId,
            application.ApplicationType,
            TypeKey = typeKey,
            application.ApplicationName,
            application.IsDeleted,
            application.SupportedPlatforms,
            Settings = settings,
            Screens = application.Screens.Select(screen => new
            {
                screen.ScreenId,
                screen.ScreenName,
                Controls = screen.AvailableControls.ToArray(),
                Prefabs = screen.AvailablePrefabs.ToArray()
            }).ToArray()
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(revisionData);
        return "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private ApplicationDescription FindApplication(string applicationId)
    {
        var application = dataManager.GetAllApplications().FirstOrDefault(candidate => !candidate.IsDeleted
            && string.Equals(candidate.ApplicationId, applicationId, StringComparison.Ordinal));
        return application ?? throw new ApplicationUpdateException("UnknownApplication", applicationId,
            $"Application '{applicationId}' was not found.");
    }

    private string GetTypeKey(ApplicationDescription application)
    {
        var runtimeType = application.ApplicationDetails?.GetType();
        var typeKey = runtimeType == null ? null : ApplicationTypeRegistry.GetTypeKey(runtimeType);
        if (typeKey == null || !typeRegistry.TryResolve(typeKey, out var registered)
            || registered.ApplicationType != runtimeType)
            throw new ApplicationUpdateException("UnsupportedApplicationType", application.ApplicationId,
                $"Application type '{runtimeType?.FullName ?? application.ApplicationType}' is not installed.");
        return typeKey;
    }

    private ApplicationDescription Clone(ApplicationDescription application)
    {
        try
        {
            var content = serializer.Serialize(application);
            return serializer.DeserializeContent<ApplicationDescription>(content);
        }
        catch (Exception exception)
        {
            throw new ApplicationUpdateException("ApplicationUpdateFailed", application.ApplicationId,
                $"Could not create a detached copy of application '{application.ApplicationId}'.", exception);
        }
    }

    private string ComputeRevision(ApplicationDescription application, string typeKey) =>
        ComputeRevision(application, typeKey, schemaService.GetApplicationSettingsValues(typeKey, application.ApplicationDetails));
}
