#nullable enable
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Reference.Manager.Contracts;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using Serilog;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Pixel.Automation.Projects;

public sealed record AutomationProjectDataSourceCreateRequest(string Name, DataSource DataSource,
    string TargetTypeName, string? GroupName = null, string? CsvFileName = null, string? CsvContent = null,
    bool? HasHeader = null, char? Delimiter = null, string? ScriptContent = null, string? RecoverySourceId = null);

public sealed record AutomationProjectDataSourceUpdateRequest(string? TargetTypeName = null, string? CsvFileName = null,
    string? CsvContent = null, bool? HasHeader = null, char? Delimiter = null, string? ScriptContent = null);

public sealed record AutomationProjectDataSourceSummary(string DataSourceId, string Name, string GroupName,
    DataSource DataSource, string TargetTypeName, string ScriptFile, string? CsvFileName, bool HasHeader, char? Delimiter);

public sealed record AutomationProjectDataSourceDetail(string ProjectId, string Version, string Revision,
    string DataSourceId, string Name, string GroupName, DataSource DataSource, string TargetTypeName,
    string ScriptFile, string? ScriptContent, string? CsvFileName, string? CsvContent, bool HasHeader,
    char? Delimiter, bool IsEmptyDataSource, string? Warning = null);

public sealed record AutomationProjectDataSourceList(string ProjectId, string Version, string Revision,
    IReadOnlyList<AutomationProjectDataSourceSummary> Items, string? Warning = null);

public sealed record AutomationProjectDataSourceGroup(string Name,
    IReadOnlyList<AutomationProjectDataSourceSummary> Sources);

public sealed record AutomationProjectDataSourceGroups(string ProjectId, string Version, string Revision,
    IReadOnlyList<AutomationProjectDataSourceGroup> Groups, string? Warning = null);

public sealed record AutomationProjectDataSourceDeleteResult(string ProjectId, string Version, string Revision,
    string DataSourceId, IReadOnlyList<string> AffectedTestCases, string? Warning = null);

/// <summary>Reads and persists coded and CSV project data sources for exact project versions.</summary>
public interface IAutomationProjectDataSourceService
{
    Task<AutomationProjectDataSourceList> ListDataSourcesAsync(string projectId, Version version, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> GetDataSourceAsync(string projectId, Version version, string dataSourceId, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> GetAssignableDataSourceAsync(string projectId, Version version,
        string dataSourceId, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> CreateDataSourceAsync(string projectId, Version version, string expectedRevision, AutomationProjectDataSourceCreateRequest request, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> UpdateDataSourceAsync(string projectId, Version version, string dataSourceId, string expectedRevision, AutomationProjectDataSourceUpdateRequest request, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> RenameDataSourceAsync(string projectId, Version version, string dataSourceId, string expectedRevision, string name, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDeleteResult> DeleteDataSourceAsync(string projectId, Version version, string dataSourceId, string expectedRevision, string? recoverySourceId = null, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> EnsureEmptyDataSourceAsync(string projectId, Version version, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceGroups> ListGroupsAsync(string projectId, Version version, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceGroups> CreateGroupAsync(string projectId, Version version, string expectedRevision, string groupName, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceGroups> RenameGroupAsync(string projectId, Version version, string expectedRevision, string groupName, string newGroupName, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceGroups> MoveDataSourceAsync(string projectId, Version version, string expectedRevision, string dataSourceId, string targetGroup, CancellationToken cancellationToken = default);
    Task<ProjectReferences> GetProjectReferencesAsync(string projectId, Version version, CancellationToken cancellationToken = default);
}

/// <summary>Coordinates metadata, source files, and group membership without opening an editor or running code.</summary>
public sealed class AutomationProjectDataSourceService : IAutomationProjectDataSourceService
{
    private const string CreateMarkerPrefix = ".datasource-create-";
    private const string CreateMarkerSuffix = ".pending";
    private const string DeleteMarkerPrefix = ".datasource-delete-";
    private const string DeleteMarkerSuffix = ".pending";
    private readonly IAutomationProjectCatalog catalog;
    private readonly IProjectDataManager projectDataManager;
    private readonly IDataManagerFactory assetsFactory;
    private readonly IReferenceManagerFactory referenceManagerFactory;
    private readonly ITestDataRepositoryClient testDataRepository;
    private readonly IAutomationProjectDataModelService dataModelService;
    private readonly IAutomationProjectTestCaseService testCaseService;
    private readonly ISerializer serializer;
    private readonly IApplicationFileSystem applicationFileSystem;
    private readonly ApplicationSettings settings;
    private readonly IAutomationProjectWriteCoordinator coordinator;
    private readonly ILogger logger = Log.ForContext<AutomationProjectDataSourceService>();

    public AutomationProjectDataSourceService(IAutomationProjectCatalog catalog, IProjectDataManager projectDataManager,
        IDataManagerFactory assetsFactory, IReferenceManagerFactory referenceManagerFactory,
        ITestDataRepositoryClient testDataRepository, IAutomationProjectDataModelService dataModelService,
        IAutomationProjectTestCaseService testCaseService, ISerializer serializer,
        IApplicationFileSystem applicationFileSystem, ApplicationSettings settings,
        IAutomationProjectWriteCoordinator coordinator)
    {
        this.catalog = catalog;
        this.projectDataManager = projectDataManager;
        this.assetsFactory = assetsFactory;
        this.referenceManagerFactory = referenceManagerFactory;
        this.testDataRepository = testDataRepository;
        this.dataModelService = dataModelService;
        this.testCaseService = testCaseService;
        this.serializer = serializer;
        this.applicationFileSystem = applicationFileSystem;
        this.settings = settings;
        this.coordinator = coordinator;
    }

    public async Task<AutomationProjectDataSourceList> ListDataSourcesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default)
    {
        var (project, versionInfo) = Resolve(projectId, version);
        var snapshot = await ReadSnapshotAsync(project, versionInfo, cancellationToken).ConfigureAwait(false);
        return new AutomationProjectDataSourceList(projectId, version.ToString(), GetRevision(projectId, versionInfo, snapshot),
            snapshot.Sources.Select(pair => ToSummary(pair.Value,
                    snapshot.References.TestDataSources.First(group => group.Collection.Contains(pair.Key, StringComparer.Ordinal)).GroupName))
                .OrderBy(source => source.GroupName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(source => source.Name, StringComparer.OrdinalIgnoreCase).ToArray(), snapshot.Warning);
    }

    public async Task<AutomationProjectDataSourceDetail> GetDataSourceAsync(string projectId, Version version,
        string dataSourceId, CancellationToken cancellationToken = default)
    {
        ValidateId(dataSourceId, projectId);
        var (project, versionInfo) = Resolve(projectId, version);
        var snapshot = await ReadSnapshotAsync(project, versionInfo, cancellationToken).ConfigureAwait(false);
        if (!snapshot.Sources.TryGetValue(dataSourceId, out var source))
            throw Failure(AutomationProjectManagementErrorCode.UnknownDataSource,
                $"Data source '{dataSourceId}' is not a member of project '{projectId}' version '{version}'.", projectId, dataSourceId);
        return ToDetail(project, versionInfo, snapshot, source, null);
    }

    public async Task<AutomationProjectDataSourceDetail> GetAssignableDataSourceAsync(string projectId, Version version,
        string dataSourceId, CancellationToken cancellationToken = default)
    {
        ValidateId(dataSourceId, projectId);
        var (project, versionInfo) = Resolve(projectId, version);
        if (File.Exists(CreateMarkerPath(project, versionInfo, dataSourceId)))
            throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryRequired,
                $"Data source '{dataSourceId}' has a pending create and must be recovered before assignment.", projectId, dataSourceId);
        if (File.Exists(DeleteMarkerPath(project, versionInfo, dataSourceId)))
            throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryRequired,
                $"Data source '{dataSourceId}' has a pending delete and cannot be assigned.", projectId, dataSourceId);
        var snapshot = await ReadSnapshotAsync(project, versionInfo, cancellationToken).ConfigureAwait(false);
        if (!snapshot.Sources.TryGetValue(dataSourceId, out var source))
            throw Failure(AutomationProjectManagementErrorCode.UnknownDataSource,
                $"Data source '{dataSourceId}' is not a member of project '{projectId}' version '{version}'.", projectId, dataSourceId);
        return ToDetail(project, versionInfo, snapshot, source, null);
    }

    public async Task<AutomationProjectDataSourceDetail> CreateDataSourceAsync(string projectId, Version version,
        string expectedRevision, AutomationProjectDataSourceCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateName(request.Name, projectId);
        ValidateDataSourceKind(request.DataSource, projectId);
        ValidateTargetTypeName(request.TargetTypeName, projectId);
        if (request.DataSource == DataSource.Code &&
            (request.CsvFileName != null || request.CsvContent != null || request.HasHeader.HasValue || request.Delimiter.HasValue))
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                "CSV file settings can only be supplied for a CSV data source.", projectId);

        using var activity = StartActivity("CreateAutomationProjectDataSource", projectId, version, null);
        try
        {
            return await coordinator.ExecuteAsync(projectId, version, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (project, versionInfo) = Resolve(projectId, version);
                EnsureEditable(versionInfo, projectId, version);
                var snapshot = await ReadSnapshotAsync(project, versionInfo, cancellationToken).ConfigureAwait(false);
                var recovery = LoadCreateRecovery(project, versionInfo, request, projectId);
                var source = recovery?.Source ?? CreateSource(project, versionInfo, request);
                var existingRemote = snapshot.AllSources.TryGetValue(source.DataSourceId, out var savedSource);
                if (recovery != null && existingRemote)
                {
                    ValidateRecoveredSourceIdentity(savedSource!, source, projectId);
                    source = savedSource!;
                }
                if (recovery == null && snapshot.AllSources.ContainsKey(source.DataSourceId))
                    throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                        $"Generated data-source ID '{source.DataSourceId}' is already in use.", projectId, source.DataSourceId);
                activity?.SetTag("DataSourceId", source.DataSourceId);
                var currentRevision = GetRevision(projectId, versionInfo, snapshot);
                if (string.IsNullOrWhiteSpace(expectedRevision))
                    throw Failure(AutomationProjectManagementErrorCode.RevisionRequired, "Supply the current data-source revision.", projectId);
                if (!string.Equals(expectedRevision, currentRevision, StringComparison.Ordinal))
                    throw Failure(AutomationProjectManagementErrorCode.RevisionConflict,
                        "Data sources, project references, or project files changed since the supplied revision was read.", projectId,
                        currentRevision: currentRevision);
                EnsureUniqueName(source.Name, snapshot.Sources.Values, source.DataSourceId, projectId);
                var group = recovery?.GroupName ?? request.GroupName?.Trim() ?? snapshot.References.TestDataSources.FirstOrDefault()?.GroupName;
                if (string.IsNullOrWhiteSpace(group) || !snapshot.References.TestDataSources.Any(item => item.GroupName == group))
                    throw Failure(AutomationProjectManagementErrorCode.UnknownDataSourceGroup,
                        $"Data-source group '{group}' does not exist in this exact project version.", projectId, group);
                var resolvedType = IsBuiltInEmptyType(source.MetaData.TargetTypeName)
                    ? typeof(EmptyModel)
                    : await RequireTargetTypeWithinWriteAsync(projectId, version, source.MetaData.TargetTypeName, cancellationToken).ConfigureAwait(false);
                ValidateCsvTargetType(source, resolvedType, projectId);
                EnsureCsvAssetAvailable(project, versionInfo, snapshot, source, recovery, projectId);
                var script = recovery?.ScriptContent ?? request.ScriptContent ?? GenerateScript(source, resolvedType);
                var csv = recovery?.CsvContent ?? request.CsvContent;
                if (source.DataSource == DataSource.CsvFile && csv == null) csv = string.Empty;
                var marker = recovery ?? new PendingDataSourceCreate(source.DataSourceId, projectId, version.ToString(),
                    GetRevision(projectId, versionInfo, snapshot), source, group, script, csv);
                if (recovery == null) SaveCreateRecovery(project, versionInfo, marker);
                var committed = false;
                Snapshot? committedSnapshot = null;
                try
                {
                    WriteAssets(project, versionInfo, source, script, csv);
                    var assets = CreateAssets(project, versionInfo);
                    var referenceManager = await CreateReferenceManagerAsync(project, versionInfo, snapshot.References)
                        .ConfigureAwait(false);
                    referenceManager.SetProjectReferences(CloneReferences(snapshot.References));
                    ProjectReferences persistedReferences;
                    if (settings.IsOfflineMode)
                    {
                        if (existingRemote) ValidateRecoveredSourceIdentity(savedSource!, source, projectId);
                        if (!HasExactMembership(snapshot.References, source.DataSourceId, group))
                        {
                            if (GetMemberships(snapshot.References, source.DataSourceId).Count > 0)
                                throw Failure(AutomationProjectManagementErrorCode.InvalidDataSourceGroup,
                                    $"Data source '{source.DataSourceId}' already belongs to another group.", projectId, source.DataSourceId);
                            referenceManager.AddTestDataSource(group, source.DataSourceId);
                            referenceManager.SaveProjectReferences();
                        }
                        persistedReferences = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                    }
                    else
                    {
                        var memberships = GetMemberships(snapshot.References, source.DataSourceId);
                        if (existingRemote)
                            ValidateRecoveredSourceIdentity(savedSource!, source, projectId);
                        if (memberships.Count == 0)
                        {
                            // The group-scoped add endpoint is the only available server operation that can attach a new source.
                            await assets.AddTestDataSourceAsync(group, source).ConfigureAwait(false);
                        }
                        else if (memberships.Count == 1 && memberships[0] != group)
                        {
                            await referenceManager.MoveTestDataSourceToGroupAsync(source.DataSourceId, memberships[0], group)
                                .ConfigureAwait(false);
                            await assets.UpdateTestDataSourceAsync(source).ConfigureAwait(false);
                            await assets.SaveTestDataSourceDataAsync(source).ConfigureAwait(false);
                        }
                        else if (memberships.Count == 1)
                        {
                            await assets.UpdateTestDataSourceAsync(source).ConfigureAwait(false);
                            await assets.SaveTestDataSourceDataAsync(source).ConfigureAwait(false);
                        }
                        else
                        {
                            throw new IOException($"The data source '{source.DataSourceId}' has inconsistent group membership in the authoritative snapshot.");
                        }
                        persistedReferences = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                    }
                    var finalMemberships = GetMemberships(persistedReferences, source.DataSourceId);
                    if (finalMemberships.Count != 1 || finalMemberships[0] != group)
                        throw new IOException($"The persistence service did not confirm data source '{source.DataSourceId}' in requested group '{group}'. Keep recoverySourceId '{source.DataSourceId}' and retry after the service-side membership is repaired.");
                    referenceManager.SetProjectReferences(CloneReferences(persistedReferences));
                    referenceManager.SaveProjectReferences();
                    committedSnapshot = WithSource(snapshot, persistedReferences, source);
                    committed = true;
                    string? warning = null;
                    try
                    {
                        DeleteCreateRecovery(project, versionInfo, source.DataSourceId);
                    }
                    catch (Exception exception)
                    {
                        warning = $"The data source committed, but its recovery marker could not be removed: {exception.Message}";
                    }
                    try
                    {
                        committedSnapshot = await ReadSnapshotAsync(project, versionInfo, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        warning = CombineWarnings(warning,
                            $"The data source committed, but readback failed: {exception.Message}");
                    }
                    logger.Information("Created data source {DataSourceId} for project {ProjectId} version {ProjectVersion} group {GroupName}",
                        source.DataSourceId, projectId, version, group);
                    return ToDetail(project, versionInfo, committedSnapshot,
                        committedSnapshot.Sources.GetValueOrDefault(source.DataSourceId) ?? source, warning);
                }
                catch (Exception exception) when (exception is not AutomationProjectManagementException)
                {
                    if (committed && committedSnapshot != null)
                    {
                        logger.Warning(exception, "Data source {DataSourceId} committed but follow-up work failed for {ProjectId} version {ProjectVersion}",
                            source.DataSourceId, projectId, version);
                        return ToDetail(project, versionInfo, committedSnapshot, source,
                            $"The data source committed, but follow-up work failed: {exception.Message}");
                    }
                    activity?.SetStatus(ActivityStatusCode.Error, "Data source persistence failed");
                    logger.Error(exception, "Data source create partially failed for {ProjectId} version {ProjectVersion} source {DataSourceId}",
                        projectId, version, source.DataSourceId);
                    var recoveryRevision = await GetRevisionAfterFailureAsync(project, versionInfo, snapshot).ConfigureAwait(false);
                    throw Failure(AutomationProjectManagementErrorCode.DataSourcePartialFailure,
                        $"Data source '{source.DataSourceId}' may be partially persisted. Retry create_test_data_source with recoverySourceId '{source.DataSourceId}' and currentRevision '{recoveryRevision}'. Cause: {exception.Message}",
                        projectId, source.DataSourceId, exception, recoveryRevision);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (AutomationProjectManagementException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Code.ToString());
            activity?.SetTag("ProjectErrorCode", exception.Code.ToString());
            throw;
        }
    }

    public async Task<AutomationProjectDataSourceDetail> UpdateDataSourceAsync(string projectId, Version version,
        string dataSourceId, string expectedRevision, AutomationProjectDataSourceUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateId(dataSourceId, projectId);
        if (request.TargetTypeName != null)
        {
            ValidateTargetTypeName(request.TargetTypeName, projectId);
        }
        using var activity = StartActivity("UpdateAutomationProjectDataSource", projectId, version, dataSourceId);
        return await ExecuteWriteAsync(projectId, version, expectedRevision, activity, async (project, info, snapshot) =>
        {
            if (!snapshot.Sources.TryGetValue(dataSourceId, out var current))
                throw UnknownDataSource(projectId, version, dataSourceId);
            if (current.DataSource != DataSource.CsvFile &&
                (request.CsvFileName != null || request.CsvContent != null || request.HasHeader.HasValue || request.Delimiter.HasValue))
                throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                    "CSV file settings can only be updated for a CSV data source.", projectId, dataSourceId);
            var updated = CloneSource(current);
            if (request.TargetTypeName != null) updated.MetaData.TargetTypeName = request.TargetTypeName.Trim();
            Type? resolvedType = null;
            if (request.TargetTypeName != null)
            {
                resolvedType = IsBuiltInEmptyType(updated.MetaData.TargetTypeName)
                    ? typeof(EmptyModel)
                    : await RequireTargetTypeWithinWriteAsync(projectId, version, updated.MetaData.TargetTypeName, cancellationToken).ConfigureAwait(false);
                ValidateCsvTargetType(updated, resolvedType, projectId);
            }
            if (updated.DataSource == DataSource.CsvFile)
            {
                var csv = (CsvDataSourceConfiguration)updated.MetaData;
                if (request.CsvFileName != null) csv.TargetFile = ValidateCsvFileName(request.CsvFileName, projectId);
                if (request.HasHeader.HasValue) csv.HasHeader = request.HasHeader.Value;
                if (request.Delimiter.HasValue) csv.Delimiter = ValidateDelimiter(request.Delimiter.Value, projectId);
            }
            var typeChanged = !string.Equals(updated.MetaData.TargetTypeName, current.MetaData.TargetTypeName, StringComparison.Ordinal);
            var script = request.ScriptContent;
            if (script == null && typeChanged) script = GenerateScript(updated, resolvedType);
            ValidateSource(updated, projectId);
            var oldPath = MetadataPath(project, info, dataSourceId);
            var oldBytes = File.Exists(oldPath) ? await File.ReadAllBytesAsync(oldPath, cancellationToken).ConfigureAwait(false) : null;
            var scriptPath = ResolveAssetPath(project, info, current.ScriptFile, projectId);
            var oldScript = script != null && File.Exists(scriptPath) ? await File.ReadAllBytesAsync(scriptPath, cancellationToken).ConfigureAwait(false) : null;
            var oldCsvPath = current.DataSource == DataSource.CsvFile
                ? ResolveCsvAssetPath(project, info, ((CsvDataSourceConfiguration)current.MetaData).TargetFile, projectId) : null;
            var newCsvPath = updated.DataSource == DataSource.CsvFile
                ? ResolveCsvAssetPath(project, info, ((CsvDataSourceConfiguration)updated.MetaData).TargetFile, projectId) : null;
            var oldCsv = request.CsvContent != null && oldCsvPath != null && File.Exists(oldCsvPath)
                ? await File.ReadAllBytesAsync(oldCsvPath, cancellationToken).ConfigureAwait(false) : null;
            var originalNewCsv = newCsvPath != null && !PathsEqual(newCsvPath, oldCsvPath) && File.Exists(newCsvPath)
                ? await File.ReadAllBytesAsync(newCsvPath, cancellationToken).ConfigureAwait(false) : null;
            if (newCsvPath != null && !PathsEqual(newCsvPath, oldCsvPath) && File.Exists(newCsvPath))
                throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                    $"CSV target '{((CsvDataSourceConfiguration)updated.MetaData).TargetFile}' already exists in this project version.",
                    projectId, dataSourceId);
            if (updated.DataSource == DataSource.CsvFile && !PathsEqual(newCsvPath, oldCsvPath))
                EnsureCsvAssetAvailable(project, info, snapshot, updated, null, projectId, current.DataSourceId);
            if (request.CsvContent != null && oldCsvPath != null &&
                IsCsvAssetShared(snapshot, current.DataSourceId, ((CsvDataSourceConfiguration)current.MetaData).TargetFile))
                throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                    "The CSV asset is shared by another saved data source and cannot be overwritten.", projectId, dataSourceId);
            var metadataCommitted = false;
            try
            {
                if (script != null) await File.WriteAllTextAsync(scriptPath, script, cancellationToken).ConfigureAwait(false);
                if (request.CsvContent != null && newCsvPath != null)
                    await File.WriteAllTextAsync(newCsvPath, request.CsvContent, cancellationToken).ConfigureAwait(false);
                else if (newCsvPath != null && oldCsvPath != null && !PathsEqual(newCsvPath, oldCsvPath) && File.Exists(oldCsvPath))
                    File.Copy(oldCsvPath, newCsvPath);
                var assets = CreateAssets(project, info);
                await assets.UpdateTestDataSourceAsync(updated).ConfigureAwait(false);
                metadataCommitted = true;
                if (script != null || request.CsvContent != null || !PathsEqual(newCsvPath, oldCsvPath))
                    await assets.SaveTestDataSourceDataAsync(updated).ConfigureAwait(false);
                if (oldCsvPath != null && newCsvPath != null && !PathsEqual(oldCsvPath, newCsvPath) &&
                    !IsCsvAssetShared(snapshot, current.DataSourceId, ((CsvDataSourceConfiguration)current.MetaData).TargetFile) &&
                    File.Exists(oldCsvPath))
                    File.Delete(oldCsvPath);
                var currentSnapshot = WithSource(snapshot, snapshot.References, updated);
                logger.Information("Updated data source {DataSourceId} for project {ProjectId} version {ProjectVersion}", dataSourceId, projectId, version);
                try
                {
                    currentSnapshot = await ReadSnapshotAsync(project, info, cancellationToken).ConfigureAwait(false);
                    return ToDetail(project, info, currentSnapshot, currentSnapshot.Sources.GetValueOrDefault(dataSourceId) ?? updated, null);
                }
                catch (Exception exception)
                {
                    return ToDetail(project, info, currentSnapshot, updated,
                        $"The data source update committed, but readback failed: {exception.Message}");
                }
            }
            catch (Exception exception) when (exception is not AutomationProjectManagementException)
            {
                if (metadataCommitted)
                {
                    var committedSnapshot = WithSource(snapshot, snapshot.References, updated);
                    var revision = GetRevision(projectId, info, committedSnapshot);
                    throw Failure(AutomationProjectManagementErrorCode.DataSourcePartialFailure,
                        $"Data-source metadata for '{dataSourceId}' committed, but one or more backing assets may not have uploaded. Read get_test_data_source and retry update_test_data_source for this same ID using currentRevision '{revision}' and the intended asset content. Existing asset files were preserved for repair. Cause: {exception.Message}",
                        projectId, dataSourceId, exception, revision);
                }
                await RestoreFileAsync(oldPath, oldBytes).ConfigureAwait(false);
                if (script != null) await RestoreFileAsync(scriptPath, oldScript).ConfigureAwait(false);
                if (newCsvPath != null && !PathsEqual(newCsvPath, oldCsvPath)) await RestoreFileAsync(newCsvPath, originalNewCsv).ConfigureAwait(false);
                if (request.CsvContent != null && oldCsvPath != null) await RestoreFileAsync(oldCsvPath, oldCsv).ConfigureAwait(false);
                throw Failure(AutomationProjectManagementErrorCode.DataSourcePartialFailure,
                    $"Data source '{dataSourceId}' update may have reached service persistence. Read it again before retrying. Cause: {exception.Message}",
                    projectId, dataSourceId, exception);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AutomationProjectDataSourceDetail> RenameDataSourceAsync(string projectId, Version version,
        string dataSourceId, string expectedRevision, string name, CancellationToken cancellationToken = default)
    {
        ValidateName(name, projectId);
        ValidateId(dataSourceId, projectId);
        using var activity = StartActivity("RenameAutomationProjectDataSource", projectId, version, dataSourceId);
        return await ExecuteWriteAsync(projectId, version, expectedRevision, activity, async (project, info, snapshot) =>
        {
            if (!snapshot.Sources.TryGetValue(dataSourceId, out var current)) throw UnknownDataSource(projectId, version, dataSourceId);
            EnsureUniqueName(name.Trim(), snapshot.Sources.Values, dataSourceId, projectId);
            var renamed = CloneSource(current);
            renamed.Name = name.Trim();
            await CreateAssets(project, info).UpdateTestDataSourceAsync(renamed).ConfigureAwait(false);
            var updatedSnapshot = WithSource(snapshot, snapshot.References, renamed);
            string? warning = null;
            try
            {
                updatedSnapshot = await ReadSnapshotAsync(project, info, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                warning = $"The rename committed, but data-source readback failed: {exception.Message}";
            }
            logger.Information("Renamed data source {DataSourceId} for project {ProjectId} version {ProjectVersion}", dataSourceId, projectId, version);
            return ToDetail(project, info, updatedSnapshot, updatedSnapshot.Sources.GetValueOrDefault(dataSourceId) ?? renamed, warning);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AutomationProjectDataSourceDetail> EnsureEmptyDataSourceAsync(string projectId, Version version,
        CancellationToken cancellationToken = default)
    {
        var listed = await ListDataSourcesAsync(projectId, version, cancellationToken).ConfigureAwait(false);
        var existing = await FindStandardEmptyDataSourceAsync(projectId, version, listed.Items, cancellationToken).ConfigureAwait(false);
        if (existing != null) return existing;
        if (listed.Items.Any(item => string.Equals(item.Name, "Empty Data Source", StringComparison.OrdinalIgnoreCase)))
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                "A source named 'Empty Data Source' exists in this version but does not contain the standard one-row EmptyModel scaffold. It was left unchanged.",
                projectId, listed.Items.First(item => string.Equals(item.Name, "Empty Data Source", StringComparison.OrdinalIgnoreCase)).DataSourceId);

        const string emptyScript = "using System;" + "\r\n" +
            "using System.Collections.Generic;" + "\r\n" +
            "using Pixel.Automation.Core.TestData;" + "\r\n\r\n" +
            "IEnumerable<EmptyModel> GetDataRows()" + "\r\n{" + "\r\n" +
            "   yield return new EmptyModel();" + "\r\n}";
        var groups = await ListGroupsAsync(projectId, version, cancellationToken).ConfigureAwait(false);
        var groupName = listed.Items.FirstOrDefault()?.GroupName ?? groups.Groups.FirstOrDefault()?.Name;
        if (string.IsNullOrWhiteSpace(groupName))
            throw Failure(AutomationProjectManagementErrorCode.UnknownDataSourceGroup,
                "Create a data-source group before initializing the standard Empty Data Source.", projectId);
        try
        {
            return await CreateDataSourceAsync(projectId, version, listed.Revision,
                new AutomationProjectDataSourceCreateRequest("Empty Data Source", DataSource.Code,
                    "EmptyModel", GroupName: groupName, ScriptContent: emptyScript), cancellationToken).ConfigureAwait(false);
        }
        catch (AutomationProjectManagementException exception) when
            (exception.Code == AutomationProjectManagementErrorCode.RevisionConflict)
        {
            var refreshed = await ListDataSourcesAsync(projectId, version, cancellationToken).ConfigureAwait(false);
            existing = await FindStandardEmptyDataSourceAsync(projectId, version, refreshed.Items, cancellationToken).ConfigureAwait(false);
            if (existing != null) return existing;
            throw;
        }
    }

    private async Task<AutomationProjectDataSourceDetail?> FindStandardEmptyDataSourceAsync(string projectId,
        Version version, IReadOnlyList<AutomationProjectDataSourceSummary> sources, CancellationToken cancellationToken)
    {
        foreach (var source in sources.Where(IsStandardEmptyDataSourceCandidate))
        {
            var detail = await GetDataSourceAsync(projectId, version, source.DataSourceId, cancellationToken).ConfigureAwait(false);
            if (IsStandardEmptyDataSource(detail)) return detail;
        }
        return null;
    }

    private static bool IsStandardEmptyDataSourceCandidate(AutomationProjectDataSourceSummary source) =>
        string.Equals(source.Name, "Empty Data Source", StringComparison.Ordinal) &&
        source.DataSource == DataSource.Code && IsBuiltInEmptyType(source.TargetTypeName);

    private static bool IsStandardEmptyDataSource(AutomationProjectDataSourceDetail source) =>
        string.Equals(source.Name, "Empty Data Source", StringComparison.Ordinal) &&
        source.DataSource == DataSource.Code && IsBuiltInEmptyType(source.TargetTypeName) &&
        source.ScriptContent?.Contains("yield return new EmptyModel()", StringComparison.Ordinal) == true;

    private static bool IsStandardEmptyDataSource(TestDataSource source, string? scriptContent) =>
        string.Equals(source.Name, "Empty Data Source", StringComparison.Ordinal) &&
        source.DataSource == DataSource.Code && IsBuiltInEmptyType(source.MetaData.TargetTypeName) &&
        scriptContent?.Contains("yield return new EmptyModel()", StringComparison.Ordinal) == true;

    public async Task<AutomationProjectDataSourceDeleteResult> DeleteDataSourceAsync(string projectId, Version version,
        string dataSourceId, string expectedRevision, string? recoverySourceId = null,
        CancellationToken cancellationToken = default)
    {
        ValidateId(dataSourceId, projectId);
        using var activity = StartActivity("DeleteAutomationProjectDataSource", projectId, version, dataSourceId);
        if (recoverySourceId != null && !string.Equals(recoverySourceId, dataSourceId, StringComparison.Ordinal))
            throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryIdentityMismatch,
                "Delete recovery must target the exact data-source ID being deleted.", projectId, recoverySourceId);
        return await ExecuteWriteAsync(projectId, version, expectedRevision, activity, async (project, info, snapshot) =>
        {
            var recovery = LoadDeleteRecovery(project, info, dataSourceId, projectId, recoverySourceId != null);
            if (!snapshot.Sources.TryGetValue(dataSourceId, out var source) && recovery == null)
                throw UnknownDataSource(projectId, version, dataSourceId);
            source ??= recovery!.Source;
            var dependents = new List<string>();
            foreach (var fixtureId in snapshot.References.Fixtures)
            {
                var cases = await testCaseService.ListCaseModelsAsync(projectId, version, fixtureId, cancellationToken).ConfigureAwait(false);
                dependents.AddRange(cases.Where(testCase => string.Equals(testCase.TestDataId, dataSourceId, StringComparison.Ordinal))
                    .Select(testCase => testCase.TestCaseId));
            }
            if (dependents.Count > 0)
                throw Failure(AutomationProjectManagementErrorCode.DataSourceAssigned,
                    $"Data source '{dataSourceId}' is assigned to test cases [{string.Join(", ", dependents)}] and cannot be deleted.",
                    projectId, dataSourceId, null, GetRevision(projectId, info, snapshot));

            var marker = recovery ?? new PendingDataSourceDelete(projectId, version.ToString(), dataSourceId,
                GetRevision(projectId, info, snapshot), source);
            if (recovery == null) SaveDeleteRecovery(project, info, marker);
            var assets = CreateAssets(project, info);
            try
            {
                // A retry can reach here after the prior delete removed remote metadata but left
                // authoritative group membership behind. Do not repeat a non-idempotent DELETE.
                if (snapshot.AllSources.ContainsKey(dataSourceId))
                    await assets.DeleteTestDataSourceAsync(source).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                var revision = await GetRevisionAfterFailureAsync(project, info, snapshot).ConfigureAwait(false);
                throw Failure(AutomationProjectManagementErrorCode.DataSourcePartialFailure,
                    $"Deletion of data source '{dataSourceId}' may be partial. Retry delete_test_data_source for this exact ID with recoverySourceId '{dataSourceId}' and currentRevision '{revision}'. Cause: {exception.Message}",
                    projectId, dataSourceId, exception, revision);
            }
            var referenceManager = await CreateReferenceManagerAsync(project, info, snapshot.References).ConfigureAwait(false);
            referenceManager.SetProjectReferences(CloneReferences(snapshot.References));
            foreach (var group in snapshot.References.TestDataSources.Where(group => group.Collection.Contains(dataSourceId, StringComparer.Ordinal)).ToArray())
                referenceManager.DeleteTestDataSource(group.GroupName, dataSourceId);
            var fallbackReferences = CloneReferences(snapshot.References);
            foreach (var group in fallbackReferences.TestDataSources.Where(group => group.Collection.Contains(dataSourceId, StringComparer.Ordinal)).ToArray())
                group.Collection.Remove(dataSourceId);
            var references = fallbackReferences;
            string? warning = null;
            var authoritativeReadbackSucceeded = true;
            try
            {
                references = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                authoritativeReadbackSucceeded = false;
                warning = $"The data source was deleted, but authoritative membership readback failed: {exception.Message}";
                logger.Warning(exception, "Deleted data source {DataSourceId} for {ProjectId} version {ProjectVersion}, but membership readback failed",
                    dataSourceId, projectId, version);
            }
            if (GetMemberships(references, dataSourceId).Count > 0)
            {
                referenceManager.SetProjectReferences(CloneReferences(fallbackReferences));
                referenceManager.SaveProjectReferences();
                var partialSnapshot = new Snapshot(references,
                    snapshot.Sources.Where(pair => pair.Key != dataSourceId).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                    snapshot.AllSources.Where(pair => pair.Key != dataSourceId).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                    $"Deletion of '{dataSourceId}' reached the test-data service, but authoritative group membership still lists it. The references service exposes no remove-membership operation; keep the exact recovery ID and do not treat this deletion as complete.");
                var revision = GetRevision(projectId, info, partialSnapshot);
                throw Failure(AutomationProjectManagementErrorCode.DataSourcePartialFailure,
                    $"Data source '{dataSourceId}' is deleted in the test-data service but still appears in authoritative group membership. This service client has no API to remove an orphan membership. Retry with recoverySourceId '{dataSourceId}' and currentRevision '{revision}' after the service-side membership is repaired.",
                    projectId, dataSourceId, currentRevision: revision);
            }
            if (!authoritativeReadbackSucceeded)
            {
                var partialSnapshot = new Snapshot(fallbackReferences,
                    snapshot.Sources.Where(pair => pair.Key != dataSourceId).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                    snapshot.AllSources.Where(pair => pair.Key != dataSourceId).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                    warning);
                var revision = GetRevision(projectId, info, partialSnapshot);
                throw Failure(AutomationProjectManagementErrorCode.DataSourcePartialFailure,
                    $"Data source '{dataSourceId}' was deleted from the test-data service, but authoritative membership could not be verified. Retry with recoverySourceId '{dataSourceId}' and currentRevision '{revision}' after restoring membership read access.",
                    projectId, dataSourceId, currentRevision: revision);
            }
            var updatedSnapshot = new Snapshot(references, snapshot.Sources.Where(pair => pair.Key != dataSourceId)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                snapshot.AllSources.Where(pair => pair.Key != dataSourceId)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
            referenceManager.SetProjectReferences(CloneReferences(updatedSnapshot.References));
            referenceManager.SaveProjectReferences();
            string? cleanupWarning = null;
            try { DeleteDeleteRecovery(project, info, dataSourceId); }
            catch (Exception exception) { cleanupWarning = $"Deletion committed, but its recovery marker could not be removed: {exception.Message}"; }
            activity?.SetTag("AffectedTestCases", 0);
            logger.Information("Deleted data source {DataSourceId} for project {ProjectId} version {ProjectVersion}", dataSourceId, projectId, version);
            return new AutomationProjectDataSourceDeleteResult(projectId, version.ToString(),
                GetRevision(projectId, info, updatedSnapshot), dataSourceId, Array.Empty<string>(), CombineWarnings(warning, cleanupWarning));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AutomationProjectDataSourceGroups> ListGroupsAsync(string projectId, Version version,
        CancellationToken cancellationToken = default)
    {
        var (project, info) = Resolve(projectId, version);
        var snapshot = await ReadSnapshotAsync(project, info, cancellationToken).ConfigureAwait(false);
        return ToGroups(project, info, snapshot);
    }

    public async Task<ProjectReferences> GetProjectReferencesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default)
    {
        var (project, info) = Resolve(projectId, version);
        cancellationToken.ThrowIfCancellationRequested();
        return CloneReferences(await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false));
    }

    public async Task<AutomationProjectDataSourceGroups> CreateGroupAsync(string projectId, Version version,
        string expectedRevision, string groupName, CancellationToken cancellationToken = default)
    {
        ValidateGroupName(groupName, projectId);
        using var activity = StartActivity("CreateAutomationProjectDataSourceGroup", projectId, version, null);
        activity?.SetTag("GroupName", groupName);
        return await ExecuteWriteAsync(projectId, version, expectedRevision, activity, async (project, info, snapshot) =>
        {
            if (snapshot.References.TestDataSources.Any(group => group.GroupName.Equals(groupName.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw Failure(AutomationProjectManagementErrorCode.DuplicateDataSourceGroup,
                    $"A data-source group named '{groupName}' already exists.", projectId, groupName);
            var manager = await CreateReferenceManagerAsync(project, info, snapshot.References).ConfigureAwait(false);
            manager.SetProjectReferences(CloneReferences(snapshot.References));
            await manager.AddTestDataSourceGroupAsync(groupName.Trim()).ConfigureAwait(false);
            var fallbackReferences = CloneReferences(snapshot.References);
            fallbackReferences.TestDataSources.Add(new Pixel.Automation.Core.Models.KeyCollectionPair<string>(groupName.Trim()));
            var updated = await ReadGroupsAfterCommitAsync(project, info,
                new Snapshot(fallbackReferences, snapshot.Sources, snapshot.AllSources), cancellationToken).ConfigureAwait(false);
            logger.Information("Created data-source group {GroupName} for project {ProjectId} version {ProjectVersion}", groupName, projectId, version);
            return updated;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AutomationProjectDataSourceGroups> RenameGroupAsync(string projectId, Version version,
        string expectedRevision, string groupName, string newGroupName, CancellationToken cancellationToken = default)
    {
        ValidateGroupName(groupName, projectId);
        ValidateGroupName(newGroupName, projectId);
        using var activity = StartActivity("RenameAutomationProjectDataSourceGroup", projectId, version, null);
        activity?.SetTag("GroupName", groupName);
        activity?.SetTag("NewGroupName", newGroupName);
        return await ExecuteWriteAsync(projectId, version, expectedRevision, activity, async (project, info, snapshot) =>
        {
            var existing = snapshot.References.TestDataSources.FirstOrDefault(group => group.GroupName == groupName);
            if (existing == null)
                throw Failure(AutomationProjectManagementErrorCode.UnknownDataSourceGroup,
                    $"Data-source group '{groupName}' does not exist.", projectId, groupName);
            if (!groupName.Equals(newGroupName, StringComparison.OrdinalIgnoreCase) &&
                snapshot.References.TestDataSources.Any(group => group.GroupName.Equals(newGroupName, StringComparison.OrdinalIgnoreCase)))
                throw Failure(AutomationProjectManagementErrorCode.DuplicateDataSourceGroup,
                    $"A data-source group named '{newGroupName}' already exists.", projectId, newGroupName);
            var manager = await CreateReferenceManagerAsync(project, info, snapshot.References).ConfigureAwait(false);
            manager.SetProjectReferences(CloneReferences(snapshot.References));
            await manager.RenameTestDataSourceGroupAsync(groupName, newGroupName.Trim()).ConfigureAwait(false);
            var fallbackReferences = CloneReferences(snapshot.References);
            fallbackReferences.TestDataSources[groupName].GroupName = newGroupName.Trim();
            var updated = await ReadGroupsAfterCommitAsync(project, info,
                new Snapshot(fallbackReferences, snapshot.Sources, snapshot.AllSources), cancellationToken).ConfigureAwait(false);
            logger.Information("Renamed data-source group {OldGroupName} to {NewGroupName} for project {ProjectId} version {ProjectVersion}", groupName, newGroupName, projectId, version);
            return updated;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AutomationProjectDataSourceGroups> MoveDataSourceAsync(string projectId, Version version,
        string expectedRevision, string dataSourceId, string targetGroup, CancellationToken cancellationToken = default)
    {
        ValidateId(dataSourceId, projectId);
        ValidateGroupName(targetGroup, projectId);
        using var activity = StartActivity("MoveAutomationProjectDataSource", projectId, version, dataSourceId);
        activity?.SetTag("TargetGroup", targetGroup);
        return await ExecuteWriteAsync(projectId, version, expectedRevision, activity, async (project, info, snapshot) =>
        {
            if (!snapshot.Sources.ContainsKey(dataSourceId)) throw UnknownDataSource(projectId, version, dataSourceId);
            var sourceGroup = snapshot.References.TestDataSources.FirstOrDefault(group => group.Collection.Contains(dataSourceId, StringComparer.Ordinal));
            if (sourceGroup == null)
                throw Failure(AutomationProjectManagementErrorCode.UnknownDataSource,
                    $"Data source '{dataSourceId}' has no group membership in this project version.", projectId, dataSourceId);
            if (!snapshot.References.TestDataSources.Any(group => group.GroupName == targetGroup.Trim()))
                throw Failure(AutomationProjectManagementErrorCode.UnknownDataSourceGroup,
                    $"Data-source group '{targetGroup}' does not exist.", projectId, targetGroup);
            if (sourceGroup.GroupName != targetGroup.Trim())
            {
                var manager = await CreateReferenceManagerAsync(project, info, snapshot.References).ConfigureAwait(false);
                manager.SetProjectReferences(CloneReferences(snapshot.References));
                await manager.MoveTestDataSourceToGroupAsync(dataSourceId, sourceGroup.GroupName, targetGroup.Trim()).ConfigureAwait(false);
                var fallbackReferences = CloneReferences(snapshot.References);
                fallbackReferences.TestDataSources[sourceGroup.GroupName].Collection.Remove(dataSourceId);
                fallbackReferences.TestDataSources[targetGroup.Trim()].Collection.Add(dataSourceId);
                snapshot = new Snapshot(fallbackReferences, snapshot.Sources, snapshot.AllSources);
            }
            var updated = await ReadGroupsAfterCommitAsync(project, info, snapshot, cancellationToken).ConfigureAwait(false);
            logger.Information("Moved data source {DataSourceId} to group {GroupName} for project {ProjectId} version {ProjectVersion}", dataSourceId, targetGroup, projectId, version);
            return updated;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> ExecuteWriteAsync<T>(string projectId, Version version, string expectedRevision,
        Activity? activity, Func<AutomationProject, VersionInfo, Snapshot, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return await coordinator.ExecuteAsync(projectId, version, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (project, info) = Resolve(projectId, version);
                EnsureEditable(info, projectId, version);
                var snapshot = await ReadSnapshotAsync(project, info, cancellationToken).ConfigureAwait(false);
                var revision = GetRevision(projectId, info, snapshot);
                if (string.IsNullOrWhiteSpace(expectedRevision))
                    throw Failure(AutomationProjectManagementErrorCode.RevisionRequired,
                        "Supply the revision returned by list_test_data_sources or list_test_data_source_groups.", projectId);
                if (!string.Equals(expectedRevision, revision, StringComparison.Ordinal))
                    throw Failure(AutomationProjectManagementErrorCode.RevisionConflict,
                        "Project data-source metadata, membership, or project files changed since the supplied revision was read.", projectId,
                        currentRevision: revision);
                return await operation(project, info, snapshot).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (AutomationProjectManagementException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Code.ToString());
            activity?.SetTag("ProjectErrorCode", exception.Code.ToString());
            throw;
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            logger.Error(exception, "Data-source mutation failed for project {ProjectId} version {ProjectVersion}", projectId, version);
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Data-source operation failed: {exception.Message}", projectId, innerException: exception);
        }
    }

    private async Task<Snapshot> ReadSnapshotAsync(AutomationProject project, VersionInfo info, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var references = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
        IEnumerable<TestDataSource> allSources;
        if (settings.IsOfflineMode)
        {
            var directory = DataDirectory(project, info);
            allSources = Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, "*.dat", SearchOption.TopDirectoryOnly)
                    .Select(path => serializer.Deserialize<TestDataSource>(path))
                : Array.Empty<TestDataSource>();
        }
        else
        {
            allSources = await testDataRepository.GetAllForProjectAsync(project.ProjectId, info.ToString(), DateTime.MinValue.ToUniversalTime())
                .ConfigureAwait(false);
        }
        var metadataById = allSources.Where(source => !source.IsDeleted)
            .GroupBy(source => source.DataSourceId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        var sources = new Dictionary<string, TestDataSource>(StringComparer.Ordinal);
        foreach (var membership in references.TestDataSources)
        {
            foreach (var sourceId in membership.Collection)
            {
                if (!metadataById.TryGetValue(sourceId, out var source))
                {
                    if (HasDeleteRecoveryMarker(project, info, sourceId))
                        continue;
                    throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                        $"Data-source membership '{sourceId}' has no readable source metadata.", project.ProjectId, sourceId);
                }
                ValidateSource(source, project.ProjectId);
                if (!sources.TryAdd(sourceId, source))
                    throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                        $"Data source '{sourceId}' is listed in more than one group.", project.ProjectId, sourceId);
            }
        }
        var pendingDeleteWarning = references.TestDataSources.SelectMany(group => group.Collection)
            .Where(id => HasDeleteRecoveryMarker(project, info, id))
            .Distinct(StringComparer.Ordinal)
            .Select(id => $"Data source '{id}' has a pending delete that requires exact recovery.")
            .FirstOrDefault();
        return new Snapshot(references, sources, metadataById, pendingDeleteWarning);
    }

    private AutomationProjectDataSourceDetail ToDetail(AutomationProject project, VersionInfo info,
        Snapshot snapshot, TestDataSource source, string? warning)
    {
        var group = snapshot.References.TestDataSources.FirstOrDefault(item => item.Collection.Contains(source.DataSourceId, StringComparer.Ordinal))?.GroupName
            ?? string.Empty;
        var scriptPath = TryResolveAssetPath(project, info, source.ScriptFile);
        var scriptContent = scriptPath != null && File.Exists(scriptPath) ? File.ReadAllText(scriptPath) : null;
        string? csvName = null;
        string? csvContent = null;
        bool hasHeader = false;
        char? delimiter = null;
        if (source.MetaData is CsvDataSourceConfiguration csv)
        {
            csvName = csv.TargetFile;
            hasHeader = csv.HasHeader;
            delimiter = csv.Delimiter;
            var csvPath = TryResolveCsvAssetPath(project, info, csv.TargetFile);
            csvContent = csvPath != null && File.Exists(csvPath) ? File.ReadAllText(csvPath) : null;
        }
        return new AutomationProjectDataSourceDetail(project.ProjectId, info.ToString(),
            GetRevision(project.ProjectId, info, snapshot), source.DataSourceId, source.Name, group,
            source.DataSource, source.MetaData.TargetTypeName, source.ScriptFile, scriptContent, csvName,
            csvContent, hasHeader, delimiter, IsStandardEmptyDataSource(source, scriptContent), warning);
    }

    private static Snapshot WithSource(Snapshot snapshot, ProjectReferences references, TestDataSource source)
    {
        var sources = new Dictionary<string, TestDataSource>(snapshot.Sources, StringComparer.Ordinal)
        {
            [source.DataSourceId] = source
        };
        var allSources = new Dictionary<string, TestDataSource>(snapshot.AllSources, StringComparer.Ordinal)
        {
            [source.DataSourceId] = source
        };
        return new Snapshot(CloneReferences(references), sources, allSources);
    }

    private async Task<AutomationProjectDataSourceGroups> ReadGroupsAfterCommitAsync(AutomationProject project,
        VersionInfo info, Snapshot fallback, CancellationToken cancellationToken)
    {
        try
        {
            return ToGroups(project, info,
                await ReadSnapshotAsync(project, info, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception)
        {
            logger.Warning(exception, "Data-source group change committed for {ProjectId} version {ProjectVersion}, but readback failed",
                project.ProjectId, info.Version);
            return ToGroups(project, info, fallback) with
            {
                Warning = $"The group change committed, but readback failed: {exception.Message}"
            };
        }
    }

    private static string? CombineWarnings(string? first, string? second) =>
        first == null ? second : second == null ? first : first + " " + second;

    private AutomationProjectDataSourceGroups ToGroups(AutomationProject project, VersionInfo info, Snapshot snapshot)
    {
        var summariesById = snapshot.Sources.ToDictionary(pair => pair.Key,
            pair => ToSummary(pair.Value, snapshot.References.TestDataSources.First(group => group.Collection.Contains(pair.Key, StringComparer.Ordinal)).GroupName),
            StringComparer.Ordinal);
        var groups = snapshot.References.TestDataSources.Select(group => new AutomationProjectDataSourceGroup(group.GroupName,
            group.Collection.Where(summariesById.ContainsKey).Select(sourceId => summariesById[sourceId]).ToArray())).ToArray();
        return new AutomationProjectDataSourceGroups(project.ProjectId, info.ToString(), GetRevision(project.ProjectId, info, snapshot), groups, snapshot.Warning);
    }

    private static AutomationProjectDataSourceSummary ToSummary(TestDataSource source, string groupName)
    {
        var csv = source.MetaData as CsvDataSourceConfiguration;
        return new AutomationProjectDataSourceSummary(source.DataSourceId, source.Name, groupName, source.DataSource,
            source.MetaData.TargetTypeName, source.ScriptFile, csv?.TargetFile, csv?.HasHeader ?? false, csv?.Delimiter);
    }

    private TestDataSource CreateSource(AutomationProject project, VersionInfo info, AutomationProjectDataSourceCreateRequest request)
    {
        var id = request.RecoverySourceId ?? Guid.NewGuid().ToString();
        ValidateId(id, project.ProjectId);
        var csvFileName = request.CsvFileName ?? id + ".csv";
        var source = new TestDataSource
        {
            DataSourceId = id,
            Name = request.Name.Trim(),
            ScriptFile = RelativeScriptPath(project, info, id),
            DataSource = request.DataSource,
            MetaData = request.DataSource switch
            {
                DataSource.Code => new DataSourceConfiguration { TargetTypeName = request.TargetTypeName.Trim() },
                DataSource.CsvFile => new CsvDataSourceConfiguration
                {
                    TargetTypeName = request.TargetTypeName.Trim(),
                    TargetFile = ValidateCsvFileName(csvFileName, project.ProjectId),
                    HasHeader = request.HasHeader ?? true,
                    Delimiter = ValidateDelimiter(request.Delimiter ?? ',', project.ProjectId)
                },
                _ => throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource, "Unsupported data-source kind.", project.ProjectId)
            }
        };
        return source;
    }

    private void EnsureCsvAssetAvailable(AutomationProject project, VersionInfo info, Snapshot snapshot,
        TestDataSource source, PendingDataSourceCreate? recovery, string projectId, string? currentSourceId = null)
    {
        if (source.MetaData is not CsvDataSourceConfiguration csv) return;
        var fileName = ValidateCsvFileName(csv.TargetFile, projectId);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        foreach (var existing in snapshot.AllSources.Values)
        {
            if (existing.DataSourceId == (currentSourceId ?? source.DataSourceId) ||
                existing.MetaData is not CsvDataSourceConfiguration existingCsv)
                continue;
            if (comparer.Equals(existingCsv.TargetFile, fileName))
                throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                    $"CSV asset '{fileName}' is already referenced by data source '{existing.DataSourceId}'.", projectId,
                    source.DataSourceId);
        }

        var targetPath = ResolveCsvAssetPath(project, info, fileName, projectId);
        if (File.Exists(targetPath))
        {
            if (recovery == null)
                throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                    $"CSV asset '{fileName}' already exists in this project version and will not be overwritten.", projectId,
                    source.DataSourceId);
            var expectedBytes = Encoding.UTF8.GetBytes(recovery.CsvContent ?? string.Empty);
            var currentBytes = File.ReadAllBytes(targetPath);
            if (!currentBytes.SequenceEqual(expectedBytes))
                throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryIdentityMismatch,
                    $"CSV asset '{fileName}' changed after the partial create began. Recovery will not overwrite the saved asset.",
                    projectId, source.DataSourceId);
        }
    }

    private static bool HasExactMembership(ProjectReferences references, string sourceId, string groupName) =>
        references.TestDataSources.Any(group => group.GroupName == groupName &&
            group.Collection.Contains(sourceId, StringComparer.Ordinal));

    private static IReadOnlyList<string> GetMemberships(ProjectReferences references, string sourceId) =>
        references.TestDataSources.Where(group => group.Collection.Contains(sourceId, StringComparer.Ordinal))
            .Select(group => group.GroupName).ToArray();

    private static void ValidateRecoveredSourceIdentity(TestDataSource saved, TestDataSource requested, string projectId)
    {
        var savedCsv = saved.MetaData as CsvDataSourceConfiguration;
        var requestedCsv = requested.MetaData as CsvDataSourceConfiguration;
        var sameTargetFile = savedCsv == null && requestedCsv == null ||
            savedCsv != null && requestedCsv != null &&
            (OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase.Equals(savedCsv.TargetFile, requestedCsv.TargetFile)
                : StringComparer.Ordinal.Equals(savedCsv.TargetFile, requestedCsv.TargetFile));
        if (saved.DataSourceId != requested.DataSourceId || saved.DataSource != requested.DataSource ||
            !string.Equals(saved.Name, requested.Name, StringComparison.Ordinal) ||
            !string.Equals(saved.MetaData.TargetTypeName, requested.MetaData.TargetTypeName, StringComparison.Ordinal) ||
            !string.Equals(saved.ScriptFile, requested.ScriptFile, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            !sameTargetFile)
            throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryIdentityMismatch,
                "The saved source metadata does not match the exact pending create identity and asset target.",
                projectId, requested.DataSourceId);
    }

    private static bool IsCsvAssetShared(Snapshot snapshot, string sourceId, string targetFile)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return snapshot.AllSources.Values.Any(source => source.DataSourceId != sourceId &&
            source.MetaData is CsvDataSourceConfiguration csv && comparer.Equals(csv.TargetFile, targetFile));
    }

    private static bool PathsEqual(string? left, string? right)
    {
        if (left == null || right == null) return left == right;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private async Task<Type> RequireTargetTypeWithinWriteAsync(string projectId, Version version, string targetTypeName,
        CancellationToken cancellationToken)
    {
        var type = await dataModelService.ResolveTypeWithinWriteAsync(projectId, version, targetTypeName, cancellationToken)
            .ConfigureAwait(false);
        if (type == null || !type.IsClass || type.IsAbstract)
            throw Failure(AutomationProjectManagementErrorCode.UnknownDataSourceTargetType,
                $"Target type '{targetTypeName}' is not a concrete project data-model class in version '{version}'. Add or repair the type first.",
                projectId, targetTypeName);
        return type;
    }

    private static void ValidateCsvTargetType(TestDataSource source, Type resolvedType, string projectId)
    {
        if (source.DataSource == DataSource.CsvFile &&
            (!resolvedType.IsClass || resolvedType.IsAbstract || resolvedType.GetConstructor(Type.EmptyTypes) == null))
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSourceTargetType,
                $"CSV target type '{source.MetaData.TargetTypeName}' must be a non-abstract class with a public parameterless constructor because IDataReader.GetAllRowsAs<T> creates rows using that constraint.",
                projectId, source.MetaData.TargetTypeName);
    }

    private static string GenerateScript(TestDataSource source, Type? resolvedType)
    {
        var target = resolvedType?.FullName ?? source.MetaData.TargetTypeName;
        if (!target.Contains('.')) target = "global::" + target;
        else target = "global::" + target;
        if (source.DataSource == DataSource.Code)
            return $"using System.Collections.Generic;{Environment.NewLine}{Environment.NewLine}IEnumerable<{target}> GetDataRows(){Environment.NewLine}{{{Environment.NewLine}    yield break;{Environment.NewLine}}}{Environment.NewLine}";
        return $"using System.Collections.Generic;{Environment.NewLine}using Pixel.Automation.Core.Interfaces;{Environment.NewLine}using Pixel.Automation.Core.TestData;{Environment.NewLine}{Environment.NewLine}IEnumerable<{target}> GetDataRows(TestDataSource dataSource, IDataReader dataReader){Environment.NewLine}{{{Environment.NewLine}    dataReader.Initialize(dataSource.MetaData);{Environment.NewLine}    return dataReader.GetAllRowsAs<{target}>();{Environment.NewLine}}}{Environment.NewLine}";
    }

    private void WriteAssets(AutomationProject project, VersionInfo info, TestDataSource source,
        string scriptContent, string? csvContent)
    {
        var dataDirectory = DataDirectory(project, info);
        Directory.CreateDirectory(dataDirectory);
        var scriptPath = ResolveAssetPath(project, info, source.ScriptFile, project.ProjectId);
        Directory.CreateDirectory(Path.GetDirectoryName(scriptPath)!);
        if (!File.Exists(scriptPath)) File.WriteAllText(scriptPath, scriptContent);
        if (source.MetaData is CsvDataSourceConfiguration csv)
        {
            var csvPath = ResolveCsvAssetPath(project, info, csv.TargetFile, project.ProjectId);
            if (!File.Exists(csvPath)) File.WriteAllText(csvPath, csvContent ?? string.Empty);
        }
        var metadataPath = MetadataPath(project, info, source.DataSourceId);
        if (!File.Exists(metadataPath))
            serializer.Serialize(metadataPath, source);
        else
            ValidateRecoveredSourceIdentity(serializer.Deserialize<TestDataSource>(metadataPath), source, project.ProjectId);
    }

    private async Task<IReferenceManager> CreateReferenceManagerAsync(AutomationProject project, VersionInfo info,
        ProjectReferences references)
    {
        var fileSystem = new ProjectFileSystem(serializer, settings);
        fileSystem.Initialize(project, info);
        // The awaited factory avoids the legacy fire-and-forget default snapshot upload.
        var manager = await referenceManagerFactory.CreateReferenceManagerForProjectCreationAsync(project.ProjectId,
            info.ToString(), fileSystem).ConfigureAwait(false);
        manager.SetProjectReferences(CloneReferences(references));
        return manager;
    }

    private IProjectAssetsDataManager CreateAssets(AutomationProject project, VersionInfo info)
    {
        var fileSystem = new ProjectFileSystem(serializer, settings);
        fileSystem.Initialize(project, info);
        return assetsFactory.CreateProjectAssetsDataManager(project, info, fileSystem);
    }

    private PendingDataSourceCreate? LoadCreateRecovery(AutomationProject project, VersionInfo info,
        AutomationProjectDataSourceCreateRequest request, string projectId)
    {
        if (request.RecoverySourceId == null) return null;
        ValidateId(request.RecoverySourceId, projectId);
        var markerPath = CreateMarkerPath(project, info, request.RecoverySourceId);
        if (!File.Exists(markerPath))
            throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryNotFound,
                $"No pending data-source create exists for recoverySourceId '{request.RecoverySourceId}'.", projectId, request.RecoverySourceId);
        var marker = serializer.Deserialize<PendingDataSourceCreate>(markerPath);
        if (marker.ProjectId != projectId || marker.Version != info.ToString() || marker.DataSourceId != request.RecoverySourceId ||
            marker.Source.DataSource != request.DataSource || !string.Equals(marker.Source.Name, request.Name.Trim(), StringComparison.Ordinal) ||
            !string.Equals(marker.Source.MetaData.TargetTypeName, request.TargetTypeName.Trim(), StringComparison.Ordinal) ||
            request.GroupName != null && !string.Equals(marker.GroupName, request.GroupName.Trim(), StringComparison.Ordinal) ||
            request.ScriptContent != null && !string.Equals(marker.ScriptContent, request.ScriptContent, StringComparison.Ordinal) ||
            request.CsvContent != null && !string.Equals(marker.CsvContent, request.CsvContent, StringComparison.Ordinal) ||
            marker.Source.MetaData is CsvDataSourceConfiguration savedCsv &&
            (request.CsvFileName != null && !string.Equals(savedCsv.TargetFile, request.CsvFileName, StringComparison.Ordinal) ||
             request.HasHeader.HasValue && savedCsv.HasHeader != request.HasHeader.Value ||
             request.Delimiter.HasValue && savedCsv.Delimiter != request.Delimiter.Value))
            throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryIdentityMismatch,
                "The recovery marker does not match this project, version, source ID, name, target type, or supplied configuration.",
                projectId, request.RecoverySourceId);
        return marker;
    }

    private void SaveCreateRecovery(AutomationProject project, VersionInfo info, PendingDataSourceCreate marker)
    {
        var markerPath = CreateMarkerPath(project, info, marker.DataSourceId);
        Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
        serializer.Serialize(markerPath, marker);
    }

    private void DeleteCreateRecovery(AutomationProject project, VersionInfo info, string sourceId)
    {
        var path = CreateMarkerPath(project, info, sourceId);
        if (File.Exists(path)) File.Delete(path);
    }

    private string CreateMarkerPath(AutomationProject project, VersionInfo info, string sourceId) =>
        Path.Combine(applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info), CreateMarkerPrefix + sourceId + CreateMarkerSuffix);

    private PendingDataSourceDelete? LoadDeleteRecovery(AutomationProject project, VersionInfo info,
        string sourceId, string projectId, bool recoveryRequested)
    {
        var path = DeleteMarkerPath(project, info, sourceId);
        if (!File.Exists(path))
        {
            if (recoveryRequested)
                throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryNotFound,
                    $"No pending data-source delete exists for recoverySourceId '{sourceId}'.", projectId, sourceId);
            return null;
        }
        if (!recoveryRequested)
            throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryRequired,
                $"Data source '{sourceId}' has a pending partial delete. Retry with recoverySourceId '{sourceId}'.", projectId, sourceId);
        var marker = serializer.Deserialize<PendingDataSourceDelete>(path);
        if (marker.ProjectId != projectId || marker.Version != info.ToString() || marker.DataSourceId != sourceId ||
            marker.Source.DataSourceId != sourceId)
            throw Failure(AutomationProjectManagementErrorCode.DataSourceRecoveryIdentityMismatch,
                "The pending delete marker does not match this project, version, and source ID.", projectId, sourceId);
        return marker;
    }

    private bool HasDeleteRecoveryMarker(AutomationProject project, VersionInfo info, string sourceId)
    {
        if (!File.Exists(DeleteMarkerPath(project, info, sourceId))) return false;
        return LoadDeleteRecovery(project, info, sourceId, project.ProjectId, recoveryRequested: true) != null;
    }

    private void SaveDeleteRecovery(AutomationProject project, VersionInfo info, PendingDataSourceDelete marker)
    {
        var path = DeleteMarkerPath(project, info, marker.DataSourceId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        serializer.Serialize(path, marker);
    }

    private void DeleteDeleteRecovery(AutomationProject project, VersionInfo info, string sourceId)
    {
        var path = DeleteMarkerPath(project, info, sourceId);
        if (File.Exists(path)) File.Delete(path);
    }

    private string DeleteMarkerPath(AutomationProject project, VersionInfo info, string sourceId) =>
        Path.Combine(applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info),
            DeleteMarkerPrefix + sourceId + DeleteMarkerSuffix);

    private string MetadataPath(AutomationProject project, VersionInfo info, string sourceId) =>
        Path.Combine(DataDirectory(project, info), sourceId + ".dat");

    private string DataDirectory(AutomationProject project, VersionInfo info) =>
        Path.Combine(applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info), Constants.TestDataDirectory);

    private string RelativeScriptPath(AutomationProject project, VersionInfo info, string id) =>
        Path.GetRelativePath(applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info),
            Path.Combine(DataDirectory(project, info), id + ".csx")).Replace('\\', '/');

    private string ResolveAssetPath(AutomationProject project, VersionInfo info, string relativeAsset, string? projectId = null)
    {
        if (string.IsNullOrWhiteSpace(relativeAsset) || Path.IsPathRooted(relativeAsset))
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                "Data-source asset names must be relative to the project TestData directory.", projectId ?? project.ProjectId, relativeAsset);
        var root = Path.GetFullPath(DataDirectory(project, info));
        var fullPath = Path.GetFullPath(Path.Combine(applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info), relativeAsset));
        if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                "Data-source asset paths must remain inside the project's TestData directory.", projectId ?? project.ProjectId, relativeAsset);
        return fullPath;
    }

    private string? TryResolveAssetPath(AutomationProject project, VersionInfo info, string relativeAsset)
    {
        try { return ResolveAssetPath(project, info, relativeAsset); }
        catch { return null; }
    }

    private string ResolveCsvAssetPath(AutomationProject project, VersionInfo info, string fileName, string? projectId = null)
    {
        var validatedName = ValidateCsvFileName(fileName, projectId ?? project.ProjectId);
        return Path.Combine(DataDirectory(project, info), validatedName);
    }

    private string? TryResolveCsvAssetPath(AutomationProject project, VersionInfo info, string fileName)
    {
        try { return ResolveCsvAssetPath(project, info, fileName); }
        catch { return null; }
    }

    private string GetRevision(string projectId, VersionInfo info, Snapshot snapshot)
    {
        var sources = snapshot.Sources.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => serializer.Serialize(pair.Value));
        var bytes = Encoding.UTF8.GetBytes(projectDataManager.GetProjectVersionRevision(projectId, info) + "\0" +
            serializer.Serialize(snapshot.References) + "\0" + string.Join("\0", sources));
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private async Task<string> GetRevisionAfterFailureAsync(AutomationProject project, VersionInfo info,
        Snapshot fallbackSnapshot)
    {
        try
        {
            var currentSnapshot = await ReadSnapshotAsync(project, info, CancellationToken.None).ConfigureAwait(false);
            return GetRevision(project.ProjectId, info, currentSnapshot);
        }
        catch (Exception readException)
        {
            logger.Warning(readException,
                "Could not read the current data-source snapshot after a partial write for project {ProjectId} version {ProjectVersion}",
                project.ProjectId, info.Version);
            return GetRevision(project.ProjectId, info, fallbackSnapshot);
        }
    }

    private static ProjectReferences CloneReferences(ProjectReferences source) => new()
    {
        EditorReferences = (EditorReferences)source.EditorReferences.Clone(),
        ControlReferences = source.ControlReferences.Select(reference => new ControlReference(reference.ApplicationId, reference.ControlId, reference.Version)).ToList(),
        PrefabReferences = source.PrefabReferences.ToList(),
        Fixtures = source.Fixtures.ToList(),
        TestDataSources = CloneGroups(source.TestDataSources)
    };

    private static Pixel.Automation.Core.Models.GroupedCollection<string> CloneGroups(
        Pixel.Automation.Core.Models.GroupedCollection<string> groups)
    {
        var clone = new Pixel.Automation.Core.Models.GroupedCollection<string>();
        foreach (var group in groups)
            clone.Add(new Pixel.Automation.Core.Models.KeyCollectionPair<string>(group.GroupName)
            {
                Collection = group.Collection.ToList()
            });
        return clone;
    }

    private (AutomationProject Project, VersionInfo VersionInfo) Resolve(string projectId, Version version)
    {
        try { _ = catalog.GetProjectVersion(projectId, version); }
        catch (AutomationProjectCatalogException exception)
        {
            throw Failure(exception.Code == AutomationProjectCatalogErrorCode.UnknownProject
                ? AutomationProjectManagementErrorCode.UnknownProject : AutomationProjectManagementErrorCode.UnknownVersion,
                exception.Message, projectId, innerException: exception);
        }
        catch (ArgumentException exception)
        {
            throw Failure(AutomationProjectManagementErrorCode.InvalidProjectId, exception.Message, projectId, innerException: exception);
        }
        var project = projectDataManager.GetProjectById(projectId);
        var info = project?.AvailableVersions.SingleOrDefault(candidate => candidate.Version.Equals(version));
        if (project == null || info == null)
            throw Failure(project == null ? AutomationProjectManagementErrorCode.UnknownProject : AutomationProjectManagementErrorCode.UnknownVersion,
                $"Project '{projectId}' or exact version '{version}' was not found.", projectId);
        return (project, info);
    }

    private static bool IsBuiltInEmptyType(string name) => name is "EmptyModel" or "Pixel.Automation.Core.TestData.EmptyModel";
    private static void EnsureEditable(VersionInfo versionInfo, string projectId, Version version)
    {
        if (!versionInfo.IsActive || versionInfo.IsPublished)
            throw Failure(AutomationProjectManagementErrorCode.PublishedVersionNotEditable,
                $"Published or inactive project version '{version}' cannot be changed.", projectId);
    }

    private static TestDataSource CloneSource(TestDataSource source) => new()
    {
        DataSourceId = source.DataSourceId,
        Name = source.Name,
        ScriptFile = source.ScriptFile,
        DataSource = source.DataSource,
        IsDeleted = source.IsDeleted,
        MetaData = source.MetaData is CsvDataSourceConfiguration csv
            ? new CsvDataSourceConfiguration { TargetTypeName = csv.TargetTypeName, TargetFile = csv.TargetFile, HasHeader = csv.HasHeader, Delimiter = csv.Delimiter }
            : new DataSourceConfiguration { TargetTypeName = source.MetaData.TargetTypeName }
    };

    private static void ValidateSource(TestDataSource source, string projectId)
    {
        ValidateId(source.DataSourceId, projectId);
        ValidateName(source.Name, projectId);
        ValidateTargetTypeName(source.MetaData?.TargetTypeName ?? string.Empty, projectId);
        if (source.DataSource == DataSource.CsvFile && source.MetaData is CsvDataSourceConfiguration csv)
            ValidateCsvFileName(csv.TargetFile, projectId);
        else if (source.DataSource == DataSource.Code && source.MetaData is not CsvDataSourceConfiguration)
        {
            // The common metadata contract is sufficient for a coded source.
        }
        else
        {
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource, "Data-source kind and configuration do not agree.", projectId, source.DataSourceId);
        }
    }

    private static void EnsureUniqueName(string name, IEnumerable<TestDataSource> sources, string? excludeId, string projectId)
    {
        if (sources.Any(source => source.DataSourceId != excludeId && source.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw Failure(AutomationProjectManagementErrorCode.DuplicateDataSourceName,
                $"A data source named '{name}' already exists in this project version.", projectId);
    }

    private static void ValidateDataSourceKind(DataSource kind, string projectId)
    {
        if (kind is not DataSource.Code and not DataSource.CsvFile)
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource, "Data-source kind must be Code or CsvFile.", projectId);
    }

    private static void ValidateName(string name, string projectId)
    {
        if (string.IsNullOrWhiteSpace(name) || !string.Equals(name, name.Trim(), StringComparison.Ordinal))
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                "Data-source name must contain non-whitespace text without leading or trailing spaces.", projectId);
    }

    private static void ValidateTargetTypeName(string name, string projectId)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\'))
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSourceTargetType,
                "A valid target type name is required.", projectId, name);
    }

    private static string ValidateCsvFileName(string fileName, string projectId)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.IsPathRooted(fileName) || fileName is "." or ".." ||
            fileName.IndexOfAny(new[] { '/', '\\', Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0 ||
            fileName.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*', '\0' }) >= 0 ||
            fileName.EndsWith('.') || fileName.EndsWith(' ') || !fileName.IsNormalized(NormalizationForm.FormC) ||
            !Path.GetExtension(fileName).Equals(".csv", StringComparison.OrdinalIgnoreCase) ||
            IsReservedFileName(Path.GetFileNameWithoutExtension(fileName)))
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                "CSV files must use a project-scoped relative .csv file name without path separators.", projectId, fileName);
        return fileName;
    }

    private static bool IsReservedFileName(string fileName)
    {
        var baseName = fileName.TrimEnd(' ', '.');
        return baseName.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            baseName.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            baseName.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            baseName.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            baseName.Equals("CLOCK$", StringComparison.OrdinalIgnoreCase) ||
            baseName.Length == 4 && (baseName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                baseName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && baseName[3] is >= '1' and <= '9';
    }

    private static char ValidateDelimiter(char delimiter, string projectId)
    {
        if (delimiter is '\r' or '\n' or '\0' or '"')
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource, "CSV delimiter must be a printable single character.", projectId);
        return delimiter;
    }

    private static void ValidateGroupName(string groupName, string projectId)
    {
        if (string.IsNullOrWhiteSpace(groupName) || groupName != groupName.Trim() || groupName.Contains('/') || groupName.Contains('\\'))
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSourceGroup,
                "Group name must contain non-whitespace text without path separators or surrounding whitespace.", projectId, groupName);
    }

    private static void ValidateId(string id, string projectId)
    {
        if (string.IsNullOrWhiteSpace(id) || Path.IsPathRooted(id) || id is "." or ".." ||
            id.IndexOfAny(new[] { '/', '\\', Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0 ||
            id.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*' }) >= 0)
            throw Failure(AutomationProjectManagementErrorCode.InvalidDataSource,
                "Data-source ID must be a single safe identifier.", projectId, id);
    }

    private static async Task RestoreFileAsync(string path, byte[]? bytes)
    {
        if (bytes == null)
        {
            if (File.Exists(path)) File.Delete(path);
        }
        else
        {
            await File.WriteAllBytesAsync(path, bytes, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static Activity? StartActivity(string name, string projectId, Version version, string? sourceId)
    {
        var activity = Telemetry.DefaultSource?.StartActivity(name, ActivityKind.Internal);
        activity?.SetTag("ProjectId", projectId);
        activity?.SetTag("ProjectVersion", version.ToString());
        activity?.SetTag("DataSourceId", sourceId);
        return activity;
    }

    private static AutomationProjectManagementException UnknownDataSource(string projectId, Version version, string sourceId) =>
        Failure(AutomationProjectManagementErrorCode.UnknownDataSource,
            $"Data source '{sourceId}' does not belong to project '{projectId}' version '{version}'.", projectId, sourceId);

    private static AutomationProjectManagementException Failure(AutomationProjectManagementErrorCode code, string message,
        string projectId, string? entityId = null, Exception? innerException = null, string? currentRevision = null) =>
        new(code, message, projectId, innerException, entityId, currentRevision);

    private sealed record Snapshot(ProjectReferences References, Dictionary<string, TestDataSource> Sources,
        Dictionary<string, TestDataSource> AllSources, string? Warning = null);

    private sealed class PendingDataSourceDelete
    {
        public PendingDataSourceDelete() { }

        public PendingDataSourceDelete(string projectId, string version, string dataSourceId,
            string baseRevision, TestDataSource source)
        {
            ProjectId = projectId;
            Version = version;
            DataSourceId = dataSourceId;
            BaseRevision = baseRevision;
            Source = source;
        }

        public string ProjectId { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string DataSourceId { get; set; } = string.Empty;
        public string BaseRevision { get; set; } = string.Empty;
        public TestDataSource Source { get; set; } = new();
    }

    private sealed class PendingDataSourceCreate
    {
        public PendingDataSourceCreate() { }
        public PendingDataSourceCreate(string dataSourceId, string projectId, string version, string baseRevision,
            TestDataSource source, string groupName, string scriptContent, string? csvContent)
        {
            DataSourceId = dataSourceId;
            ProjectId = projectId;
            Version = version;
            BaseRevision = baseRevision;
            Source = source;
            GroupName = groupName;
            ScriptContent = scriptContent;
            CsvContent = csvContent;
        }
        public string DataSourceId { get; set; } = string.Empty;
        public string ProjectId { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string BaseRevision { get; set; } = string.Empty;
        public TestDataSource Source { get; set; } = new();
        public string GroupName { get; set; } = string.Empty;
        public string ScriptContent { get; set; } = string.Empty;
        public string? CsvContent { get; set; }
    }
}
