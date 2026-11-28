#nullable enable
using Microsoft.CodeAnalysis.Scripting;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Reference.Manager;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Scripting.Editor.Core.Contracts;
using Serilog;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;

namespace Pixel.Automation.Projects;

public sealed record AutomationProjectDataModelFile(string FileName, string Content, bool Create = false);
public sealed record AutomationProjectDataModelFileSummary(string FileName, string Revision);
public sealed record AutomationProjectDataModelFileList(string ProjectId, string Version, string Revision,
    IReadOnlyList<AutomationProjectDataModelFileSummary> Files, string? PendingRecoveryId = null, string? Warning = null);
public sealed record AutomationProjectDataModelImpact(IReadOnlyList<string> BreakingChanges,
    IReadOnlyList<string> AffectedDataSources, IReadOnlyList<string> AffectedTestCases,
    IReadOnlyList<string> UncheckedDependents);
public sealed record AutomationProjectDataModelWriteResult(string ProjectId, string Version, string Revision,
    IReadOnlyList<string> Files, AutomationProjectDataModelImpact Impact, string? Warning = null);
public sealed record AutomationProjectPublishModel(string AssemblyName, byte[] AssemblyBytes,
    IReadOnlyList<string> UnresolvedDataSources, IReadOnlyList<string> UncheckedDependents);
public sealed record AutomationProjectDataModelFileResult(string ProjectId, string Version, string FileName,
    string Revision, string Content, string? PendingRecoveryId = null, string? Warning = null);
public sealed class AutomationProjectPendingDataModelWrite
{
    public AutomationProjectPendingDataModelWrite()
    {
        RecoveryId = string.Empty;
        ProjectId = string.Empty;
        Version = string.Empty;
        BaseRevision = string.Empty;
        OriginalFileBytes = new Dictionary<string, string?>();
        CandidateFiles = new Dictionary<string, string>();
        Impact = new AutomationProjectDataModelImpact(Array.Empty<string>(), Array.Empty<string>(),
            Array.Empty<string>(), Array.Empty<string>());
    }

    public AutomationProjectPendingDataModelWrite(string recoveryId, string projectId, string version,
        string baseRevision, Dictionary<string, string?> originalFileBytes, Dictionary<string, string> candidateFiles,
        bool allowBreakingChanges, AutomationProjectDataModelImpact impact)
    {
        RecoveryId = recoveryId;
        ProjectId = projectId;
        Version = version;
        BaseRevision = baseRevision;
        OriginalFileBytes = originalFileBytes;
        CandidateFiles = candidateFiles;
        AllowBreakingChanges = allowBreakingChanges;
        Impact = impact;
    }

    public string RecoveryId { get; set; }
    public string ProjectId { get; set; }
    public string Version { get; set; }
    public string BaseRevision { get; set; }
    public Dictionary<string, string?> OriginalFileBytes { get; set; }
    public Dictionary<string, string> CandidateFiles { get; set; }
    public bool AllowBreakingChanges { get; set; }
    public AutomationProjectDataModelImpact Impact { get; set; }
}

public interface IAutomationProjectDataModelService
{
    Task<AutomationProjectDataModelFileList> ListFilesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectDataModelFileResult> GetFileAsync(string projectId, Version version, string fileName,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectDataModelWriteResult> AddFilesAsync(string projectId, Version version, string expectedRevision,
        IReadOnlyList<AutomationProjectDataModelFile> files, bool allowBreakingChanges = false,
        CancellationToken cancellationToken = default, Func<Task>? validateBeforeWrite = null);
    Task<AutomationProjectDataModelWriteResult> UpdateFilesAsync(string projectId, Version version, string expectedRevision,
        IReadOnlyList<AutomationProjectDataModelFile> files, bool allowBreakingChanges = false,
        CancellationToken cancellationToken = default, Func<Task>? validateBeforeWrite = null);
    Task<AutomationProjectDataModelWriteResult> ReconcilePendingWriteAsync(string projectId, Version version,
        string recoveryId, CancellationToken cancellationToken = default, Func<Task>? validateBeforeWrite = null);
    Task<Type?> ResolveTypeAsync(string projectId, Version version, string typeName,
        CancellationToken cancellationToken = default);
    /// <summary>Resolves against committed source and reference files while the caller holds the shared version coordinator.</summary>
    Task<Type?> ResolveTypeWithinWriteAsync(string projectId, Version version, string typeName,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectPublishModel> CompileForPublishWithinWriteAsync(string projectId, Version version,
        ProjectReferences references, CancellationToken cancellationToken = default);
}

/// <summary>Stages, compiles, and persists C# data-model source for exact project versions.</summary>
public sealed class AutomationProjectDataModelService : IAutomationProjectDataModelService
{
    private const string ProjectName = "AutomationDataModel";
    private static readonly StringComparer FileNameComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private readonly IAutomationProjectCatalog catalog;
    private readonly IProjectDataManager projectDataManager;
    private readonly IWorkspaceManagerFactory workspaceManagerFactory;
    private readonly IApplicationFileSystem applicationFileSystem;
    private readonly ISerializer serializer;
    private readonly ApplicationSettings settings;
    private readonly IAutomationProjectWriteCoordinator coordinator;
    private readonly ILogger logger = Log.ForContext<AutomationProjectDataModelService>();
    private readonly Dictionary<string, CachedBuild> builds = new(StringComparer.Ordinal);
    private readonly object buildGate = new();

    public AutomationProjectDataModelService(IAutomationProjectCatalog catalog, IProjectDataManager projectDataManager,
        IWorkspaceManagerFactory workspaceManagerFactory,
        IApplicationFileSystem applicationFileSystem, ISerializer serializer, ApplicationSettings settings,
        IAutomationProjectWriteCoordinator coordinator)
    {
        this.catalog = catalog;
        this.projectDataManager = projectDataManager;
        this.workspaceManagerFactory = workspaceManagerFactory;
        this.applicationFileSystem = applicationFileSystem;
        this.serializer = serializer;
        this.settings = settings;
        this.coordinator = coordinator;
    }

    public Task<AutomationProjectDataModelFileList> ListFilesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default) => coordinator.ExecuteAsync(projectId, version, async () =>
    {
        var (project, versionInfo, fileSystem) = Resolve(projectId, version);
        var pending = await DownloadSourcesAsync(project, versionInfo, fileSystem, cancellationToken).ConfigureAwait(false);
        var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
        var sources = ReadSources(fileSystem.DataModelDirectory);
        var revision = CreateRevision(projectId, versionInfo, references, sources);
        return new AutomationProjectDataModelFileList(projectId, version.ToString(), revision,
            sources.Select(source => new AutomationProjectDataModelFileSummary(source.Key,
                Hash(source.Value))).ToArray(), pending?.RecoveryId,
            pending == null ? null : $"Remote persistence for batch '{pending.RecoveryId}' may be partial. These are the preserved local files; call reconcile_automation_data_model_files with this recovery ID before further writes or type resolution.");
    }, cancellationToken);

    public Task<AutomationProjectDataModelFileResult> GetFileAsync(string projectId, Version version,
        string fileName, CancellationToken cancellationToken = default) => coordinator.ExecuteAsync(projectId, version, async () =>
    {
        ValidateFileName(fileName, projectId);
        var (project, versionInfo, fileSystem) = Resolve(projectId, version);
        var pending = await DownloadSourcesAsync(project, versionInfo, fileSystem, cancellationToken).ConfigureAwait(false);
        var path = Path.Combine(fileSystem.DataModelDirectory, fileName);
        if (!File.Exists(path))
            throw ManagementFailure(AutomationProjectManagementErrorCode.UnknownDataModelFile,
                $"Data-model file '{fileName}' does not exist in project '{projectId}' version '{version}'.", projectId, fileName);
        var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
        var sources = ReadSources(fileSystem.DataModelDirectory);
        return new AutomationProjectDataModelFileResult(projectId, version.ToString(), fileName,
            CreateRevision(projectId, versionInfo, references, sources), File.ReadAllText(path), pending?.RecoveryId,
            pending == null ? null : $"Remote persistence for batch '{pending.RecoveryId}' may be partial. This is the preserved local file; reconcile that exact batch before further writes or type resolution.");
    }, cancellationToken);

    public Task<AutomationProjectDataModelWriteResult> AddFilesAsync(string projectId, Version version,
        string expectedRevision, IReadOnlyList<AutomationProjectDataModelFile> files,
        bool allowBreakingChanges = false, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null) => WriteFilesAsync(projectId, version, expectedRevision, files,
            add: true, allowBreakingChanges, cancellationToken, validateBeforeWrite);

    public Task<AutomationProjectDataModelWriteResult> UpdateFilesAsync(string projectId, Version version,
        string expectedRevision, IReadOnlyList<AutomationProjectDataModelFile> files,
        bool allowBreakingChanges = false, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null) => WriteFilesAsync(projectId, version, expectedRevision, files,
            add: false, allowBreakingChanges, cancellationToken, validateBeforeWrite);

    public Task<AutomationProjectDataModelWriteResult> ReconcilePendingWriteAsync(string projectId, Version version,
        string recoveryId, CancellationToken cancellationToken = default, Func<Task>? validateBeforeWrite = null) =>
        coordinator.ExecuteAsync(projectId, version, async () =>
        {
            if (settings.IsOfflineMode)
                throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelReconciliationRequired,
                    "The pending batch was created in service-backed mode. Reconciliation requires the service connection; the preserved local version has not been replaced.",
                    projectId, recoveryId);
            var (project, versionInfo, fileSystem) = Resolve(projectId, version);
            if (!versionInfo.IsActive)
                throw ManagementFailure(AutomationProjectManagementErrorCode.PublishedVersionNotEditable,
                    $"Published version '{version}' cannot be changed.", projectId);
            var pendingWrite = ReadPendingWrite(fileSystem) ??
                throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelRecoveryNotFound,
                    $"No pending data-model batch exists for project '{projectId}' version '{version}'.", projectId, recoveryId);
            EnsurePendingIdentity(pendingWrite, projectId, version);
            if (!string.Equals(pendingWrite.RecoveryId, recoveryId, StringComparison.Ordinal))
                throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelRecoveryNotFound,
                    $"Recovery ID '{recoveryId}' does not match the pending batch for this version.", projectId, recoveryId);

            await DownloadSourcesAsync(project, versionInfo, fileSystem, cancellationToken).ConfigureAwait(false);
            var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
            var current = ReadSources(fileSystem.DataModelDirectory);
            var currentRevision = CreateRevision(projectId, versionInfo, references, current);
            if (!string.Equals(pendingWrite.BaseRevision, currentRevision, StringComparison.Ordinal))
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.RevisionConflict,
                    "The preserved local source or reference snapshot changed after the remote batch failed. Restore that base snapshot before replaying the batch.",
                    projectId, entityId: recoveryId, currentRevision: currentRevision);

            var candidate = new Dictionary<string, string>(current, FileNameComparer);
            foreach (var file in pendingWrite.CandidateFiles)
            {
                ValidateFileName(file.Key, projectId);
                candidate[file.Key] = file.Value;
            }
            if (validateBeforeWrite != null) await validateBeforeWrite().ConfigureAwait(false);
            var codeReferences = references.EditorReferences.GetCodeEditorReferences().ToArray();
            CompiledModel? candidateModel = null;
            try
            {
                candidateModel = Compile(project, candidate, codeReferences, projectId);
                var baselineModel = TryCompile(project, current, codeReferences, projectId, includeDiagnostics: false);
                AutomationProjectDataModelImpact impact;
                try
                {
                    impact = CompareModelSurface(baselineModel?.Assembly, candidateModel.Assembly, project,
                        versionInfo, fileSystem);
                }
                finally
                {
                    baselineModel?.Unload();
                }
                if (impact.BreakingChanges.Count > 0 && !pendingWrite.AllowBreakingChanges)
                    throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelRecoveryStateInvalid,
                        "The stored batch no longer passes its original compatibility decision. Manual reconciliation is required.",
                        projectId, recoveryId, impact, currentRevision);

                var attemptedFiles = new List<string>();
                var persistedFiles = new List<string>();
                try
                {
                    foreach (var file in pendingWrite.CandidateFiles)
                    {
                        var path = Path.Combine(fileSystem.DataModelDirectory, file.Key);
                        await File.WriteAllTextAsync(path, file.Value, cancellationToken).ConfigureAwait(false);
                        attemptedFiles.Add(file.Key);
                        await projectDataManager.AddOrUpdateDataFileAsync(project, versionInfo, path, project.ProjectId).ConfigureAwait(false);
                        persistedFiles.Add(file.Key);
                    }
                }
                catch (Exception exception)
                {
                    RestoreOriginalFiles(pendingWrite, fileSystem.DataModelDirectory);
                    logger.Error(exception, "Data-model recovery {RecoveryId} partially failed for project {ProjectId} version {ProjectVersion}; accepted files {@Files}",
                        recoveryId, projectId, version, persistedFiles);
                    throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelPersistencePartialFailure,
                        $"Recovery '{recoveryId}' uploaded files [{string.Join(", ", persistedFiles)}], but failed while processing [{string.Join(", ", attemptedFiles.Except(persistedFiles, FileNameComparer))}]. Local source bytes were restored and the durable marker remains. Retry reconcile_automation_data_model_files with the same recovery ID. Cause: {exception.Message}",
                        projectId, recoveryId, impact, currentRevision, exception);
                }

                var saved = ReadSources(fileSystem.DataModelDirectory);
                var savedRevision = CreateRevision(projectId, versionInfo, references, saved);
                string? warning = null;
                try
                {
                    DeletePendingWrite(fileSystem);
                }
                catch (Exception exception)
                {
                    warning = $"All files in recovery '{recoveryId}' were uploaded, but its marker could not be removed. Retry reconciliation with the same ID.";
                    logger.Warning(exception, "Recovered data-model batch {RecoveryId} but could not remove its marker", recoveryId);
                }

                var key = $"{projectId}\0{version}";
                CachedBuild? oldBuild;
                lock (buildGate)
                {
                    builds.TryGetValue(key, out oldBuild);
                    builds[key] = new CachedBuild(CreateFingerprint(saved, codeReferences), candidateModel);
                    candidateModel = null;
                }
                oldBuild?.Model.Unload();
                logger.Information("Reconciled data-model batch {RecoveryId} for project {ProjectId} version {ProjectVersion}",
                    recoveryId, projectId, version);
                return new AutomationProjectDataModelWriteResult(projectId, version.ToString(), savedRevision,
                    pendingWrite.CandidateFiles.Keys.ToArray(), impact, warning);
            }
            finally
            {
                candidateModel?.Unload();
            }
        }, cancellationToken);

    public Task<Type?> ResolveTypeAsync(string projectId, Version version, string typeName,
        CancellationToken cancellationToken = default) => coordinator.ExecuteAsync(projectId, version,
            () => ResolveTypeWithinWriteAsync(projectId, version, typeName, cancellationToken), cancellationToken);

    public async Task<Type?> ResolveTypeWithinWriteAsync(string projectId, Version version, string typeName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        var (project, versionInfo, fileSystem) = Resolve(projectId, version);
        var pending = await DownloadSourcesAsync(project, versionInfo, fileSystem, cancellationToken).ConfigureAwait(false);
        if (pending != null)
            throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelReconciliationRequired,
                $"Data-model batch '{pending.RecoveryId}' may be partially persisted remotely. Reconcile that exact batch before resolving types.", projectId, pending.RecoveryId);
        var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
        var sources = ReadSources(fileSystem.DataModelDirectory);
        var fingerprint = CreateFingerprint(sources, references.EditorReferences.GetCodeEditorReferences());
        var assembly = GetOrCompile(project, versionInfo, sources, references.EditorReferences.GetCodeEditorReferences(), fingerprint, projectId).Assembly;
        return assembly.GetType(typeName, throwOnError: false, ignoreCase: false) ??
            assembly.GetTypes().FirstOrDefault(candidate => candidate.Name == typeName);
    }

    public async Task<AutomationProjectPublishModel> CompileForPublishWithinWriteAsync(string projectId, Version version,
        ProjectReferences references, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(references);
        var (project, versionInfo, fileSystem) = Resolve(projectId, version);
        if (ReadPendingWrite(fileSystem) is { } pending)
            throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelReconciliationRequired,
                $"Data-model batch '{pending.RecoveryId}' has incomplete persistence. Reconcile that exact batch before publishing.",
                projectId, pending.RecoveryId);

        var remainingPending = await DownloadSourcesAsync(project, versionInfo, fileSystem, cancellationToken)
            .ConfigureAwait(false);
        if (remainingPending != null)
            throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelReconciliationRequired,
                $"Data-model batch '{remainingPending.RecoveryId}' has incomplete persistence. Reconcile that exact batch before publishing.",
                projectId, remainingPending.RecoveryId);

        var sources = ReadSources(fileSystem.DataModelDirectory);
        var assemblyName = $"{project.Namespace}.v{version.Major}.{version.Minor}";
        using var compiled = CompileCore(project, sources,
            references.EditorReferences.GetCodeEditorReferences().ToArray(), projectId, assemblyName);

        var unresolvedSources = new List<string>();
        var uncheckedDependents = new List<string>();
        var dataSourceIds = references.TestDataSources.SelectMany(group => group.Collection)
            .Distinct(StringComparer.Ordinal).ToArray();
        foreach (var dataSourceId in dataSourceIds)
        {
            var metadataFile = Path.Combine(fileSystem.TestDataRepository, dataSourceId + ".dat");
            TestDataSource? source;
            try
            {
                if (!File.Exists(metadataFile))
                {
                    uncheckedDependents.Add($"Data-source metadata for saved member '{dataSourceId}' is unavailable locally.");
                    continue;
                }
                source = serializer.Deserialize<TestDataSource>(metadataFile);
            }
            catch (Exception exception)
            {
                uncheckedDependents.Add($"Data-source metadata for saved member '{dataSourceId}' could not be read: {exception.Message}");
                continue;
            }

            if (source == null || source.IsDeleted)
                continue;

            if (!string.Equals(source.DataSourceId, dataSourceId, StringComparison.Ordinal))
            {
                uncheckedDependents.Add($"Data-source metadata file '{Path.GetFileName(metadataFile)}' does not match saved member '{dataSourceId}'.");
                continue;
            }

            if (source.MetaData?.TargetTypeName is not { Length: > 0 } targetType)
            {
                uncheckedDependents.Add($"Data source '{source.DataSourceId}' has no saved target type to validate.");
                continue;
            }

            if (compiled.Assembly.GetType(targetType, throwOnError: false, ignoreCase: false) == null &&
                compiled.Assembly.GetExportedTypes().All(type => !string.Equals(type.Name, targetType, StringComparison.Ordinal)))
            {
                unresolvedSources.Add($"Data source '{source.DataSourceId}' targets missing model type '{targetType}'.");
            }

        }

        uncheckedDependents.Add("Saved workflow expressions and initialization scripts were not checked; publishing never executes them.");
        return new AutomationProjectPublishModel(assemblyName, compiled.AssemblyBytes, unresolvedSources,
            uncheckedDependents.Distinct(StringComparer.Ordinal).ToArray());
    }

    private async Task<AutomationProjectDataModelWriteResult> WriteFilesAsync(string projectId, Version version,
        string expectedRevision, IReadOnlyList<AutomationProjectDataModelFile> files, bool add,
        bool allowBreakingChanges, CancellationToken cancellationToken, Func<Task>? validateBeforeWrite)
    {
        if (files == null || files.Count == 0)
            throw ManagementFailure(AutomationProjectManagementErrorCode.InvalidDataModelFiles,
                "Supply at least one data-model file.", projectId);

        using var activity = Telemetry.DefaultSource?.StartActivity(add ? "AddAutomationProjectDataModelFiles" :
            "UpdateAutomationProjectDataModelFiles", ActivityKind.Internal);
        activity?.SetTag("ProjectId", projectId);
        activity?.SetTag("ProjectVersion", version.ToString());
        try
        {
            return await coordinator.ExecuteAsync(projectId, version, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (project, versionInfo, fileSystem) = Resolve(projectId, version);
                if (!versionInfo.IsActive)
                    throw ManagementFailure(AutomationProjectManagementErrorCode.PublishedVersionNotEditable,
                        $"Published version '{version}' cannot be changed.", projectId);
                var pendingBeforeDownload = ReadPendingWrite(fileSystem);
                if (pendingBeforeDownload != null)
                    throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelReconciliationRequired,
                        $"Data-model batch '{pendingBeforeDownload.RecoveryId}' may be partially persisted remotely. Reconcile that exact batch before writing.",
                        projectId, pendingBeforeDownload.RecoveryId);
                await DownloadSourcesAsync(project, versionInfo, fileSystem, cancellationToken).ConfigureAwait(false);
                var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                var current = ReadSources(fileSystem.DataModelDirectory);
                var currentRevision = CreateRevision(projectId, versionInfo, references, current);
                if (string.IsNullOrWhiteSpace(expectedRevision))
                    throw ManagementFailure(AutomationProjectManagementErrorCode.RevisionRequired,
                        "Supply the revision returned by list_automation_data_model_files.", projectId);
                if (!string.Equals(expectedRevision, currentRevision, StringComparison.Ordinal))
                    throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.RevisionConflict,
                        "Data-model files or effective compiler references changed since the revision was read.", projectId,
                        entityId: null, currentRevision: currentRevision);

                var changed = new Dictionary<string, string>(FileNameComparer);
                foreach (var file in files)
                {
                    ValidateFileName(file.FileName, projectId);
                    if (file.Content == null)
                        throw ManagementFailure(AutomationProjectManagementErrorCode.InvalidDataModelFiles,
                            $"Content is required for '{file.FileName}'.", projectId, file.FileName);
                    var existingName = current.Keys.FirstOrDefault(name => FileNameComparer.Equals(name, file.FileName));
                    var exists = existingName != null;
                    var isAddition = add || file.Create;
                    if (isAddition && exists)
                        throw ManagementFailure(AutomationProjectManagementErrorCode.DuplicateDataModelFile,
                            $"Data-model file '{file.FileName}' already exists.", projectId, file.FileName);
                    if (!isAddition && !exists)
                        throw ManagementFailure(AutomationProjectManagementErrorCode.UnknownDataModelFile,
                            $"Data-model file '{file.FileName}' does not exist.", projectId, file.FileName);
                    var canonicalName = exists ? existingName! : file.FileName;
                    if (!changed.TryAdd(canonicalName, file.Content))
                        throw ManagementFailure(AutomationProjectManagementErrorCode.DuplicateDataModelFile,
                            $"The batch contains duplicate file '{file.FileName}'.", projectId, file.FileName);
                }

                var candidate = new Dictionary<string, string>(current, FileNameComparer);
                foreach (var file in changed) candidate[file.Key] = file.Value;
                var codeReferences = references.EditorReferences.GetCodeEditorReferences().ToArray();
                CompiledModel? baselineModel = null;
                CompiledModel? candidateModel = null;
                try
                {
                    baselineModel = TryCompile(project, current, codeReferences, projectId, includeDiagnostics: false);
                    candidateModel = Compile(project, candidate, codeReferences, projectId);
                    activity?.SetTag("Compilation", "Succeeded");
                    logger.Information("Compiled complete data-model candidate {@Files} for project {ProjectId} version {ProjectVersion}",
                        changed.Keys.ToArray(), projectId, version);
                    var impact = CompareModelSurface(baselineModel?.Assembly, candidateModel.Assembly, project, versionInfo, fileSystem);
                    if (impact.BreakingChanges.Count > 0 && !allowBreakingChanges)
                        throw ManagementFailure(AutomationProjectManagementErrorCode.BreakingDataModelChange,
                            "The candidate compiles but removes or changes saved model types or members. " +
                            string.Join("; ", impact.BreakingChanges) +
                            $" Affected data sources: {string.Join(", ", impact.AffectedDataSources)}. " +
                            $"Affected test cases: {string.Join(", ", impact.AffectedTestCases)}. " +
                            $"Unchecked dependents: {string.Join("; ", impact.UncheckedDependents)}.", projectId,
                            impact: impact, currentRevision: currentRevision);

                    if (validateBeforeWrite != null) await validateBeforeWrite().ConfigureAwait(false);
                    var oldContent = changed.Keys.ToDictionary(name => name,
                        name => File.Exists(Path.Combine(fileSystem.DataModelDirectory, name))
                            ? File.ReadAllBytes(Path.Combine(fileSystem.DataModelDirectory, name))
                            : null, FileNameComparer);
                    AutomationProjectPendingDataModelWrite? pendingWrite = null;
                    if (!settings.IsOfflineMode)
                    {
                        pendingWrite = new AutomationProjectPendingDataModelWrite(Guid.NewGuid().ToString("N"),
                            projectId, version.ToString(), currentRevision,
                            oldContent.ToDictionary(pair => pair.Key,
                                pair => pair.Value == null ? null : Convert.ToBase64String(pair.Value), FileNameComparer),
                            new Dictionary<string, string>(changed, FileNameComparer), allowBreakingChanges, impact);
                        SavePendingWrite(fileSystem, pendingWrite);
                    }
                    var persistedFiles = new List<string>();
                    var attemptedFiles = new List<string>();
                    try
                    {
                        foreach (var file in changed)
                        {
                            var path = Path.Combine(fileSystem.DataModelDirectory, file.Key);
                            await File.WriteAllTextAsync(path, file.Value, cancellationToken).ConfigureAwait(false);
                            attemptedFiles.Add(file.Key);
                            await projectDataManager.AddOrUpdateDataFileAsync(project, versionInfo, path, project.ProjectId).ConfigureAwait(false);
                            persistedFiles.Add(file.Key);
                        }
                    }
                    catch (Exception exception)
                    {
                        activity?.SetStatus(ActivityStatusCode.Error, "Source persistence failed after candidate compilation");
                        logger.Error(exception, "Data-model persistence partially failed for project {ProjectId} version {ProjectVersion}; files {@Files}", projectId, version, persistedFiles);
                        var rollbackFailures = new List<string>();
                        foreach (var old in oldContent)
                        {
                            var path = Path.Combine(fileSystem.DataModelDirectory, old.Key);
                            try
                            {
                                if (old.Value == null)
                                {
                                    if (File.Exists(path)) File.Delete(path);
                                }
                                else
                                {
                                    await File.WriteAllBytesAsync(path, old.Value, CancellationToken.None).ConfigureAwait(false);
                                }
                            }
                            catch (Exception rollbackException)
                            {
                                rollbackFailures.Add($"{old.Key}: {rollbackException.Message}");
                            }
                        }
                        throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelPersistencePartialFailure,
                            $"Candidate compilation succeeded, but persistence failed after files [{string.Join(", ", persistedFiles)}] were accepted by the persistence service. " +
                            (rollbackFailures.Count == 0 ? "Local source bytes were restored." : $"Local rollback failed for [{string.Join("; ", rollbackFailures)}].") +
                            $" The result of persistence for [{string.Join(", ", attemptedFiles.Except(persistedFiles, FileNameComparer))}] is uncertain. " +
                            (pendingWrite == null ? "Verify and reconcile the listed remote files before retrying." :
                                $"The durable recovery ID is '{pendingWrite.RecoveryId}'; run reconcile_automation_data_model_files with that ID before further authoring or type resolution.") +
                            $" Cause: {exception.Message}",
                            projectId, pendingWrite?.RecoveryId ?? string.Join(",", persistedFiles.Concat(attemptedFiles.Except(persistedFiles, FileNameComparer))), impact, currentRevision, exception);
                    }

                    var saved = ReadSources(fileSystem.DataModelDirectory);
                    var savedRevision = CreateRevision(projectId, versionInfo, references, saved);
                    var fingerprint = CreateFingerprint(saved, codeReferences);
                    string? recoveryWarning = null;
                    if (pendingWrite != null)
                    {
                        try
                        {
                            DeletePendingWrite(fileSystem);
                        }
                        catch (Exception exception)
                        {
                            recoveryWarning = $"All source uploads succeeded, but recovery marker '{pendingWrite.RecoveryId}' could not be removed. Retry reconcile_automation_data_model_files with that ID; replay is safe.";
                            logger.Warning(exception, "Completed data-model batch {RecoveryId} for {ProjectId} version {ProjectVersion}, but its recovery marker remains", pendingWrite.RecoveryId, projectId, version);
                        }
                    }
                    var cacheKey = $"{projectId}\0{version}";
                    CachedBuild? oldBuild;
                    lock (buildGate)
                    {
                        builds.TryGetValue(cacheKey, out oldBuild);
                        builds[cacheKey] = new CachedBuild(fingerprint, candidateModel);
                        candidateModel = null;
                    }
                    oldBuild?.Model.Unload();
                    activity?.SetTag("Revision", savedRevision);
                    logger.Information("Persisted and compiled data-model files {@Files} for project {ProjectId} version {ProjectVersion}",
                        changed.Keys.ToArray(), projectId, version);
                    return new AutomationProjectDataModelWriteResult(projectId, version.ToString(), savedRevision,
                        changed.Keys.ToArray(), impact, recoveryWarning);
                }
                finally
                {
                    baselineModel?.Unload();
                    candidateModel?.Unload();
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (AutomationProjectManagementException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Code.ToString());
            throw;
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            logger.Error(exception, "Data-model operation failed for project {ProjectId} version {ProjectVersion}", projectId, version);
            throw ManagementFailure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Data-model operation failed: {exception.Message}", projectId, innerException: exception);
        }
    }

    private CompiledModel Compile(AutomationProject project, IReadOnlyDictionary<string, string> sources,
        IReadOnlyList<string> references, string projectId) => CompileCore(project, sources, references, projectId);

    private CompiledModel? TryCompile(AutomationProject project, IReadOnlyDictionary<string, string> sources,
        IReadOnlyList<string> references, string projectId, bool includeDiagnostics)
    {
        if (sources.Count == 0) return null;
        try
        {
            return CompileCore(project, sources, references, projectId);
        }
        catch when (!includeDiagnostics)
        {
            return null;
        }
    }

    private CompiledModel CompileCore(AutomationProject project, IReadOnlyDictionary<string, string> sources,
        IReadOnlyList<string> references, string projectId, string? outputAssemblyName = null)
    {
        if (sources.Count == 0)
            throw ManagementFailure(AutomationProjectManagementErrorCode.InvalidDataModelFiles,
                "The project has no C# data-model source files to compile.", projectId);
        var scratchDirectory = Path.Combine(Path.GetTempPath(), "pixel-model-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratchDirectory);
        AssemblyLoadContext? loadContext = null;
        try
        {
            using var workspace = workspaceManagerFactory.CreateCodeWorkspaceManager(scratchDirectory);
            var effectiveReferences = AssemblyReferences.DefaultReferences.GetReferences()
                .Select(reference => reference.Display)
                .Where(display => !string.IsNullOrWhiteSpace(display))
                .Select(display => display!)
                .Concat(references)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            workspace.WithAssemblyReferences(effectiveReferences);
            workspace.AddProject(ProjectName, project.Namespace, Array.Empty<string>());
            foreach (var source in sources)
                workspace.AddDocument(source.Key, ProjectName, source.Value);
            using var result = workspace.CompileProject(ProjectName,
                outputAssemblyName ?? "AutomationModel_" + Guid.NewGuid().ToString("N"));
            loadContext = new ModelAssemblyLoadContext("AutomationModel_" + Guid.NewGuid().ToString("N"), effectiveReferences);
            result.AssemblyStream.Position = 0;
            using var assemblyImage = new MemoryStream();
            result.AssemblyStream.CopyTo(assemblyImage);
            var assemblyBytes = assemblyImage.ToArray();
            result.AssemblyStream.Position = 0;
            result.PdbStream.Position = 0;
            var assembly = loadContext.LoadFromStream(result.AssemblyStream, result.PdbStream);
            return new CompiledModel(assembly, loadContext, assemblyBytes);
        }
        catch (CompilationErrorException exception)
        {
            var diagnostics = exception.Diagnostics
                .Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(diagnostic =>
                {
                    var span = diagnostic.Location.GetLineSpan();
                    return $"{Path.GetFileName(span.Path)}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): {diagnostic.Id}: {diagnostic.GetMessage()}";
                }).ToArray();
            throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelCompilationFailed,
                $"Data-model compilation failed for [{string.Join(", ", sources.Keys)}]: " + string.Join(Environment.NewLine, diagnostics), projectId,
                diagnostics: diagnostics, innerException: exception);
        }
        catch
        {
            loadContext?.Unload();
            throw;
        }
        finally
        {
            try { Directory.Delete(scratchDirectory, recursive: true); }
            catch (Exception exception) { logger.Debug(exception, "Could not remove draft compiler directory {Directory}", scratchDirectory); }
        }
    }

    private AutomationProjectDataModelImpact CompareModelSurface(Assembly? baseline, Assembly candidate,
        AutomationProject project, VersionInfo versionInfo, IProjectFileSystem fileSystem)
    {
        var breaks = new List<string>();
        if (baseline == null)
            return new AutomationProjectDataModelImpact(breaks, Array.Empty<string>(), Array.Empty<string>(),
                new[] { "The previous model could not be compiled; existing type and member dependencies were not checked." });

        var baselineTypes = baseline.GetExportedTypes().ToDictionary(type => type.FullName ?? type.Name, StringComparer.Ordinal);
        var candidateTypes = candidate.GetExportedTypes().ToDictionary(type => type.FullName ?? type.Name, StringComparer.Ordinal);
        var changedTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prior in baselineTypes)
        {
            if (!candidateTypes.TryGetValue(prior.Key, out var replacement))
            {
                breaks.Add($"Removed type {prior.Key}");
                changedTypes.Add(prior.Key);
                continue;
            }
            if (prior.Value.IsInterface != replacement.IsInterface ||
                prior.Value.IsEnum != replacement.IsEnum ||
                prior.Value.IsValueType != replacement.IsValueType ||
                prior.Value.IsAbstract != replacement.IsAbstract ||
                prior.Value.IsSealed != replacement.IsSealed ||
                prior.Value.GetGenericArguments().Length != replacement.GetGenericArguments().Length ||
                !string.Equals(prior.Value.BaseType?.FullName, replacement.BaseType?.FullName, StringComparison.Ordinal))
            {
                breaks.Add($"Changed type kind or base type {prior.Key}");
                changedTypes.Add(prior.Key);
            }
            var candidateMembers = replacement.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Where(IsCompatibilityMember).Select(GetMemberSurface).ToHashSet(StringComparer.Ordinal);
            foreach (var member in prior.Value.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                         .Where(IsCompatibilityMember).Select(GetMemberSurface))
            {
                if (!candidateMembers.Contains(member))
                {
                    breaks.Add($"Removed or changed member {prior.Key}.{member}");
                    changedTypes.Add(prior.Key);
                }
            }
        }

        var affectedSources = new List<string>();
        var affectedCases = new HashSet<string>(StringComparer.Ordinal);
        var uncheckedDependents = new List<string>();
        foreach (var sourceFile in Directory.Exists(fileSystem.TestDataRepository)
                     ? Directory.EnumerateFiles(fileSystem.TestDataRepository, "*.dat", SearchOption.AllDirectories)
                     : Array.Empty<string>())
        {
            TestDataSource? source;
            try { source = serializer.Deserialize<TestDataSource>(sourceFile); }
            catch (Exception exception)
            {
                uncheckedDependents.Add($"Data-source metadata '{sourceFile}' could not be read: {exception.Message}");
                continue;
            }
            var currentSource = source;
            if (currentSource == null)
            {
                uncheckedDependents.Add($"Data-source metadata '{sourceFile}' was empty.");
                continue;
            }
            var targetTypeName = currentSource.MetaData?.TargetTypeName;
            if (targetTypeName == null)
            {
                uncheckedDependents.Add($"Data-source '{currentSource.DataSourceId}' does not contain a target type that can be checked.");
                continue;
            }
            if (!changedTypes.Any(changedType =>
                    string.Equals(changedType, targetTypeName, StringComparison.Ordinal) ||
                    string.Equals(changedType[(changedType.LastIndexOf('.') + 1)..], targetTypeName, StringComparison.Ordinal))) continue;
            affectedSources.Add(currentSource.DataSourceId);
            foreach (var fixtureFile in Directory.Exists(fileSystem.TestCaseRepository)
                         ? Directory.EnumerateFiles(fileSystem.TestCaseRepository, "*.fixture", SearchOption.AllDirectories)
                         : Array.Empty<string>())
            {
                TestFixture? fixture;
                try { fixture = serializer.Deserialize<TestFixture>(fixtureFile); }
                catch (Exception exception)
                {
                    uncheckedDependents.Add($"Fixture membership '{fixtureFile}' could not be read: {exception.Message}");
                    continue;
                }
                if (fixture == null)
                {
                    uncheckedDependents.Add($"Fixture metadata '{fixtureFile}' was empty.");
                    continue;
                }
                if (fixture.TestCases == null)
                {
                    uncheckedDependents.Add($"Fixture '{fixture.FixtureId}' has no readable case membership collection.");
                    continue;
                }
                foreach (var caseId in fixture.TestCases)
                {
                    var caseFile = Path.Combine(Path.GetDirectoryName(fixtureFile)!, caseId, $"{caseId}.test");
                    if (!File.Exists(caseFile))
                    {
                        uncheckedDependents.Add($"Assigned case '{caseId}' was listed by fixture '{fixture.FixtureId}' but its saved file was unavailable.");
                        continue;
                    }
                    try
                    {
                        var testCase = serializer.Deserialize<TestCase>(caseFile);
                        if (testCase?.TestDataId == currentSource.DataSourceId) affectedCases.Add(caseId);
                    }
                    catch (Exception exception)
                    {
                        uncheckedDependents.Add($"Test-case metadata '{caseFile}' could not be read: {exception.Message}");
                    }
                }
            }
        }
        return new AutomationProjectDataModelImpact(breaks, affectedSources, affectedCases.ToArray(),
            uncheckedDependents.Append("Scripts and saved workflow expressions were not checked for references to changed types or members.").ToArray());
    }

    private static bool IsCompatibilityMember(MemberInfo member)
    {
        if (member.MemberType is not (MemberTypes.Property or MemberTypes.Field or MemberTypes.Method or
            MemberTypes.Event or MemberTypes.NestedType)) return false;
        return member switch
        {
            MethodBase method => IsCompatibleAccessibility(method.IsPublic, method.IsFamily, method.IsFamilyOrAssembly),
            FieldInfo field => IsCompatibleAccessibility(field.IsPublic, field.IsFamily, field.IsFamilyOrAssembly),
            PropertyInfo property => property.GetAccessors(nonPublic: true).Any(accessor =>
                IsCompatibleAccessibility(accessor.IsPublic, accessor.IsFamily, accessor.IsFamilyOrAssembly)),
            EventInfo eventInfo => eventInfo.GetAddMethod(nonPublic: true) is { } addMethod &&
                IsCompatibleAccessibility(addMethod.IsPublic, addMethod.IsFamily, addMethod.IsFamilyOrAssembly),
            Type nestedType => nestedType.IsNestedPublic || nestedType.IsNestedFamily || nestedType.IsNestedFamORAssem,
            _ => false
        };
    }

    private static bool IsCompatibleAccessibility(bool isPublic, bool isFamily, bool isFamilyOrAssembly) =>
        isPublic || isFamily || isFamilyOrAssembly;

    private static string GetMemberSurface(MemberInfo member) => member switch
    {
        MethodInfo method => $"{method.Name}`{method.GetGenericArguments().Length}({string.Join(",", method.GetParameters().Select(parameter => parameter.ParameterType.FullName))}):{method.ReturnType.FullName}:{GetAccessibility(method)}",
        PropertyInfo property => $"{property.Name}:{property.PropertyType.FullName}:{property.CanRead}:{property.CanWrite}:{string.Join(",", property.GetAccessors(nonPublic: true).Select(GetAccessibility).OrderBy(value => value, StringComparer.Ordinal))}",
        FieldInfo field => $"{field.Name}:{field.FieldType.FullName}:{GetAccessibility(field)}",
        EventInfo eventInfo => $"{eventInfo.Name}:{eventInfo.EventHandlerType?.FullName}:{(eventInfo.GetAddMethod(nonPublic: true) is { } addMethod ? GetAccessibility(addMethod) : "none")}",
        Type nestedType => $"{nestedType.FullName}",
        _ => member.Name
    };

    private static string GetAccessibility(MethodBase method) => method.IsPublic ? "public" :
        method.IsFamilyOrAssembly ? "protected-internal" : method.IsFamily ? "protected" : "other";

    private static string GetAccessibility(FieldInfo field) => field.IsPublic ? "public" :
        field.IsFamilyOrAssembly ? "protected-internal" : field.IsFamily ? "protected" : "other";

    private (AutomationProject Project, VersionInfo VersionInfo, IProjectFileSystem FileSystem) Resolve(
        string projectId, Version version)
    {
        _ = catalog.GetProjectVersion(projectId, version);
        var project = projectDataManager.GetProjectById(projectId) ??
            throw ManagementFailure(AutomationProjectManagementErrorCode.UnknownProject,
                $"Project '{projectId}' was not found.", projectId);
        var versionInfo = project.AvailableVersions.SingleOrDefault(candidate => candidate.Version.Equals(version)) ??
            throw ManagementFailure(AutomationProjectManagementErrorCode.UnknownVersion,
                $"Version '{version}' was not found for project '{projectId}'.", projectId);
        var fileSystem = new ProjectFileSystem(serializer, settings);
        fileSystem.Initialize(project, versionInfo);
        return (project, versionInfo, fileSystem);
    }

    private async Task<AutomationProjectPendingDataModelWrite?> DownloadSourcesAsync(AutomationProject project,
        VersionInfo versionInfo, IProjectFileSystem fileSystem, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pendingWrite = ReadPendingWrite(fileSystem);
        if (pendingWrite != null)
        {
            EnsurePendingIdentity(pendingWrite, project.ProjectId, versionInfo.Version);
            RestoreOriginalFiles(pendingWrite, fileSystem.DataModelDirectory);
            return pendingWrite;
        }
        await projectDataManager.DownloadDataModelFilesAsync(project, versionInfo).ConfigureAwait(false);
        Directory.CreateDirectory(fileSystem.DataModelDirectory);
        return null;
    }

    private AutomationProjectPendingDataModelWrite? ReadPendingWrite(IProjectFileSystem fileSystem)
    {
        var path = GetPendingWritePath(fileSystem);
        if (!File.Exists(path)) return null;
        try
        {
            return serializer.Deserialize<AutomationProjectPendingDataModelWrite>(path) ??
                throw new InvalidDataException("The recovery marker was empty.");
        }
        catch (Exception exception)
        {
            throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelRecoveryStateInvalid,
                $"The data-model recovery marker '{path}' cannot be read. Do not download or change the remote model until it is repaired. Cause: {exception.Message}",
                fileSystem.ProjectId, innerException: exception);
        }
    }

    private static string GetPendingWritePath(IProjectFileSystem fileSystem) =>
        Path.Combine(fileSystem.WorkingDirectory, ".data-model-recovery.pending");

    private void SavePendingWrite(IProjectFileSystem fileSystem, AutomationProjectPendingDataModelWrite pendingWrite)
    {
        var markerPath = GetPendingWritePath(fileSystem);
        var temporaryPath = Path.Combine(fileSystem.WorkingDirectory,
            $".data-model-recovery-{Guid.NewGuid():N}.pending");
        try
        {
            serializer.Serialize(temporaryPath, pendingWrite);
            File.Move(temporaryPath, markerPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static void DeletePendingWrite(IProjectFileSystem fileSystem)
    {
        var path = GetPendingWritePath(fileSystem);
        if (File.Exists(path)) File.Delete(path);
    }

    private static void EnsurePendingIdentity(AutomationProjectPendingDataModelWrite pendingWrite,
        string projectId, Version version)
    {
        if (!string.Equals(pendingWrite.ProjectId, projectId, StringComparison.Ordinal) ||
            !string.Equals(pendingWrite.Version, version.ToString(), StringComparison.Ordinal))
            throw ManagementFailure(AutomationProjectManagementErrorCode.DataModelRecoveryStateInvalid,
                "The data-model recovery marker does not match the requested project and version.", projectId,
                pendingWrite.RecoveryId);
    }

    private static void RestoreOriginalFiles(AutomationProjectPendingDataModelWrite pendingWrite, string dataModelDirectory)
    {
        Directory.CreateDirectory(dataModelDirectory);
        foreach (var original in pendingWrite.OriginalFileBytes)
        {
            var path = Path.Combine(dataModelDirectory, original.Key);
            if (original.Value == null)
            {
                if (File.Exists(path)) File.Delete(path);
            }
            else
            {
                File.WriteAllBytes(path, Convert.FromBase64String(original.Value));
            }
        }
    }

    private static Dictionary<string, string> ReadSources(string directory)
    {
        Directory.CreateDirectory(directory);
        return Directory.EnumerateFiles(directory, "*.cs", SearchOption.TopDirectoryOnly)
            .ToDictionary(filePath => Path.GetFileName(filePath)!, File.ReadAllText, FileNameComparer);
    }

    private string CreateRevision(string projectId, VersionInfo versionInfo, ProjectReferences references,
        IReadOnlyDictionary<string, string> sources)
    {
        var material = projectDataManager.GetProjectVersionRevision(projectId, versionInfo) + "\0" +
            serializer.Serialize(references) + "\0" + string.Join("\0", sources.OrderBy(source => source.Key, FileNameComparer)
                .Select(source => source.Key + "\0" + source.Value));
        return Hash(material);
    }

    private static string CreateFingerprint(IReadOnlyDictionary<string, string> sources, IEnumerable<string> references)
    {
        return Hash(string.Join("\0", sources.OrderBy(source => source.Key, FileNameComparer)
            .Select(source => source.Key + "\0" + source.Value)) + "\0" + string.Join("\0", references));
    }

    private CompiledModel GetOrCompile(AutomationProject project, VersionInfo versionInfo,
        IReadOnlyDictionary<string, string> sources, IEnumerable<string> references, string fingerprint, string projectId)
    {
        var key = $"{projectId}\0{versionInfo.Version}";
        lock (buildGate)
        {
            if (builds.TryGetValue(key, out var cached) && cached.Fingerprint == fingerprint) return cached.Model;
        }
        var assembly = Compile(project, sources, references.ToArray(), projectId);
        CachedBuild? oldBuild;
        lock (buildGate)
        {
            builds.TryGetValue(key, out oldBuild);
            builds[key] = new CachedBuild(fingerprint, assembly);
        }
        oldBuild?.Model.Unload();
        return assembly;
    }

    private static void ValidateFileName(string fileName, string projectId)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName ?? string.Empty);
        var deviceName = baseName.TrimEnd(' ', '.');
        var reservedDeviceName = deviceName.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            System.Text.RegularExpressions.Regex.IsMatch(deviceName, @"^(COM|LPT)([1-9]|[¹²³])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (string.IsNullOrWhiteSpace(fileName) || Path.IsPathRooted(fileName) || fileName is "." or ".." ||
            !string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal) ||
            fileName.IndexOfAny(new[] { '/', '\\', '<', '>', ':', '"', '|', '?', '*' }) >= 0 ||
            fileName.EndsWith(' ') || fileName.EndsWith('.') ||
            !string.Equals(fileName, fileName.Normalize(System.Text.NormalizationForm.FormC), StringComparison.Ordinal) ||
            reservedDeviceName ||
            !string.Equals(Path.GetExtension(fileName), ".cs", StringComparison.OrdinalIgnoreCase))
            throw ManagementFailure(AutomationProjectManagementErrorCode.InvalidDataModelFileName,
                "Data-model file names must be top-level .cs file names without rooted paths or traversal.", projectId, fileName);
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static AutomationProjectManagementException ManagementFailure(AutomationProjectManagementErrorCode code,
        string message, string projectId, string? entityId = null, AutomationProjectDataModelImpact? impact = null,
        string? currentRevision = null, Exception? innerException = null, IReadOnlyList<string>? diagnostics = null) =>
        new(code, message, projectId, innerException, entityId, currentRevision, impact, diagnostics);

    private sealed record CachedBuild(string Fingerprint, CompiledModel Model);

    private sealed class ModelAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, string> referencePaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> referenceDirectories = new(StringComparer.OrdinalIgnoreCase);

        public ModelAssemblyLoadContext(string name, IEnumerable<string> compilerReferences) : base(name, isCollectible: true)
        {
            foreach (var reference in compilerReferences)
            {
                if (string.IsNullOrWhiteSpace(reference) || !File.Exists(reference)) continue;
                var fullPath = Path.GetFullPath(reference);
                referencePaths.TryAdd(Path.GetFileNameWithoutExtension(fullPath), fullPath);
                referenceDirectories.Add(Path.GetDirectoryName(fullPath)!);
            }
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var defaultAssembly = Default.Assemblies.FirstOrDefault(assembly =>
                string.Equals(assembly.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));
            if (defaultAssembly != null) return defaultAssembly;

            if (assemblyName.Name != null && referencePaths.TryGetValue(assemblyName.Name, out var referencePath))
                return LoadReferenceFromStream(referencePath);

            if (assemblyName.Name == null) return null;
            foreach (var directory in referenceDirectories)
            {
                var candidatePath = Path.Combine(directory, assemblyName.Name + ".dll");
                if (File.Exists(candidatePath)) return LoadReferenceFromStream(candidatePath);
            }
            return null;
        }

        private Assembly LoadReferenceFromStream(string path)
        {
            using var assemblyStream = File.OpenRead(path);
            using var image = new MemoryStream();
            assemblyStream.CopyTo(image);
            image.Position = 0;
            return LoadFromStream(image);
        }
    }

    private sealed class CompiledModel(Assembly assembly, AssemblyLoadContext loadContext, byte[] assemblyBytes) : IDisposable
    {
        public Assembly Assembly { get; } = assembly;
        public byte[] AssemblyBytes { get; } = assemblyBytes;
        public void Unload() => loadContext.Unload();
        public void Dispose() => Unload();
    }
}
