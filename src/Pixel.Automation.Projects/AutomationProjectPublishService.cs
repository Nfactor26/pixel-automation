#nullable enable
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Persistence.Services.Client.Interfaces;
using Serilog;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pixel.Automation.Projects;

/// <summary>Compile-time globals matching the runtime context used for CSV data-source scripts.</summary>
public sealed class AutomationProjectPublishCsvScriptGlobals
{
    public TestDataSource DataSourceArgument { get; set; } = new();
    public IDataReader DataReaderArgument { get; set; } = null!;
}

/// <summary>Publishes a saved project version and deterministically creates its editable successor when needed.</summary>
public sealed class AutomationProjectPublishService : IAutomationProjectPublishService
{
    private const string PendingPublishFileName = ".project-publish.pending";
    private readonly IAutomationProjectCatalog catalog;
    private readonly IProjectDataManager projectDataManager;
    private readonly IDataManagerFactory dataManagerFactory;
    private readonly IAutomationProjectDataModelService dataModelService;
    private readonly IScriptEngineFactory scriptEngineFactory;
    private readonly IApplicationFileSystem applicationFileSystem;
    private readonly ApplicationSettings settings;
    private readonly ISerializer serializer;
    private readonly IAutomationProjectWriteCoordinator coordinator;
    private readonly ILogger logger = Log.ForContext<AutomationProjectPublishService>();

    public AutomationProjectPublishService(IAutomationProjectCatalog catalog, IProjectDataManager projectDataManager,
        IDataManagerFactory dataManagerFactory, IAutomationProjectDataModelService dataModelService,
        IScriptEngineFactory scriptEngineFactory,
        IApplicationFileSystem applicationFileSystem, ApplicationSettings settings, ISerializer serializer,
        IAutomationProjectWriteCoordinator coordinator)
    {
        this.catalog = catalog;
        this.projectDataManager = projectDataManager;
        this.dataManagerFactory = dataManagerFactory;
        this.dataModelService = dataModelService;
        this.scriptEngineFactory = scriptEngineFactory;
        this.applicationFileSystem = applicationFileSystem;
        this.settings = settings;
        this.serializer = serializer;
        this.coordinator = coordinator;
    }

    public async Task<AutomationProjectPublishResult> PublishAsync(string projectId, Version version,
        string expectedRevision, CancellationToken cancellationToken = default, Func<Task>? validateBeforePublish = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(version);
        if (string.IsNullOrWhiteSpace(expectedRevision))
            throw Failure(AutomationProjectManagementErrorCode.RevisionRequired,
                "Supply the revision returned by get_automation_project or the last successful project write.", projectId);

        using var activity = Telemetry.DefaultSource?.StartActivity("PublishAutomationProjectVersion", ActivityKind.Internal);
        activity?.SetTag("ProjectId", projectId);
        activity?.SetTag("ProjectVersion", version.ToString());
        try
        {
            return await coordinator.ExecuteProjectAsync(projectId, () =>
                coordinator.ExecuteAsync(projectId, version, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (project, versionInfo, fileSystem) = Resolve(projectId, version);
                var markerPath = Path.Combine(fileSystem.WorkingDirectory, PendingPublishFileName);
                PendingPublish? pending = File.Exists(markerPath)
                    ? serializer.Deserialize<PendingPublish>(markerPath)
                    : null;
                ProjectReferences references;
                if (pending != null)
                {
                    ValidatePending(pending, projectId, version, expectedRevision);
                    references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                    ValidatePendingInputs(fileSystem.WorkingDirectory, pending, references);
                }
                else
                {
                    EnsureEditable(versionInfo, projectId, version);
                    var currentRevision = projectDataManager.GetProjectVersionRevision(projectId, versionInfo);
                    if (!string.Equals(currentRevision, expectedRevision, StringComparison.Ordinal))
                        throw Failure(AutomationProjectManagementErrorCode.RevisionConflict,
                            "The saved project version changed since the supplied revision was read.", projectId,
                            currentRevision: currentRevision);
                    EnsureNoIncompleteRecovery(fileSystem.WorkingDirectory, projectId);
                    references = new ProjectReferences();
                }

                if (validateBeforePublish != null) await validateBeforePublish().ConfigureAwait(false);

                if (pending == null)
                {
                    await DownloadPublishInputsAsync(project, versionInfo, fileSystem, cancellationToken).ConfigureAwait(false);
                    var synchronizedRevision = projectDataManager.GetProjectVersionRevision(projectId, versionInfo);
                    if (!string.Equals(synchronizedRevision, expectedRevision, StringComparison.Ordinal))
                        throw Failure(AutomationProjectManagementErrorCode.RevisionConflict,
                            "The authoritative project files changed during synchronization. Reread the project version and retry publish.",
                            projectId, currentRevision: synchronizedRevision);

                    references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                    var referenceFingerprint = GetReferencesFingerprint(references);
                    var compiled = await dataModelService.CompileForPublishWithinWriteAsync(projectId, version, references,
                        cancellationToken)
                        .ConfigureAwait(false);
                    var validatedRevision = projectDataManager.GetProjectVersionRevision(projectId, versionInfo);
                    if (!string.Equals(validatedRevision, expectedRevision, StringComparison.Ordinal))
                        throw Failure(AutomationProjectManagementErrorCode.RevisionConflict,
                            "The authoritative project files changed while publish validation was running. Reread the project version and retry.",
                            projectId, currentRevision: validatedRevision);
                    if (compiled.UnresolvedDataSources.Count > 0)
                        throw Failure(AutomationProjectManagementErrorCode.PublishValidationFailed,
                            "Publishing is blocked by unresolved saved data-source model targets: " +
                            string.Join("; ", compiled.UnresolvedDataSources), projectId,
                            diagnostics: compiled.UnresolvedDataSources);

                    var scriptValidation = ValidateDataSourceScripts(fileSystem, references, compiled);
                    if (scriptValidation.Errors.Count > 0)
                        throw Failure(AutomationProjectManagementErrorCode.PublishValidationFailed,
                            "Publishing is blocked by compile errors in saved data-source scripts.", projectId,
                            diagnostics: scriptValidation.Errors);

                    if (validateBeforePublish != null) await validateBeforePublish().ConfigureAwait(false);
                    pending = CreatePendingPublish(project, versionInfo, fileSystem, expectedRevision, compiled);
                    var latestReferences = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                    if (!string.Equals(referenceFingerprint, GetReferencesFingerprint(latestReferences), StringComparison.Ordinal))
                        throw Failure(AutomationProjectManagementErrorCode.RevisionConflict,
                            "The authoritative reference snapshot changed during publish validation. Reread the project version and retry.",
                            projectId, currentRevision: projectDataManager.GetProjectVersionRevision(projectId, versionInfo));
                    pending.ReferencesFingerprint = referenceFingerprint;
                    pending.ValidationFingerprint = GetValidationInputFingerprint(fileSystem.WorkingDirectory, pending);
                    pending.UncheckedDependents = scriptValidation.Unchecked
                        .Concat(pending.UncheckedDependents).Distinct(StringComparer.Ordinal).ToArray();
                    WritePending(markerPath, pending);
                }

                RestoreOrValidateStagedFiles(fileSystem.WorkingDirectory, pending);
                try
                {
                    await PersistStagedFilesAsync(project, versionInfo, fileSystem.WorkingDirectory, markerPath, pending,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    var rollbackErrors = RestoreOriginalFiles(fileSystem.WorkingDirectory, pending);
                    activity?.SetStatus(ActivityStatusCode.Error, "Publish asset persistence failed");
                    logger.Error(exception,
                        "Publish of {ProjectId} version {ProjectVersion} failed after partial asset persistence; recovery {RecoveryId}",
                        projectId, version, pending.RecoveryId);
                    throw Failure(AutomationProjectManagementErrorCode.PublishPartialFailure,
                        $"Publishing uploaded some version assets but did not commit version metadata. The local draft was restored. Retry publish_automation_project with revision '{pending.BaseRevision}' to replay exact recovery '{pending.RecoveryId}'." +
                        (rollbackErrors.Count == 0 ? string.Empty : $" Local rollback also failed: {string.Join("; ", rollbackErrors)}"),
                        projectId, pending.RecoveryId, exception: exception);
                }

                var alreadyPublished = !versionInfo.IsActive &&
                    string.Equals(versionInfo.DataModelAssembly, pending.AssemblyName + ".dll", StringComparison.Ordinal);
                if (!alreadyPublished)
                {
                    var oldActive = versionInfo.IsActive;
                    var oldAssembly = versionInfo.DataModelAssembly;
                    var oldPublishedOn = versionInfo.PublishedOn;
                    versionInfo.IsActive = false;
                    versionInfo.DataModelAssembly = pending.AssemblyName + ".dll";
                    versionInfo.PublishedOn ??= DateTime.UtcNow;
                    try
                    {
                        await projectDataManager.UpdateProjectVersionAsync(project, versionInfo).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        versionInfo.IsActive = oldActive;
                        versionInfo.DataModelAssembly = oldAssembly;
                        versionInfo.PublishedOn = oldPublishedOn;
                        var rollbackErrors = RestoreOriginalFiles(fileSystem.WorkingDirectory, pending);
                        activity?.SetStatus(ActivityStatusCode.Error, "Publish metadata persistence failed");
                        logger.Error(exception, "Compiled publish assets for {ProjectId} version {ProjectVersion}, but version metadata did not confirm commit", projectId, version);
                        throw Failure(AutomationProjectManagementErrorCode.PublishPartialFailure,
                            $"The versioned assembly and process updates were staged, but publication metadata was not confirmed. " +
                            (rollbackErrors.Count == 0 ? "The local draft was restored." : $"Local rollback failed for [{string.Join("; ", rollbackErrors)}].") +
                            $" Retry with revision '{pending.BaseRevision}' to reconcile recovery '{pending.RecoveryId}'. Cause: {exception.Message}",
                            projectId, pending.RecoveryId, exception: exception);
                    }
                }

                string? successorWarning = null;
                if (pending.SuccessorVersion != null)
                {
                    try
                    {
                        var successor = new Version(pending.SuccessorVersion);
                        var existing = project.AvailableVersions.SingleOrDefault(item => item.Version.Equals(successor));
                        if (existing == null)
                        {
                            var successorInfo = new VersionInfo(successor) { IsActive = true };
                            await projectDataManager.AddProjectVersionAsync(project, successorInfo, versionInfo).ConfigureAwait(false);
                        }
                        else if (!existing.IsActive)
                        {
                            throw new InvalidDataException($"Deterministic successor '{successor}' exists but is not editable.");
                        }
                    }
                    catch (Exception exception)
                    {
                        successorWarning = $"Version {version} is published, but editable successor {pending.SuccessorVersion} could not be confirmed. Retry publish_automation_project with the original revision to resume recovery '{pending.RecoveryId}'. Cause: {exception.Message}";
                        logger.Warning(exception, "Published {ProjectId} version {ProjectVersion} but successor {SuccessorVersion} was not confirmed", projectId, version, pending.SuccessorVersion);
                    return await CreateCommittedResultAsync(projectId, version, project, versionInfo, pending, successorWarning)
                            .ConfigureAwait(false);
                    }

                    var createdSuccessorInfo = project.AvailableVersions.Single(item =>
                        item.Version.Equals(new Version(pending.SuccessorVersion)));
                    var successorMarker = Path.Combine(
                        applicationFileSystem.GetAutomationProjectWorkingDirectory(project, createdSuccessorInfo), PendingPublishFileName);
                    try
                    {
                        if (File.Exists(successorMarker)) File.Delete(successorMarker);
                    }
                    catch (Exception exception)
                    {
                        successorWarning = $"The published version and successor were created, but the copied recovery marker could not be removed from successor '{pending.SuccessorVersion}': {exception.Message}";
                        logger.Warning(exception, "Could not remove copied publish marker from successor {SuccessorVersion}", pending.SuccessorVersion);
                    }
                }

                string? warning = successorWarning;
                try { File.Delete(markerPath); }
                catch (Exception exception)
                {
                    warning = $"Publication committed, but recovery marker '{pending.RecoveryId}' could not be removed. Retry publish_automation_project with the original revision.";
                    logger.Warning(exception, "Could not remove completed publish marker {RecoveryId}", pending.RecoveryId);
                }
                activity?.SetTag("PublishRecoveryId", pending.RecoveryId);
                activity?.SetStatus(ActivityStatusCode.Ok);
                logger.Information("Published project {ProjectId} version {ProjectVersion} with assembly {AssemblyName} and successor {SuccessorVersion}",
                    projectId, version, pending.AssemblyName, pending.SuccessorVersion);
                return await CreateCommittedResultAsync(projectId, version, project, versionInfo, pending, warning).ConfigureAwait(false);
                }, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (AutomationProjectManagementException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Code.ToString());
            throw;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            logger.Error(exception, "Publish failed for project {ProjectId} version {ProjectVersion}", projectId, version);
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Could not publish project '{projectId}' version '{version}': {exception.Message}", projectId,
                exception: exception);
        }
    }

    private async Task DownloadPublishInputsAsync(AutomationProject project, VersionInfo versionInfo,
        IProjectFileSystem fileSystem, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await projectDataManager.DownloadProjectDataFilesAsync(project, versionInfo).ConfigureAwait(false);
        var assets = dataManagerFactory.CreateProjectAssetsDataManager(project, versionInfo, fileSystem);
        await assets.DownloadAllFixturesAsync().ConfigureAwait(false);
        await assets.DownloadAllTestsAsync().ConfigureAwait(false);
        await assets.DownloadAllTestDataSourcesAsync().ConfigureAwait(false);

        var tags = new HashSet<string>(StringComparer.Ordinal) { project.ProjectId };
        if (Directory.Exists(fileSystem.TestCaseRepository))
        {
            foreach (var file in Directory.EnumerateFiles(fileSystem.TestCaseRepository, "*.fixture", SearchOption.AllDirectories))
            {
                var fixture = serializer.Deserialize<TestFixture>(file);
                tags.Add(fixture.FixtureId);
                foreach (var caseId in fixture.TestCases) tags.Add(caseId);
            }
        }
        if (tags.Count > 1) await assets.DownloadFilesWithTagsAsync(tags.ToArray()).ConfigureAwait(false);
    }

    private PendingPublish CreatePendingPublish(AutomationProject project, VersionInfo versionInfo,
        IProjectFileSystem fileSystem, string expectedRevision, AutomationProjectPublishModel compiled)
    {
        var files = new Dictionary<string, PendingPublishFile>(StringComparer.OrdinalIgnoreCase);
        AddCandidate(Path.Combine(fileSystem.ReferencesDirectory, compiled.AssemblyName + ".dll"),
            compiled.AssemblyBytes, project.ProjectId);
        var processPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { fileSystem.ProcessFile };
        if (Directory.Exists(fileSystem.TestCaseRepository))
        {
            foreach (var file in Directory.EnumerateFiles(fileSystem.TestCaseRepository, "*.proc", SearchOption.AllDirectories))
                processPaths.Add(file);
        }
        var pattern = new Regex($"({Regex.Escape(compiled.AssemblyName)})(_\\d+)", RegexOptions.CultureInvariant);
        foreach (var processPath in processPaths)
        {
            if (!File.Exists(processPath)) continue;
            var bytes = File.ReadAllBytes(processPath);
            var content = Encoding.UTF8.GetString(bytes);
            if (!pattern.IsMatch(content)) continue;
            var rewritten = pattern.Replace(content, "$1");
            AddCandidate(processPath, Encoding.UTF8.GetBytes(rewritten),
                string.Equals(processPath, fileSystem.ProcessFile, StringComparison.OrdinalIgnoreCase)
                    ? project.ProjectId : Path.GetFileNameWithoutExtension(processPath));
        }

        var successor = project.LatestActiveVersion?.Version.Equals(versionInfo.Version) == true
            ? GetSuccessorVersion(project, versionInfo.Version).ToString()
            : null;
        return new PendingPublish(Guid.NewGuid().ToString("N"), project.ProjectId, versionInfo.Version.ToString(),
            expectedRevision, compiled.AssemblyName, successor, files, compiled.UncheckedDependents.ToArray());

        void AddCandidate(string path, byte[] candidate, string tag)
        {
            var relativePath = Path.GetRelativePath(fileSystem.WorkingDirectory, path);
            var original = File.Exists(path) ? Convert.ToBase64String(File.ReadAllBytes(path)) : null;
            files[relativePath] = new PendingPublishFile(original, Convert.ToBase64String(candidate), tag);
        }
    }

    private async Task PersistStagedFilesAsync(AutomationProject project, VersionInfo versionInfo,
        string workingDirectory, string markerPath, PendingPublish pending, CancellationToken cancellationToken)
    {
        foreach (var entry in pending.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = ResolveRelativePath(workingDirectory, entry.Key);
            WriteAtomically(fullPath, Convert.FromBase64String(entry.Value.CandidateBytes));
            if (pending.PersistedFilePaths.Contains(entry.Key, StringComparer.OrdinalIgnoreCase))
                continue;
            await projectDataManager.AddOrUpdateDataFileAsync(project, versionInfo, fullPath, entry.Value.Tag)
                .ConfigureAwait(false);
            pending.PersistedFilePaths.Add(entry.Key);
            WritePending(markerPath, pending);
        }
    }

    private static void RestoreOrValidateStagedFiles(string workingDirectory, PendingPublish pending)
    {
        foreach (var entry in pending.Files)
        {
            var path = ResolveRelativePath(workingDirectory, entry.Key);
            var original = entry.Value.OriginalBytes == null ? null : Convert.FromBase64String(entry.Value.OriginalBytes);
            var candidate = Convert.FromBase64String(entry.Value.CandidateBytes);
            var current = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (!BytesEqual(current, original) && !BytesEqual(current, candidate))
                throw Failure(AutomationProjectManagementErrorCode.PublishRecoveryRequired,
                    $"Saved file '{entry.Key}' changed after publish recovery '{pending.RecoveryId}' began. The service will not overwrite the changed draft.",
                    pending.ProjectId, pending.RecoveryId);
            if (!BytesEqual(current, original))
            {
                if (original == null) File.Delete(path);
                else WriteAtomically(path, original);
            }
        }
    }

    private static List<string> RestoreOriginalFiles(string workingDirectory, PendingPublish pending)
    {
        var errors = new List<string>();
        foreach (var entry in pending.Files)
        {
            try
            {
                var path = ResolveRelativePath(workingDirectory, entry.Key);
                if (entry.Value.OriginalBytes == null)
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                else WriteAtomically(path, Convert.FromBase64String(entry.Value.OriginalBytes));
            }
            catch (Exception exception) { errors.Add($"{entry.Key}: {exception.Message}"); }
        }
        return errors;
    }

    private async Task<AutomationProjectPublishResult> CreateCommittedResultAsync(string projectId, Version version,
        AutomationProject project, VersionInfo versionInfo, PendingPublish pending, string? warning)
    {
        string revision;
        try { revision = projectDataManager.GetProjectVersionRevision(projectId, versionInfo); }
        catch (Exception exception)
        {
            revision = string.Empty;
            warning = JoinWarning(warning, $"Publication committed, but the saved revision could not be read: {exception.Message}");
        }
        await Task.CompletedTask;
        var successor = pending.SuccessorVersion == null ? null :
            project.AvailableVersions.SingleOrDefault(candidate =>
                candidate.Version.ToString() == pending.SuccessorVersion && candidate.IsActive)?.Version.ToString();
        return new AutomationProjectPublishResult(projectId, version.ToString(), revision, pending.AssemblyName,
            IsPublished: true, successor, pending.UncheckedDependents, warning);
    }

    private (AutomationProject Project, VersionInfo VersionInfo, IProjectFileSystem FileSystem) Resolve(
        string projectId, Version version)
    {
        try { _ = catalog.GetProjectVersion(projectId, version); }
        catch (AutomationProjectCatalogException exception)
        {
            throw Failure(exception.Code == AutomationProjectCatalogErrorCode.UnknownProject
                ? AutomationProjectManagementErrorCode.UnknownProject : AutomationProjectManagementErrorCode.UnknownVersion,
                exception.Message, projectId, exception: exception);
        }
        var project = projectDataManager.GetProjectById(projectId) ??
            throw Failure(AutomationProjectManagementErrorCode.UnknownProject, $"Project '{projectId}' was not found.", projectId);
        var versionInfo = project.AvailableVersions.SingleOrDefault(item => item.Version.Equals(version)) ??
            throw Failure(AutomationProjectManagementErrorCode.UnknownVersion, $"Version '{version}' was not found.", projectId);
        var fileSystem = new ProjectFileSystem(serializer, settings);
        fileSystem.Initialize(project, versionInfo);
        return (project, versionInfo, fileSystem);
    }

    private static void EnsureEditable(VersionInfo versionInfo, string projectId, Version version)
    {
        if (!versionInfo.IsActive)
            throw Failure(AutomationProjectManagementErrorCode.PublishedVersionNotEditable,
                $"Version '{version}' is already published.", projectId);
    }

    private static void EnsureNoIncompleteRecovery(string workingDirectory, string projectId)
    {
        if (!Directory.Exists(workingDirectory)) return;
        var pending = Directory.EnumerateFiles(workingDirectory, "*.pending", SearchOption.AllDirectories)
            .Where(path => !string.Equals(Path.GetFileName(path), PendingPublishFileName, StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetRelativePath(workingDirectory, path)).ToArray();
        if (pending.Length > 0)
            throw Failure(AutomationProjectManagementErrorCode.PublishRecoveryRequired,
                $"Cannot publish while these project writes need recovery: {string.Join(", ", pending)}.", projectId,
                pending.First());
    }

    private static void ValidatePending(PendingPublish pending, string projectId, Version version, string expectedRevision)
    {
        if (!string.Equals(pending.ProjectId, projectId, StringComparison.Ordinal) ||
            !string.Equals(pending.Version, version.ToString(), StringComparison.Ordinal) ||
            !string.Equals(pending.BaseRevision, expectedRevision, StringComparison.Ordinal))
            throw Failure(AutomationProjectManagementErrorCode.PublishRecoveryRequired,
                "The pending publish marker does not match this exact project, version, and original revision.",
                projectId, pending.RecoveryId);
    }

    private static void ValidatePendingInputs(string workingDirectory, PendingPublish pending,
        ProjectReferences references)
    {
        var actualReferencesFingerprint = GetReferencesFingerprint(references);
        if (!string.Equals(actualReferencesFingerprint, pending.ReferencesFingerprint, StringComparison.Ordinal))
            throw Failure(AutomationProjectManagementErrorCode.PublishRecoveryRequired,
                $"The authoritative references changed after publish recovery '{pending.RecoveryId}' began. No files were changed; reread and repair the draft before publishing again.",
                pending.ProjectId, pending.RecoveryId);

        var actualInputFingerprint = GetValidationInputFingerprint(workingDirectory, pending);
        if (!string.Equals(actualInputFingerprint, pending.ValidationFingerprint, StringComparison.Ordinal))
            throw Failure(AutomationProjectManagementErrorCode.PublishRecoveryRequired,
                $"A saved validation input changed after publish recovery '{pending.RecoveryId}' began. No files were changed; reread the draft and start a new publish.",
                pending.ProjectId, pending.RecoveryId);
    }

    private static string GetReferencesFingerprint(ProjectReferences references)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(references);
        return Convert.ToHexString(SHA256.HashData(json));
    }

    private static string GetValidationInputFingerprint(string workingDirectory, PendingPublish pending)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var stagedFiles = pending.Files.ToDictionary(pair => pair.Key, pair => pair.Value,
            StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(workingDirectory))
            return Convert.ToHexString(hash.GetHashAndReset());

        foreach (var path in Directory.EnumerateFiles(workingDirectory, "*", SearchOption.AllDirectories)
                     .OrderBy(path => Path.GetRelativePath(workingDirectory, path), StringComparer.OrdinalIgnoreCase))
        {
            var relativePath = Path.GetRelativePath(workingDirectory, path);
            var firstSegment = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (firstSegment.Equals(Constants.TemporaryDirectory, StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(relativePath).Equals(".pending", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(relativePath), PendingPublishFileName, StringComparison.OrdinalIgnoreCase))
                continue;

            var bytes = File.ReadAllBytes(path);
            if (stagedFiles.TryGetValue(relativePath, out var staged))
            {
                var original = staged.OriginalBytes == null ? null : Convert.FromBase64String(staged.OriginalBytes);
                var candidate = Convert.FromBase64String(staged.CandidateBytes);
                if (!BytesEqual(bytes, original) && !BytesEqual(bytes, candidate))
                    throw Failure(AutomationProjectManagementErrorCode.PublishRecoveryRequired,
                        $"Saved file '{relativePath}' changed after publish recovery '{pending.RecoveryId}' began.",
                        pending.ProjectId, pending.RecoveryId);
                if (original == null) continue;
                bytes = original;
            }

            AppendFingerprint(hash, relativePath, bytes);
        }

        foreach (var staged in pending.Files.Where(pair => pair.Value.OriginalBytes != null &&
                     !File.Exists(ResolveRelativePath(workingDirectory, pair.Key))))
            AppendFingerprint(hash, staged.Key, Convert.FromBase64String(staged.Value.OriginalBytes!));

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendFingerprint(IncrementalHash hash, string relativePath, byte[] bytes)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(relativePath));
        hash.AppendData(new byte[] { 0 });
        hash.AppendData(bytes);
        hash.AppendData(new byte[] { 0 });
    }

    private (IReadOnlyList<string> Errors, IReadOnlyList<string> Unchecked) ValidateDataSourceScripts(
        IProjectFileSystem fileSystem, ProjectReferences references,
        AutomationProjectPublishModel compiled)
    {
        var errors = new List<string>();
        var uncheckedScripts = new List<string>();
        var sources = new List<(string Id, string Path, DataSource DataSource)>();
        foreach (var sourceId in references.TestDataSources.SelectMany(group => group.Collection)
                     .Distinct(StringComparer.Ordinal))
        {
            var metadataPath = Path.Combine(fileSystem.TestDataRepository, sourceId + ".dat");
            TestDataSource? source;
            try
            {
                if (!File.Exists(metadataPath))
                {
                    uncheckedScripts.Add($"Data-source script for saved member '{sourceId}' was not checked because its metadata is unavailable.");
                    continue;
                }
                source = serializer.Deserialize<TestDataSource>(metadataPath);
            }
            catch (Exception exception)
            {
                uncheckedScripts.Add($"Data-source script for saved member '{sourceId}' was not checked because metadata could not be read: {exception.Message}");
                continue;
            }

            if (source == null || source.IsDeleted) continue;
            if (!string.Equals(source.DataSourceId, sourceId, StringComparison.Ordinal))
            {
                uncheckedScripts.Add($"Data-source script for saved member '{sourceId}' was not checked because its metadata identity differs.");
                continue;
            }
            if (!TryResolveDataSourceScriptPath(source.ScriptFile, fileSystem, out var scriptPath))
            {
                uncheckedScripts.Add($"Data-source script for '{sourceId}' was not checked because its saved path is not a file under the project's TestData directory.");
                continue;
            }

            if (!File.Exists(scriptPath))
            {
                uncheckedScripts.Add($"Data-source script for '{sourceId}' was not checked because '{source.ScriptFile}' is unavailable.");
                continue;
            }
            sources.Add((sourceId, scriptPath, source.DataSource));
        }

        if (sources.Count == 0) return (errors, uncheckedScripts);

        var searchPaths = new[] { fileSystem.WorkingDirectory, fileSystem.ReferencesDirectory,
            Path.Combine(fileSystem.WorkingDirectory, Constants.ScriptsDirectory) }
            .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var assemblyReferences = new List<string>();
        var referenceFailure = new List<string>();
        foreach (var savedReference in references.EditorReferences.ScriptEngineReferences
                     .Concat(references.EditorReferences.GetCodeEditorReferences()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var resolved = ResolveAssemblyReference(savedReference, fileSystem);
            if (resolved == null)
                referenceFailure.Add($"Script-engine reference '{savedReference}' is unavailable.");
            else assemblyReferences.Add(resolved);
        }

        if (referenceFailure.Count > 0)
        {
            uncheckedScripts.AddRange(sources.Select(source =>
                $"Data-source script for '{source.Id}' was not compile-checked: {string.Join(" ", referenceFailure)}"));
            return (errors, uncheckedScripts);
        }

        var imports = references.EditorReferences.ScriptImports.ToArray();
        var whitelistedReferences = references.EditorReferences.WhiteListedReferences.ToArray();
        try
        {
            var validationFactory = scriptEngineFactory.CreateIsolatedFactory();
            validationFactory.WithSearchPaths(Environment.CurrentDirectory, searchPaths)
                .WithAdditionalAssemblyReferenceImage(compiled.AssemblyBytes)
                .WithAdditionalAssemblyReferences(typeof(IDataReader).Assembly)
                .WithAdditionalAssemblyReferences(assemblyReferences)
                .WithAdditionalNamespaces(imports)
                .ReplaceWhiteListedReferences(whitelistedReferences);
            var scriptEngine = validationFactory.CreateScriptEngine(fileSystem.WorkingDirectory);
            foreach (var source in sources)
            {
                try
                {
                    var globals = source.DataSource == DataSource.CsvFile
                        ? new AutomationProjectPublishCsvScriptGlobals()
                        : new object();
                    var (isValid, diagnostic) = scriptEngine.IsScriptValid(File.ReadAllText(source.Path), globals);
                    if (!isValid)
                        errors.Add($"Data-source script '{source.Id}' ({Path.GetFileName(source.Path)}): {diagnostic}");
                }
                catch (Exception exception)
                {
                    uncheckedScripts.Add($"Data-source script for '{source.Id}' was not compile-checked: {exception.Message}");
                }
            }
            scriptEngine.ClearState();
        }
        catch (Exception exception)
        {
            uncheckedScripts.AddRange(sources.Select(source =>
                $"Data-source script for '{source.Id}' was not compile-checked because its compiler inputs were unavailable: {exception.Message}"));
        }
        return (errors, uncheckedScripts);
    }

    private static bool TryResolveDataSourceScriptPath(string? scriptFile, IProjectFileSystem fileSystem,
        out string scriptPath)
    {
        scriptPath = string.Empty;
        if (string.IsNullOrWhiteSpace(scriptFile) || Path.IsPathRooted(scriptFile)) return false;

        var normalizedPath = scriptFile.Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        var candidate = Path.GetFileName(normalizedPath) == normalizedPath
            ? Path.Combine(fileSystem.TestDataRepository, normalizedPath)
            : Path.Combine(fileSystem.WorkingDirectory, normalizedPath);
        var fullCandidate = Path.GetFullPath(candidate);
        var fullDataDirectory = Path.GetFullPath(fileSystem.TestDataRepository);
        var relativeToDataDirectory = Path.GetRelativePath(fullDataDirectory, fullCandidate);
        if (Path.IsPathRooted(relativeToDataDirectory) || relativeToDataDirectory == ".." ||
            relativeToDataDirectory.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relativeToDataDirectory.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            return false;

        scriptPath = fullCandidate;
        return true;
    }

    private static string? ResolveAssemblyReference(string reference, IProjectFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        var candidates = Path.IsPathRooted(reference)
            ? new[] { reference }
            : new[] { Path.Combine(fileSystem.ReferencesDirectory, reference),
                Path.Combine(fileSystem.WorkingDirectory, reference), Path.Combine(Environment.CurrentDirectory, reference) };
        return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    }

    private static Version GetSuccessorVersion(AutomationProject project, Version version)
    {
        if (!project.AvailableVersions.Any(item => item.Version.Major == version.Major + 1))
            return new Version(version.Major + 1, 0, 0, 0);
        var sameMajorVersions = project.AvailableVersions.Select(item => item.Version).Where(item => item.Major == version.Major);
        var nextMinor = sameMajorVersions.Select(item => item.Minor).DefaultIfEmpty(-1).Max() + 1;
        return new Version(version.Major, nextMinor, 0, 0);
    }

    private void WritePending(string path, PendingPublish pending)
    {
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            serializer.Serialize(temporaryPath, pending);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
    }

    private static void WriteAtomically(string path, byte[] contents)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temporary, contents);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string ResolveRelativePath(string root, string relativePath)
    {
        var fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!fullPath.StartsWith(fullRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Publish recovery contains a path outside its project version.");
        return fullPath;
    }

    private static bool BytesEqual(byte[]? left, byte[]? right) => left == null ? right == null : right != null && left.AsSpan().SequenceEqual(right);
    private static string? JoinWarning(string? left, string right) => string.IsNullOrWhiteSpace(left) ? right : left + " " + right;

    private static AutomationProjectManagementException Failure(AutomationProjectManagementErrorCode code,
        string message, string projectId, string? entityId = null, string? currentRevision = null,
        Exception? exception = null, IReadOnlyList<string>? diagnostics = null) =>
        new(code, message, projectId, exception, entityId, currentRevision, diagnostics: diagnostics);

    private sealed class PendingPublish
    {
        public PendingPublish() { }
        public PendingPublish(string recoveryId, string projectId, string version, string baseRevision,
            string assemblyName, string? successorVersion, Dictionary<string, PendingPublishFile> files,
            string[] uncheckedDependents)
        {
            RecoveryId = recoveryId;
            ProjectId = projectId;
            Version = version;
            BaseRevision = baseRevision;
            AssemblyName = assemblyName;
            SuccessorVersion = successorVersion;
            Files = files;
            UncheckedDependents = uncheckedDependents;
        }
        public string RecoveryId { get; set; } = string.Empty;
        public string ProjectId { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string BaseRevision { get; set; } = string.Empty;
        public string AssemblyName { get; set; } = string.Empty;
        public string? SuccessorVersion { get; set; }
        public string ValidationFingerprint { get; set; } = string.Empty;
        public string ReferencesFingerprint { get; set; } = string.Empty;
        public Dictionary<string, PendingPublishFile> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> PersistedFilePaths { get; set; } = new();
        public string[] UncheckedDependents { get; set; } = Array.Empty<string>();
    }

    private sealed record PendingPublishFile(string? OriginalBytes, string CandidateBytes, string Tag);
}
