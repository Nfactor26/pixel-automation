#nullable enable
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Persistence.Services.Client;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Automation.Applications;

/// <summary>Coordinates control registration, image persistence, membership validation and recovery.</summary>
public sealed class ApplicationControlRegistrationService : IApplicationControlRegistrationService
{
    private readonly IApplicationDataManager dataManager;
    private readonly IApplicationWriteCoordinator writeCoordinator;

    public ApplicationControlRegistrationService(IApplicationDataManager dataManager,
        IApplicationWriteCoordinator writeCoordinator)
    {
        this.dataManager = dataManager ?? throw new ArgumentNullException(nameof(dataManager));
        this.writeCoordinator = writeCoordinator ?? throw new ArgumentNullException(nameof(writeCoordinator));
    }

    /// <inheritdoc/>
    public Task<ApplicationControlRegistrationResult> RegisterAsync(string applicationId, string screenId,
        ControlDescription control, Stream? preparedImage = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(screenId);
        ArgumentNullException.ThrowIfNull(control);

        if (control.ControlDetails == null)
            throw new ArgumentException("A native control identity is required.", nameof(control));
        if (string.IsNullOrWhiteSpace(control.ControlName))
            throw new ArgumentException("Control name is required.", nameof(control));

        control.ControlId = string.IsNullOrWhiteSpace(control.ControlId) ? Guid.NewGuid().ToString() : control.ControlId;
        control.ApplicationId = applicationId;
        control.Version ??= new Version(1, 0);
        SetIdentityOwnership(control.ControlDetails, applicationId);

        return writeCoordinator.ExecuteAsync(applicationId, async () =>
        {
            var application = await dataManager.GetApplicationForReconciliationAsync(applicationId).ConfigureAwait(false);
            if (application == null || application.IsDeleted)
                throw new ApplicationControlRegistrationException("UnknownApplication", applicationId, control.ControlId,
                    screenId, control.Version.ToString(), "ConfirmedAbsent",
                    $"Application '{applicationId}' was not found.");

            var screen = application.Screens.SingleOrDefault(item => item.ScreenId == screenId);
            if (screen == null)
                throw new ApplicationControlRegistrationException("UnknownScreen", applicationId, control.ControlId,
                    screenId, control.Version.ToString(), "ConfirmedAbsent",
                    $"Screen '{screenId}' does not belong to application '{applicationId}'.");

            var otherOwners = application.Screens.Where(item => item.ScreenId != screenId &&
                item.AvailableControls.Contains(control.ControlId)).Select(item => item.ScreenId).ToArray();
            if (otherOwners.Length > 0)
                throw new ApplicationControlRegistrationException("ControlOwnershipConflict", applicationId,
                    control.ControlId, screenId, control.Version.ToString(), "Unknown",
                    $"Control '{control.ControlId}' is already registered on other screen(s): {string.Join(", ", otherOwners)}.");

            if (preparedImage != null)
            {
                try
                {
                    control.ControlImage = await dataManager.AddOrUpdateControlImageAsync(control, preparedImage).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    throw new ApplicationControlRegistrationException("ControlImagePersistenceFailed", applicationId,
                        control.ControlId, screenId, control.Version.ToString(), "Unknown",
                        $"Could not persist the prepared image for control '{control.ControlId}'. The control registration was not attempted.",
                        exception);
                }

                if (control.ControlDetails is IImageControlIdentity imageIdentity)
                {
                    var pendingImage = imageIdentity.GetImages().LastOrDefault(image => string.IsNullOrWhiteSpace(image.ControlImage));
                    if (pendingImage != null)
                        pendingImage.ControlImage = control.ControlImage;
                }
            }

            try
            {
                await dataManager.AddControlToScreenAsync(control, screenId).ConfigureAwait(false);
                return await CreateVerifiedResultAsync(applicationId, screenId, control.ControlId, control.Version,
                    "ConfirmedSaved", null).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                ApplicationControlRegistrationReconciliation reconciliation;
                try
                {
                    reconciliation = await dataManager.ReconcileControlRegistrationAsync(application, control, screenId)
                        .ConfigureAwait(false);
                }
                catch (Exception reconciliationException)
                {
                    reconciliation = new ApplicationControlRegistrationReconciliation(
                        ApplicationControlRegistrationOutcome.Unknown, false,
                        $"Registration reconciliation failed: {reconciliationException.Message}");
                }

                if (reconciliation.Outcome == ApplicationControlRegistrationOutcome.ConfirmedSaved)
                    return await CreateVerifiedResultAsync(applicationId, screenId, control.ControlId, control.Version,
                        reconciliation.Outcome.ToString(), reconciliation.Warning).ConfigureAwait(false);

                throw new ApplicationControlRegistrationException("ControlPersistenceFailed", applicationId,
                    control.ControlId, screenId, control.Version.ToString(), reconciliation.Outcome.ToString(),
                    $"Could not confirm control '{control.ControlId}' version '{control.Version}' on screen '{screenId}' for application '{applicationId}'. Outcome: {reconciliation.Outcome}. {reconciliation.Warning ?? "Read the application and control by ID before retrying."}", exception);
            }
        });
    }

    private async Task<ApplicationControlRegistrationResult> CreateVerifiedResultAsync(string applicationId,
        string screenId, string controlId, Version version, string persistenceOutcome, string? warning)
    {
        try
        {
            var savedApplication = await dataManager.GetApplicationForReconciliationAsync(applicationId).ConfigureAwait(false);
            var savedScreen = savedApplication?.Screens.SingleOrDefault(screen => screen.ScreenId == screenId);
            if (savedScreen == null || !savedScreen.AvailableControls.Contains(controlId))
                return CreateUnverifiedResult("The saved application does not contain the expected screen membership.");

            // Read the requested revision explicitly; directory-name ordering is not numeric version ordering.
            var savedControl = dataManager.GetAllVersionsOfControl(applicationId, controlId)
                .SingleOrDefault(saved => !saved.IsDeleted && saved.ControlId == controlId && saved.Version.Equals(version));
            if (savedControl == null)
                return CreateUnverifiedResult("The saved control revision could not be read from the local repository.");

            return new ApplicationControlRegistrationResult(applicationId, controlId, screenId, version,
                persistenceOutcome, warning, savedControl);
        }
        catch (Exception exception)
        {
            return CreateUnverifiedResult($"The saved control could not be verified in the local repository: {exception.Message}");
        }

        ApplicationControlRegistrationResult CreateUnverifiedResult(string verificationWarning)
        {
            var combinedWarning = string.IsNullOrWhiteSpace(warning)
                ? verificationWarning
                : $"{warning} {verificationWarning}";
            return new ApplicationControlRegistrationResult(applicationId, controlId, screenId, version,
                persistenceOutcome, combinedWarning);
        }
    }

    private static void SetIdentityOwnership(IControlIdentity identity, string applicationId)
    {
        var visited = new HashSet<IControlIdentity>(ReferenceEqualityComparer.Instance);
        for (var current = identity; current != null; current = current.Next)
        {
            if (!visited.Add(current))
                throw new ArgumentException("Control identity chain contains a cycle.", nameof(identity));
            current.ApplicationId = applicationId;
        }
    }
}
