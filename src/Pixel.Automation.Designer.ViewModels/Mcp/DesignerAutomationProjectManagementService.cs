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
    private readonly IAutomationProjectFixtureService fixtureService;
    private readonly IAutomationProjectTestCaseService? testCaseService;
    private readonly IAutomationProjectDataModelService? dataModelService;
    private readonly IAutomationProjectDataSourceService? dataSourceService;
    private readonly IAutomationProjectPublishService? publishService;

    public DesignerAutomationProjectManagementService(IAutomationProjectCatalog catalog,
        IAutomationProjectSessionLookup sessionLookup, IAutomationProjectCreationService creationService,
        IHome home, IPlatformProvider platformProvider, IAutomationProjectWriteCoordinator writeCoordinator,
        IAutomationProjectReferenceService referenceService, IAutomationProjectFixtureService fixtureService,
        IAutomationProjectTestCaseService? testCaseService = null,
        IAutomationProjectDataModelService? dataModelService = null,
        IAutomationProjectDataSourceService? dataSourceService = null,
        IAutomationProjectPublishService? publishService = null)
    {
        this.catalog = catalog;
        this.sessionLookup = sessionLookup;
        this.creationService = creationService;
        this.home = home;
        this.platformProvider = platformProvider;
        this.writeCoordinator = writeCoordinator;
        this.referenceService = referenceService;
        this.fixtureService = fixtureService;
        this.testCaseService = testCaseService;
        this.dataModelService = dataModelService;
        this.dataSourceService = dataSourceService;
        this.publishService = publishService;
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

    public async Task<AutomationProjectPublishResult> PublishProjectAsync(string projectId, Version version,
        string expectedRevision, CancellationToken cancellationToken = default)
    {
        async Task ValidateTargetEditorAsync()
        {
            AutomationProjectManagementException? conflict = null;
            await platformProvider.OnUIThreadAsync(async () =>
            {
                var editor = sessionLookup.Find(projectId, version);
                if (editor != null && (editor.HasUnsavedChanges || await editor.HasUnsavedDataModelChangesAsync()))
                    conflict = new AutomationProjectManagementException(AutomationProjectManagementErrorCode.DirtyPublishConflict,
                        "The target project version has unsaved process, test, or data-model edits. Save them before publishing.", projectId);
            });
            if (conflict != null) throw conflict;
        }

        var result = await (publishService ?? throw new InvalidOperationException("Project publish service is unavailable."))
            .PublishAsync(projectId, version, expectedRevision, cancellationToken, ValidateTargetEditorAsync)
            .ConfigureAwait(false);

        string? warning = result.Warning;
        try
        {
            await platformProvider.OnUIThreadAsync(async () =>
            {
                var editor = sessionLookup.Find(projectId, version);
                if (editor == null) return;
                if (editor.HasUnsavedChanges || await editor.HasUnsavedDataModelChangesAsync())
                {
                    warning = JoinWarnings(warning,
                        "Publishing committed, but the exact open editor acquired new unsaved edits during publication. Its view was left intact; close or reload this version to see the published model.");
                    return;
                }
                await editor.ReloadFromPersistedStateAsync();
            });
        }
        catch (Exception exception)
        {
            warning = JoinWarnings(warning, $"Publishing committed, but Designer could not refresh the open version: {exception.Message}");
            logger.Warning(exception, "Published {ProjectId} version {ProjectVersion}; exact editor refresh failed", projectId, version);
        }
        return result with { Warning = warning };
    }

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

    public Task<AutomationProjectFixtureList> ListTestFixturesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default) => fixtureService.ListFixturesAsync(projectId, version, cancellationToken);

    public Task<AutomationProjectFixtureDetail> GetTestFixtureAsync(string projectId, Version version, string fixtureId,
        CancellationToken cancellationToken = default) => fixtureService.GetFixtureAsync(projectId, version, fixtureId,
            cancellationToken);

    public async Task<AutomationProjectFixtureDetail> CreateTestFixtureAsync(string projectId, Version version,
        string expectedRevision, AutomationProjectFixtureCreateRequest request, CancellationToken cancellationToken = default)
    {
        Func<Task>? validateBeforeWrite = request.RecoveryFixtureId == null
            ? null
            : () => EnsureFixtureCanChangeAsync(projectId, version, request.RecoveryFixtureId!);
        var created = await fixtureService.CreateFixtureAsync(projectId, version, expectedRevision, request,
            cancellationToken, validateBeforeWrite)
            .ConfigureAwait(false);
        var warning = await RefreshFixtureInEditorAsync(projectId, version, ToTestFixture(created), deleted: false)
            .ConfigureAwait(false);
        return created with { Warning = CombineWarnings(created.Warning, warning) };
    }

    public async Task<AutomationProjectFixtureDetail> UpdateTestFixtureAsync(string projectId, Version version,
        string expectedRevision, string fixtureId, AutomationProjectFixtureUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        var updated = await fixtureService.UpdateFixtureAsync(projectId, version, expectedRevision, fixtureId, request,
            cancellationToken, () => EnsureFixtureCanChangeAsync(projectId, version, fixtureId)).ConfigureAwait(false);
        var warning = await RefreshFixtureInEditorAsync(projectId, version, ToTestFixture(updated), deleted: false)
            .ConfigureAwait(false);
        return updated with { Warning = CombineWarnings(updated.Warning, warning) };
    }

    public async Task<AutomationProjectVersionDetail> DeleteTestFixtureAsync(string projectId, Version version,
        string expectedRevision, string fixtureId, bool confirmDeleteOwnedTests,
        CancellationToken cancellationToken = default)
    {
        var deleted = await fixtureService.DeleteFixtureAsync(projectId, version, expectedRevision, fixtureId,
            confirmDeleteOwnedTests, cancellationToken,
            () => EnsureFixtureCanChangeAsync(projectId, version, fixtureId)).ConfigureAwait(false);
        var warning = await RefreshFixtureInEditorAsync(projectId, version,
            new Pixel.Automation.Core.TestData.TestFixture { FixtureId = fixtureId }, deleted: true).ConfigureAwait(false);
        return deleted with { Warning = CombineWarnings(deleted.Warning, warning) };
    }

    public Task<AutomationProjectTestCaseList> ListTestCasesAsync(string projectId, Version version, string fixtureId,
        CancellationToken cancellationToken = default) => (testCaseService ?? throw new InvalidOperationException("Test case service is unavailable.")).ListCasesAsync(projectId, version, fixtureId, cancellationToken);

    public Task<AutomationProjectTestCaseDetail> GetTestCaseAsync(string projectId, Version version, string fixtureId,
        string testCaseId, CancellationToken cancellationToken = default) => (testCaseService ?? throw new InvalidOperationException("Test case service is unavailable.")).GetCaseAsync(projectId, version,
            fixtureId, testCaseId, cancellationToken);

    public async Task<AutomationProjectTestCaseDetail> CreateTestCaseAsync(string projectId, Version version,
        string fixtureId, string expectedRevision, AutomationProjectTestCaseCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        var created = await (testCaseService ?? throw new InvalidOperationException("Test case service is unavailable.")).CreateCaseAsync(projectId, version, fixtureId, expectedRevision, request,
            cancellationToken, () => EnsureFixtureCanChangeAsync(projectId, version, fixtureId)).ConfigureAwait(false);
        var warning = await RefreshFixtureAfterCaseWriteAsync(projectId, version, fixtureId).ConfigureAwait(false);
        return created with { Warning = CombineWarnings(created.Warning, warning) };
    }

    public async Task<AutomationProjectTestCaseDetail> UpdateTestCaseAsync(string projectId, Version version,
        string fixtureId, string testCaseId, string expectedRevision, AutomationProjectTestCaseUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        var updated = await (testCaseService ?? throw new InvalidOperationException("Test case service is unavailable.")).UpdateCaseAsync(projectId, version, fixtureId, testCaseId, expectedRevision,
            request, cancellationToken, () => EnsureFixtureCanChangeAsync(projectId, version, fixtureId)).ConfigureAwait(false);
        var warning = await RefreshFixtureAfterCaseWriteAsync(projectId, version, fixtureId).ConfigureAwait(false);
        return updated with { Warning = CombineWarnings(updated.Warning, warning) };
    }

    public async Task<AutomationProjectTestCaseDetail> AssignTestCaseDataSourceAsync(string projectId, Version version,
        string fixtureId, string testCaseId, string dataSourceId, string expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var cases = testCaseService ?? throw new InvalidOperationException("Test case service is unavailable.");
        var assigned = await cases.AssignDataSourceAsync(projectId, version, fixtureId, testCaseId,
            expectedRevision, dataSourceId, cancellationToken,
            () => EnsureTestCaseCanChangeAsync(projectId, version, fixtureId, testCaseId)).ConfigureAwait(false);
        var warning = await RefreshFixtureAfterCaseWriteAsync(projectId, version, fixtureId).ConfigureAwait(false);
        return assigned with { Warning = CombineWarnings(assigned.Warning, warning) };
    }

    public async Task<AutomationProjectVersionDetail> DeleteTestCaseAsync(string projectId, Version version,
        string fixtureId, string testCaseId, string expectedRevision, string? recoveryCaseId = null,
        CancellationToken cancellationToken = default)
    {
        var deleted = await (testCaseService ?? throw new InvalidOperationException("Test case service is unavailable.")).DeleteCaseAsync(projectId, version, fixtureId, testCaseId, expectedRevision,
            recoveryCaseId, cancellationToken, () => EnsureFixtureCanChangeAsync(projectId, version, fixtureId)).ConfigureAwait(false);
        var warning = await RefreshFixtureAfterCaseWriteAsync(projectId, version, fixtureId).ConfigureAwait(false);
        return deleted with { Warning = CombineWarnings(deleted.Warning, warning) };
    }

    public Task<AutomationProjectDataModelFileList> ListDataModelFilesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default) => RequireDataModelService().ListFilesAsync(projectId, version, cancellationToken);

    public Task<AutomationProjectDataModelFileResult> GetDataModelFileAsync(string projectId, Version version,
        string fileName, CancellationToken cancellationToken = default) =>
        RequireDataModelService().GetFileAsync(projectId, version, fileName, cancellationToken);

    public async Task<AutomationProjectDataModelWriteResult> AddDataModelFilesAsync(string projectId, Version version,
        string expectedRevision, IReadOnlyList<AutomationProjectDataModelFile> files, bool allowBreakingChanges = false,
        CancellationToken cancellationToken = default)
    {
        var result = await RequireDataModelService().AddFilesAsync(projectId, version, expectedRevision, files,
            allowBreakingChanges, cancellationToken, () => EnsureDataModelCanChangeAsync(projectId, version))
            .ConfigureAwait(false);
        var warning = await RefreshDataModelAfterWriteAsync(projectId, version).ConfigureAwait(false);
        return result with { Warning = CombineWarnings(result.Warning, warning) };
    }

    public async Task<AutomationProjectDataModelWriteResult> UpdateDataModelFilesAsync(string projectId, Version version,
        string expectedRevision, IReadOnlyList<AutomationProjectDataModelFile> files, bool allowBreakingChanges = false,
        CancellationToken cancellationToken = default)
    {
        var result = await RequireDataModelService().UpdateFilesAsync(projectId, version, expectedRevision, files,
            allowBreakingChanges, cancellationToken, () => EnsureDataModelCanChangeAsync(projectId, version))
            .ConfigureAwait(false);
        var warning = await RefreshDataModelAfterWriteAsync(projectId, version).ConfigureAwait(false);
        return result with { Warning = CombineWarnings(result.Warning, warning) };
    }

    public async Task<AutomationProjectDataModelWriteResult> ReconcileDataModelFilesAsync(string projectId, Version version,
        string recoveryId, CancellationToken cancellationToken = default)
    {
        var result = await RequireDataModelService().ReconcilePendingWriteAsync(projectId, version, recoveryId,
            cancellationToken, () => EnsureDataModelCanChangeAsync(projectId, version)).ConfigureAwait(false);
        var warning = await RefreshDataModelAfterWriteAsync(projectId, version).ConfigureAwait(false);
        return result with { Warning = CombineWarnings(result.Warning, warning) };
    }

    public Task<AutomationProjectDataSourceList> ListDataSourcesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default) => RequireDataSourceService().ListDataSourcesAsync(projectId, version, cancellationToken);

    public async Task<AutomationProjectDataSourceDetail> EnsureEmptyDataSourceAsync(string projectId, Version version,
        CancellationToken cancellationToken = default)
    {
        var result = await RequireDataSourceService().EnsureEmptyDataSourceAsync(projectId, version, cancellationToken)
            .ConfigureAwait(false);
        var warning = await RefreshDataSourcesAfterWriteAsync(projectId, version, result.DataSourceId, cancellationToken)
            .ConfigureAwait(false);
        return result with { Warning = CombineWarnings(result.Warning, warning) };
    }

    public Task<AutomationProjectDataSourceDetail> GetDataSourceAsync(string projectId, Version version,
        string dataSourceId, CancellationToken cancellationToken = default) =>
        RequireDataSourceService().GetDataSourceAsync(projectId, version, dataSourceId, cancellationToken);

    public async Task<AutomationProjectDataSourceDetail> CreateDataSourceAsync(string projectId, Version version,
        string expectedRevision, AutomationProjectDataSourceCreateRequest request, CancellationToken cancellationToken = default)
    {
        var result = await RequireDataSourceService().CreateDataSourceAsync(projectId, version, expectedRevision, request,
            cancellationToken).ConfigureAwait(false);
        var warning = await RefreshDataSourcesAfterWriteAsync(projectId, version, result.DataSourceId, cancellationToken).ConfigureAwait(false);
        return result with { Warning = CombineWarnings(result.Warning, warning) };
    }

    public async Task<AutomationProjectDataSourceDetail> UpdateDataSourceAsync(string projectId, Version version,
        string dataSourceId, string expectedRevision, AutomationProjectDataSourceUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        await EnsureDataSourceCanChangeAsync(projectId, version, dataSourceId).ConfigureAwait(false);
        var result = await RequireDataSourceService().UpdateDataSourceAsync(projectId, version, dataSourceId,
            expectedRevision, request, cancellationToken).ConfigureAwait(false);
        var warning = await RefreshDataSourcesAfterWriteAsync(projectId, version, dataSourceId, cancellationToken).ConfigureAwait(false);
        return result with { Warning = CombineWarnings(result.Warning, warning) };
    }

    public async Task<AutomationProjectDataSourceDetail> RenameDataSourceAsync(string projectId, Version version,
        string dataSourceId, string expectedRevision, string name, CancellationToken cancellationToken = default)
    {
        await EnsureDataSourceCanChangeAsync(projectId, version, dataSourceId).ConfigureAwait(false);
        var result = await RequireDataSourceService().RenameDataSourceAsync(projectId, version, dataSourceId,
            expectedRevision, name, cancellationToken).ConfigureAwait(false);
        var warning = await RefreshDataSourcesAfterWriteAsync(projectId, version, dataSourceId, cancellationToken).ConfigureAwait(false);
        return result with { Warning = CombineWarnings(result.Warning, warning) };
    }

    public async Task<AutomationProjectDataSourceDeleteResult> DeleteDataSourceAsync(string projectId, Version version,
        string dataSourceId, string expectedRevision, string? recoverySourceId = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureDataSourceCanChangeAsync(projectId, version, dataSourceId).ConfigureAwait(false);
        var result = await RequireDataSourceService().DeleteDataSourceAsync(projectId, version, dataSourceId,
            expectedRevision, recoverySourceId, cancellationToken).ConfigureAwait(false);
        var warning = await RefreshDataSourcesAfterWriteAsync(projectId, version, dataSourceId, cancellationToken).ConfigureAwait(false);
        return result with { Warning = CombineWarnings(result.Warning, warning) };
    }

    public Task<AutomationProjectDataSourceGroups> ListDataSourceGroupsAsync(string projectId, Version version,
        CancellationToken cancellationToken = default) => RequireDataSourceService().ListGroupsAsync(projectId, version, cancellationToken);

    public Task<AutomationProjectDataSourceGroups> CreateDataSourceGroupAsync(string projectId, Version version,
        string expectedRevision, string groupName, CancellationToken cancellationToken = default) =>
        MutateDataSourceGroupsAsync(projectId, version, () => RequireDataSourceService().CreateGroupAsync(projectId,
            version, expectedRevision, groupName, cancellationToken), cancellationToken);

    public Task<AutomationProjectDataSourceGroups> RenameDataSourceGroupAsync(string projectId, Version version,
        string expectedRevision, string groupName, string newGroupName, CancellationToken cancellationToken = default) =>
        MutateDataSourceGroupsAsync(projectId, version, () => RequireDataSourceService().RenameGroupAsync(projectId,
            version, expectedRevision, groupName, newGroupName, cancellationToken), cancellationToken);

    public async Task<AutomationProjectDataSourceGroups> MoveDataSourceAsync(string projectId, Version version,
        string expectedRevision, string dataSourceId, string targetGroup, CancellationToken cancellationToken = default)
    {
        await EnsureDataSourceCanChangeAsync(projectId, version, dataSourceId).ConfigureAwait(false);
        var result = await RequireDataSourceService().MoveDataSourceAsync(projectId, version, expectedRevision,
            dataSourceId, targetGroup, cancellationToken).ConfigureAwait(false);
        var warning = await RefreshDataSourcesAfterWriteAsync(projectId, version, dataSourceId, cancellationToken).ConfigureAwait(false);
        return warning == null ? result : result with { Warning = warning };
    }

    private IAutomationProjectDataSourceService RequireDataSourceService() => dataSourceService ??
        throw new InvalidOperationException("Data-source service is unavailable.");

    private async Task EnsureDataSourceCanChangeAsync(string projectId, Version version, string dataSourceId)
    {
        AutomationProjectManagementException? conflict = null;
        await platformProvider.OnUIThreadAsync(() =>
        {
            var editor = sessionLookup.Find(projectId, version);
            if (editor != null && (editor.HasUnsavedDataSourceChanges(dataSourceId) || editor.IsDataSourceBeingEdited(dataSourceId)))
                conflict = new AutomationProjectManagementException(AutomationProjectManagementErrorCode.UnsavedDataSourceConflict,
                    $"Data source '{dataSourceId}' is open for editing or has unsaved changes.", projectId, entityId: dataSourceId);
            return Task.CompletedTask;
        });
        if (conflict != null) throw conflict;
    }

    private async Task<string?> RefreshDataSourcesAfterWriteAsync(string projectId, Version version, string dataSourceId,
        CancellationToken cancellationToken)
    {
        try
        {
            var references = await RequireDataSourceService().GetProjectReferencesAsync(projectId, version, cancellationToken).ConfigureAwait(false);
            string? warning = null;
            await platformProvider.OnUIThreadAsync(async () =>
            {
                var editor = sessionLookup.Find(projectId, version);
                if (editor == null) return;
                if (editor.HasUnsavedChanges || editor.HasAnyUnsavedDataSourceChanges)
                {
                    warning = $"The data-source change was committed, but project version '{version}' has pending edits. Designer refresh was deferred; save those edits and reopen or refresh the version.";
                    return;
                }
                await editor.RefreshDataSourcesAfterPersistedWriteAsync(references);
            });
            return warning;
        }
        catch (Exception exception)
        {
            logger.Warning(exception, "Data-source write committed for {ProjectId} version {ProjectVersion} source {DataSourceId}, but Designer refresh failed",
                projectId, version, dataSourceId);
            return $"The data-source change was committed, but Designer refresh failed: {exception.Message}";
        }
    }

    private async Task<AutomationProjectDataSourceGroups> MutateDataSourceGroupsAsync(string projectId, Version version,
        Func<Task<AutomationProjectDataSourceGroups>> mutation, CancellationToken cancellationToken)
    {
        var result = await mutation().ConfigureAwait(false);
        try
        {
            var references = await RequireDataSourceService().GetProjectReferencesAsync(projectId, version, cancellationToken).ConfigureAwait(false);
            string? warning = null;
            await platformProvider.OnUIThreadAsync(async () =>
            {
                var editor = sessionLookup.Find(projectId, version);
                if (editor == null) return;
                if (editor.HasUnsavedChanges || editor.HasAnyUnsavedDataSourceChanges)
                {
                    warning = "The group change was committed, but Designer refresh was deferred because the exact open version has pending edits.";
                    return;
                }
                await editor.RefreshDataSourcesAfterPersistedWriteAsync(references);
            });
            return warning == null ? result : result with { Warning = warning };
        }
        catch (Exception exception)
        {
            return result with { Warning = $"The group change was committed, but Designer refresh failed: {exception.Message}" };
        }
    }

    private IAutomationProjectDataModelService RequireDataModelService() => dataModelService ??
        throw new InvalidOperationException("Data-model service is unavailable.");

    private static string? JoinWarnings(string? first, string second) =>
        string.IsNullOrWhiteSpace(first) ? second : first + " " + second;

    private async Task EnsureDataModelCanChangeAsync(string projectId, Version version)
    {
        AutomationProjectManagementException? conflict = null;
        await platformProvider.OnUIThreadAsync(async () =>
        {
            var editor = sessionLookup.Find(projectId, version);
            if (editor != null && (editor.HasUnsavedChanges || await editor.HasUnsavedDataModelChangesAsync()))
                conflict = new AutomationProjectManagementException(
                    AutomationProjectManagementErrorCode.DirtyDataModelBuffer,
                    "The target project has unsaved process, test, or data-model buffer changes.", projectId);
        });
        if (conflict != null) throw conflict;
    }

    private async Task<string?> RefreshDataModelAfterWriteAsync(string projectId, Version version)
    {
        string? warning = null;
        try
        {
            await platformProvider.OnUIThreadAsync(async () =>
            {
                var editor = sessionLookup.Find(projectId, version);
                if (editor == null) return;
                if (editor.HasUnsavedChanges || await editor.HasUnsavedDataModelChangesAsync())
                {
                    warning = "Data-model files were committed, but the open Designer version acquired unsaved edits before refresh. Refresh was deferred; close or reload that version before relying on its in-memory model.";
                    return;
                }
                warning = await editor.RefreshDataModelAfterPersistedWriteAsync();
            });
        }
        catch (Exception exception)
        {
            warning = $"Data-model files were committed, but Designer could not refresh the open version: {exception.Message}";
            logger.Warning(exception, "Data-model write committed for {ProjectId} version {ProjectVersion}, but Designer refresh failed", projectId, version);
        }
        return warning;
    }

    private async Task<string?> RefreshFixtureAfterCaseWriteAsync(string projectId, Version version, string fixtureId)
    {
        try
        {
            var detail = await fixtureService.GetFixtureAsync(projectId, version, fixtureId).ConfigureAwait(false);
            var fixture = ToTestFixture(detail);
            var cases = await (testCaseService ?? throw new InvalidOperationException("Test case service is unavailable."))
                .ListCaseModelsAsync(projectId, version, fixtureId).ConfigureAwait(false);
            var references = await fixtureService.GetFixtureReferencesAsync(projectId, version).ConfigureAwait(false);
            string? warning = null;
            await platformProvider.OnUIThreadAsync(async () =>
            {
                var editor = sessionLookup.Find(projectId, version);
                if (editor == null) return;
                if (editor.HasUnsavedFixtureChanges(fixtureId) || editor.IsFixtureBeingEdited(fixtureId))
                {
                    warning = $"Case changes for fixture '{fixtureId}' were committed, but its open Designer view has an active or unsaved edit. Refresh was deferred.";
                    logger.Warning("Test case change committed for {ProjectId} version {ProjectVersion} fixture {FixtureId}, but refresh was deferred due to an edit.", projectId, version, fixtureId);
                    return;
                }
                await editor.ApplyPersistedTestCaseChangesAsync(fixture, cases, references);
            });
            return warning;
        }
        catch (Exception exception)
        {
            logger.Warning(exception, "Test case change committed for fixture {FixtureId} in {ProjectId} version {ProjectVersion}; fixture readback failed.", fixtureId, projectId, version);
            return $"The case change was committed, but the fixture could not be read back for Designer refresh: {exception.Message}";
        }
    }

    private async Task EnsureFixtureCanChangeAsync(string projectId, Version version, string fixtureId)
    {
        await platformProvider.OnUIThreadAsync(async () =>
        {
            var editor = sessionLookup.Find(projectId, version);
            if (editor != null && (editor.HasUnsavedFixtureChanges(fixtureId) || editor.IsFixtureBeingEdited(fixtureId)))
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.UnsavedFixtureConflict,
                    $"Fixture '{fixtureId}' or one of its cases is open for editing or has unsaved edits.", projectId, entityId: fixtureId);
            await Task.CompletedTask;
        });
    }

    private async Task EnsureTestCaseCanChangeAsync(string projectId, Version version, string fixtureId, string testCaseId)
    {
        AutomationProjectManagementException? conflict = null;
        await platformProvider.OnUIThreadAsync(() =>
        {
            var editor = sessionLookup.Find(projectId, version);
            if (editor != null && (editor.HasUnsavedTestCaseChanges(fixtureId, testCaseId) ||
                editor.IsTestCaseBeingEdited(fixtureId, testCaseId)))
                conflict = new AutomationProjectManagementException(AutomationProjectManagementErrorCode.UnsavedTestCaseConflict,
                    $"Test case '{testCaseId}' in fixture '{fixtureId}' is open for editing or has unsaved edits.",
                    projectId, entityId: testCaseId);
            return Task.CompletedTask;
        });
        if (conflict != null) throw conflict;
    }

    private async Task<string?> RefreshFixtureInEditorAsync(string projectId, Version version,
        Pixel.Automation.Core.TestData.TestFixture fixture, bool deleted)
    {
        string? warning = null;
        try
        {
            var references = await fixtureService.GetFixtureReferencesAsync(projectId, version).ConfigureAwait(false);
            await platformProvider.OnUIThreadAsync(async () =>
            {
                var editor = sessionLookup.Find(projectId, version);
                if (editor != null)
                {
                    try
                    {
                        if (editor.HasUnsavedFixtureChanges(fixture.FixtureId) || editor.IsFixtureBeingEdited(fixture.FixtureId))
                        {
                            warning = $"Fixture '{fixture.FixtureId}' was committed, but its open editor now has an active or unsaved edit. The Designer refresh was deferred; read the fixture through MCP and reopen or reconcile the editor manually.";
                            logger.Warning("Fixture {FixtureId} was committed for {ProjectId} version {ProjectVersion}, but its explorer refresh was deferred because the target changed during persistence.",
                                fixture.FixtureId, projectId, version);
                            return;
                        }
                        await editor.ApplyPersistedFixtureChangeAsync(fixture, deleted, references);
                    }
                    catch (Exception exception)
                    {
                        warning = $"Fixture '{fixture.FixtureId}' was saved, but the open Designer explorer could not refresh: {exception.Message}";
                        logger.Warning(exception, "Fixture {FixtureId} was committed for {ProjectId} version {ProjectVersion}, but its explorer refresh failed.",
                            fixture.FixtureId, projectId, version);
                    }
                }
            });
        }
        catch (Exception exception)
        {
            warning = $"Fixture '{fixture.FixtureId}' was saved, but Designer could not refresh the exact open project version: {exception.Message}";
            logger.Warning(exception, "Fixture {FixtureId} was committed for {ProjectId} version {ProjectVersion}, but UI dispatch failed.",
                fixture.FixtureId, projectId, version);
        }
        return warning;
    }

    private static Pixel.Automation.Core.TestData.TestFixture ToTestFixture(AutomationProjectFixtureDetail detail)
    {
        var fixture = new Pixel.Automation.Core.TestData.TestFixture
        {
            FixtureId = detail.FixtureId,
            DisplayName = detail.DisplayName,
            Category = detail.Category,
            Description = detail.Description,
            Order = detail.Order,
            IsMuted = detail.IsMuted,
            PostDelay = detail.PostDelay,
            DelayFactor = detail.DelayFactor
        };
        fixture.TestCases.AddRange(detail.TestCaseIds);
        foreach (var tag in detail.Tags)
            fixture.Tags.Add(tag.Key, tag.Value);
        return fixture;
    }

    private static string? CombineWarnings(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first)) return second;
        if (string.IsNullOrWhiteSpace(second)) return first;
        return $"{first} {second}";
    }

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
