using Caliburn.Micro;
#nullable enable
using Pixel.Automation.Core;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Designer.ViewModels.Mcp;
using Pixel.Automation.Editor.Core.Interfaces;
using Pixel.Automation.Projects;
using Pixel.Automation.Core.Interfaces;
using Serilog;
using System.Diagnostics;

namespace Pixel.Automation.Designer.ViewModels;

/// <summary>Runs MCP project operations against the exact Designer session without activating another tab.</summary>
public sealed class DesignerAutomationProjectManagementService : IAutomationProjectManagementService
{
    private readonly ILogger logger = Log.ForContext<DesignerAutomationProjectManagementService>();
    private readonly IAutomationProjectCatalog catalog;
    private readonly IAutomationProjectSessionLookup sessionLookup;
    private readonly IAutomationProjectCreationService creationService;
    private readonly IHome home;
    private readonly IPlatformProvider platformProvider;
    private readonly IAutomationProjectWriteCoordinator writeCoordinator;
    private readonly IAutomationProjectReferenceService referenceService;

    public DesignerAutomationProjectManagementService(IAutomationProjectCatalog catalog,
        IAutomationProjectSessionLookup sessionLookup, IAutomationProjectCreationService creationService,
        IHome home, IPlatformProvider platformProvider, IAutomationProjectWriteCoordinator writeCoordinator,
        IAutomationProjectReferenceService referenceService)
    {
        this.catalog = catalog;
        this.sessionLookup = sessionLookup;
        this.creationService = creationService;
        this.home = home;
        this.platformProvider = platformProvider;
        this.writeCoordinator = writeCoordinator;
        this.referenceService = referenceService;
    }

    public async Task<AutomationProjectVersionDetail> CreateProjectAsync(string name,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var project = await creationService.CreateProjectAsync(name, cancellationToken).ConfigureAwait(false);
        await platformProvider.OnUIThreadAsync(() => home.AddCreatedProjectAsync(project));
        return catalog.GetProjectVersion(project.ProjectId, project.LatestActiveVersion.Version);
    }

    public Task<AutomationProjectVersionDetail> SaveProjectAsync(string projectId, Version version,
        string expectedRevision, CancellationToken cancellationToken = default) =>
        RunVersionOperationAsync(nameof(SaveProjectAsync), projectId, version, expectedRevision, async editor =>
        {
            if (editor != null) await editor.SaveProjectAsync();
        }, cancellationToken, () => creationService.RecoverInitialScaffoldAsync(projectId, version, cancellationToken));

    public Task<AutomationProjectVersionDetail> ReloadProjectAsync(string projectId, Version version,
        string expectedRevision, CancellationToken cancellationToken = default) =>
        RunVersionOperationAsync(nameof(ReloadProjectAsync), projectId, version, expectedRevision, async editor =>
        {
            if (editor == null) return;
            if (editor.HasUnsavedChanges)
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.DirtyReloadConflict,
                    "The target project version has unsaved process, fixture, or case edits.", projectId);
            await editor.ReloadFromPersistedStateAsync();
        }, cancellationToken);

    public Task<AutomationProjectReferencesDetail> GetProjectReferencesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default) => referenceService.GetReferencesAsync(projectId, version, cancellationToken);

    public Task<AutomationProjectReferencesDetail> UpdateProjectReferencesAsync(string projectId, Version version,
        string expectedRevision, EditorReferencesUpdate update, CancellationToken cancellationToken = default) =>
        UpdateEditorReferencesAsync(projectId, version, expectedRevision, update, cancellationToken);

    private async Task<AutomationProjectReferencesDetail> UpdateEditorReferencesAsync(string projectId, Version version,
        string expectedRevision, EditorReferencesUpdate update, CancellationToken cancellationToken)
    {
        var updated = await referenceService.UpdateEditorReferencesAsync(projectId, version, expectedRevision, update,
            cancellationToken).ConfigureAwait(false);
        var warning = await RefreshOpenEditorAsync(projectId, version, controlReferencesOnly: false).ConfigureAwait(false);
        return updated with { Warning = warning };
    }

    public Task<IReadOnlyList<AutomationProjectControlReference>> ListControlReferencesAsync(string projectId,
        Version version, CancellationToken cancellationToken = default)
    {
        return referenceService.ListControlReferencesAsync(projectId, version, cancellationToken);
    }

    public Task<AutomationProjectVersionDetail> SetControlReferenceVersionAsync(string projectId, Version version,
        string expectedRevision, string applicationId, string controlId, Version controlVersion,
        CancellationToken cancellationToken = default) =>
        SetControlReferenceVersionCoreAsync(projectId, version, expectedRevision, applicationId, controlId, controlVersion,
            cancellationToken);

    private async Task<AutomationProjectVersionDetail> SetControlReferenceVersionCoreAsync(string projectId, Version version,
        string expectedRevision, string applicationId, string controlId, Version controlVersion,
        CancellationToken cancellationToken)
    {
        var updated = await referenceService.SetControlReferenceVersionAsync(projectId, version, expectedRevision,
            applicationId, controlId, controlVersion, cancellationToken).ConfigureAwait(false);
        var warning = await RefreshOpenEditorAsync(projectId, version, controlReferencesOnly: true).ConfigureAwait(false);
        return updated with { Warning = warning };
    }

    private async Task<string?> RefreshOpenEditorAsync(string projectId, Version version, bool controlReferencesOnly)
    {
        string? warning = null;
        try
        {
            await platformProvider.OnUIThreadAsync(async () =>
            {
                var editor = sessionLookup.Find(projectId, version);
                if (editor == null) return;
                if (!controlReferencesOnly && editor.HasUnsavedChanges)
                {
                    warning = $"References were saved for project '{projectId}' version '{version}', but the open editor has unsaved edits. Close or reload the editor to apply them.";
                    logger.Warning("References committed for project {ProjectId} version {ProjectVersion}; refresh deferred because the open editor has unsaved edits.",
                        projectId, version);
                    return;
                }
                try
                {
                    if (controlReferencesOnly) await editor.ApplyControlReferencesAsync();
                    else if (!await editor.RefreshReferencesAsync())
                    {
                        warning = $"References were saved for project '{projectId}' version '{version}', but the open editor retained its previous workspaces because the candidate references could not be applied safely. Close and reopen the project version to apply them.";
                        logger.Warning("References committed for project {ProjectId} version {ProjectVersion}; workspace refresh was deferred.",
                            projectId, version);
                    }
                }
                catch (Exception exception)
                {
                    warning = $"References were saved for project '{projectId}' version '{version}', but the open editor could not refresh: {exception.Message}";
                    logger.Warning(exception, "References committed for project {ProjectId} version {ProjectVersion}, but the open editor refresh failed.",
                        projectId, version);
                }
            });
        }
        catch (Exception exception)
        {
            warning = $"References were saved for project '{projectId}' version '{version}', but Designer could not dispatch the editor refresh: {exception.Message}";
            logger.Warning(exception, "References committed for project {ProjectId} version {ProjectVersion}, but Designer could not dispatch the editor refresh.",
                projectId, version);
        }
        return warning;
    }

    private async Task<AutomationProjectVersionDetail> RunVersionOperationAsync(string operationName, string projectId, Version version,
        string expectedRevision, Func<IAutomationEditor, Task> operation, CancellationToken cancellationToken,
        Func<Task>? beforeDispatch = null)
    {
        using var activity = Telemetry.DefaultSource?.StartActivity(operationName, ActivityKind.Internal);
        activity?.SetTag("ProjectId", projectId);
        activity?.SetTag("ProjectVersion", version?.ToString());
        try
        {
            if (string.IsNullOrWhiteSpace(projectId))
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.InvalidProjectId,
                    "Project ID must not be empty.", projectId);
            if (version == null)
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.InvalidVersion,
                    "A project version is required.", projectId);
            if (string.IsNullOrWhiteSpace(expectedRevision))
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.RevisionRequired,
                    "Supply the revision returned by get_automation_project or the last successful write.", projectId);

            var result = await writeCoordinator.ExecuteAsync(projectId, version,
                () => RunVersionOperationCoreAsync(projectId, version, expectedRevision, operation, cancellationToken, beforeDispatch),
                cancellationToken).ConfigureAwait(false);
            logger.Debug("{ProjectOperation} completed for automation project {ProjectId}, version {ProjectVersion}",
                operationName, projectId, version);
            return result;
        }
        catch (AutomationProjectManagementException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Code.ToString());
            activity?.SetTag("ProjectErrorCode", exception.Code.ToString());
            if (exception.Code == AutomationProjectManagementErrorCode.PersistenceFailure)
            {
                logger.Error(exception, "{ProjectOperation} failed for automation project {ProjectId}, version {ProjectVersion}",
                    operationName, projectId, version);
            }
            throw;
        }
    }

    private async Task<AutomationProjectVersionDetail> RunVersionOperationCoreAsync(string projectId, Version version,
        string expectedRevision, Func<IAutomationEditor, Task> operation, CancellationToken cancellationToken,
        Func<Task>? beforeDispatch)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AutomationProjectVersionDetail current;
        try { current = catalog.GetProjectVersion(projectId, version); }
        catch (AutomationProjectCatalogException exception)
        {
            throw new AutomationProjectManagementException(exception.Code == AutomationProjectCatalogErrorCode.UnknownProject
                ? AutomationProjectManagementErrorCode.UnknownProject : AutomationProjectManagementErrorCode.UnknownVersion,
                exception.Message, projectId, exception);
        }
        if (!string.Equals(current.Revision, expectedRevision, StringComparison.Ordinal))
            throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.RevisionConflict,
                "The committed project version changed since the supplied revision was read.", projectId);

        try
        {
            if (beforeDispatch != null)
                await beforeDispatch().ConfigureAwait(false);

            await platformProvider.OnUIThreadAsync(async () =>
            {
                // Lookup and invocation share the dispatch so a tab cannot change between resolving and starting the operation.
                var editor = sessionLookup.Find(projectId, version);
                await operation(editor);
            });
        }
        catch (AutomationProjectManagementException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Could not persist project '{projectId}' version '{version}': {exception.Message}", projectId, exception);
        }
        return catalog.GetProjectVersion(projectId, version);
    }
}
