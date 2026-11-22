#nullable enable
using Pixel.Automation.Core.Models;
using Pixel.Persistence.Services.Client;

namespace Pixel.Automation.Applications;

/// <summary>Creates screens against current saved state using the host's configured persistence manager.</summary>
public sealed class ApplicationScreenCreationService : IApplicationScreenCreationService
{
    private readonly IApplicationDataManager dataManager;
    private readonly IApplicationWriteCoordinator writeCoordinator;

    public ApplicationScreenCreationService(IApplicationDataManager dataManager, IApplicationWriteCoordinator writeCoordinator)
    {
        this.dataManager = dataManager ?? throw new ArgumentNullException(nameof(dataManager));
        this.writeCoordinator = writeCoordinator ?? throw new ArgumentNullException(nameof(writeCoordinator));
    }

    /// <summary>Creates a screen only after validating its name against the latest committed application.</summary>
    public Task<ApplicationScreenCreationResult> CreateAsync(string applicationId, string screenName)
    {
        if (string.IsNullOrWhiteSpace(applicationId))
            throw new ApplicationScreenCreationException("UnknownApplication", applicationId ?? string.Empty, "Application ID is required.");

        return writeCoordinator.ExecuteAsync(applicationId, async () =>
        {
            var application = await dataManager.GetApplicationForReconciliationAsync(applicationId).ConfigureAwait(false);
            if (application == null || application.IsDeleted)
                throw new ApplicationScreenCreationException("UnknownApplication", applicationId,
                    $"Application '{applicationId}' was not found.");

            var validationError = ApplicationScreenNamePolicy.Validate(screenName,
                application.Screens.Select(screen => screen.ScreenName));
            if (validationError != null)
                throw new ApplicationScreenCreationException(validationError.Code, applicationId, validationError.Message);

            var screen = new ApplicationScreen(screenName);
            try
            {
                await dataManager.AddApplicationScreen(application, screen).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                ApplicationScreenSaveReconciliation reconciliation;
                try
                {
                    reconciliation = await dataManager.ReconcileApplicationScreenAddAsync(applicationId, screen.ScreenId)
                        .ConfigureAwait(false);
                }
                catch (Exception reconciliationException)
                {
                    reconciliation = new ApplicationScreenSaveReconciliation(ApplicationScreenSaveOutcome.Unknown, false,
                        $"Repository reconciliation failed: {reconciliationException.Message}");
                }

                var persistenceOutcome = reconciliation.Outcome.ToString();
                if (reconciliation.Outcome == ApplicationScreenSaveOutcome.ConfirmedSaved)
                {
                    var warning = reconciliation.Warning ?? "The repository confirmed the screen was saved after a local persistence failure.";
                    return new ApplicationScreenCreationResult(applicationId, screen.ScreenId, screen.ScreenName,
                        persistenceOutcome, warning);
                }

                throw new ApplicationScreenCreationException("ScreenPersistenceFailed", applicationId,
                    $"Could not persist screen '{screenName}' on application '{applicationId}'. Screen '{screen.ScreenId}' save outcome: {persistenceOutcome}. {reconciliation.Warning ?? "Check the saved application before retrying."}",
                    exception, screen.ScreenId, persistenceOutcome);
            }

            return new ApplicationScreenCreationResult(applicationId, screen.ScreenId, screen.ScreenName);
        });
    }

    /// <summary>Renames a screen after checking current saved membership under the same write coordinator as additions.</summary>
    public Task<ApplicationScreenRenameResult> RenameAsync(string applicationId, string screenId, string screenName)
    {
        if (string.IsNullOrWhiteSpace(applicationId))
            throw new ApplicationScreenOperationException("UnknownApplication", applicationId ?? string.Empty, "Application ID is required.");

        return writeCoordinator.ExecuteAsync(applicationId, async () =>
        {
            var application = await dataManager.GetApplicationForReconciliationAsync(applicationId).ConfigureAwait(false);
            if (application == null || application.IsDeleted)
                throw new ApplicationScreenOperationException("UnknownApplication", applicationId,
                    $"Application '{applicationId}' was not found.");

            var screen = application.Screens.SingleOrDefault(saved => saved.ScreenId == screenId);
            if (screen == null)
                throw new ApplicationScreenOperationException("UnknownScreen", applicationId,
                    $"Screen '{screenId}' was not found on application '{applicationId}'.", screenId: screenId);

            // Exclude this screen so case-only renames are valid while other names remain unique.
            var validationError = ApplicationScreenNamePolicy.Validate(screenName,
                application.Screens.Where(saved => saved.ScreenId != screenId).Select(saved => saved.ScreenName));
            if (validationError != null)
                throw new ApplicationScreenOperationException(validationError.Code, applicationId, validationError.Message,
                    screenId: screenId);

            try
            {
                await dataManager.RenameApplicationScreen(application, screen, screenName).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                throw new ApplicationScreenOperationException("ScreenPersistenceFailed", applicationId,
                    $"Could not rename screen '{screenId}' on application '{applicationId}'. The saved state may be unknown.",
                    exception, screenId, "Unknown");
            }

            return new ApplicationScreenRenameResult(applicationId, screenId, screenName);
        });
    }
}
