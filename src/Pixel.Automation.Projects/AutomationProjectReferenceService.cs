#nullable enable
using System.Security.Cryptography;
using System.Text;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Reference.Manager.Contracts;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using Serilog;
using System.Diagnostics;

namespace Pixel.Automation.Projects;

/// <summary>Reads and updates persisted references for exact automation project versions.</summary>
public interface IAutomationProjectReferenceService
{
    Task<AutomationProjectReferencesDetail> GetReferencesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectReferencesDetail> UpdateEditorReferencesAsync(string projectId, Version version,
        string expectedRevision, EditorReferencesUpdate update, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AutomationProjectControlReference>> ListControlReferencesAsync(string projectId,
        Version version, CancellationToken cancellationToken = default);
    Task<AutomationProjectVersionDetail> SetControlReferenceVersionAsync(string projectId, Version version,
        string expectedRevision, string applicationId, string controlId, Version controlVersion,
        CancellationToken cancellationToken = default);
}

/// <summary>Resolves application control revisions without coupling project management to a plugin.</summary>
public interface IAutomationControlVersionCatalog
{
    AutomationControlVersionCatalogEntry? GetControlVersions(string applicationId, string controlId);
}

/// <summary>Control version metadata for one application and control identity.</summary>
public sealed record AutomationControlVersionCatalogEntry(bool ApplicationAvailable, IReadOnlyList<Version> Versions);

/// <summary>Project-layer reference validation, persistence, and write coordination.</summary>
public sealed class AutomationProjectReferenceService : IAutomationProjectReferenceService
{
    private readonly IAutomationProjectCatalog catalog;
    private readonly IProjectDataManager projectDataManager;
    private readonly IReferenceManagerFactory referenceManagerFactory;
    private readonly IAutomationControlVersionCatalog controlVersionCatalog;
    private readonly IAutomationProjectWriteCoordinator writeCoordinator;
    private readonly ISerializer serializer;
    private readonly ApplicationSettings applicationSettings;
    private readonly ILogger logger = Log.ForContext<AutomationProjectReferenceService>();

    public AutomationProjectReferenceService(IAutomationProjectCatalog catalog, IProjectDataManager projectDataManager,
        IReferenceManagerFactory referenceManagerFactory, IAutomationControlVersionCatalog controlVersionCatalog,
        IAutomationProjectWriteCoordinator writeCoordinator, ISerializer serializer, ApplicationSettings applicationSettings)
    {
        this.catalog = catalog;
        this.projectDataManager = projectDataManager;
        this.referenceManagerFactory = referenceManagerFactory;
        this.controlVersionCatalog = controlVersionCatalog;
        this.writeCoordinator = writeCoordinator;
        this.serializer = serializer;
        this.applicationSettings = applicationSettings;
    }

    public async Task<AutomationProjectReferencesDetail> GetReferencesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var (project, versionInfo) = GetProjectVersion(projectId, version);
            var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
            return CreateDetail(projectId, version, GetReferencesRevision(projectId, versionInfo, references), references.EditorReferences);
        }
        catch (AutomationProjectManagementException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Could not read references for project '{projectId}' version '{version}': {exception.Message}", projectId, exception);
        }
    }

    public Task<AutomationProjectReferencesDetail> UpdateEditorReferencesAsync(string projectId, Version version,
        string expectedRevision, EditorReferencesUpdate update, CancellationToken cancellationToken = default) =>
        ExecuteWriteAsync(projectId, version, expectedRevision, async (project, versionInfo, existing) =>
        {
            ArgumentNullException.ThrowIfNull(update);
            var updated = CloneReferences(existing);
            var editorReferences = updated.EditorReferences;
            if (update.CommonEditorReferences != null) editorReferences.CommonEditorReferences = update.CommonEditorReferences.ToList();
            if (update.CodeEditorReferences != null) editorReferences.CodeEditorReferences = update.CodeEditorReferences.ToList();
            if (update.ScriptEditorReferences != null) editorReferences.ScriptEditorReferences = update.ScriptEditorReferences.ToList();
            if (update.ScriptEngineReferences != null) editorReferences.ScriptEngineReferences = update.ScriptEngineReferences.ToList();
            if (update.ScriptImports != null) editorReferences.ScriptImports = update.ScriptImports.ToList();
            if (update.WhiteListedReferences != null) editorReferences.WhiteListedReferences = update.WhiteListedReferences.ToList();

            var manager = CreateReferenceManager(project, versionInfo);
            manager.SetProjectReferences(updated);
            await manager.SetEditorReferencesAsync(editorReferences).ConfigureAwait(false);
            var persisted = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
            return CreateDetail(projectId, version, GetReferencesRevision(projectId, versionInfo, persisted), persisted.EditorReferences);
        }, cancellationToken);

    public async Task<IReadOnlyList<AutomationProjectControlReference>> ListControlReferencesAsync(string projectId,
        Version version, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var (project, versionInfo) = GetProjectVersion(projectId, version);
            var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
            return references.ControlReferences.Select(reference => new AutomationProjectControlReference(
                reference.ApplicationId, reference.ControlId, reference.Version?.ToString())).ToArray();
        }
        catch (AutomationProjectManagementException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Could not read control references for project '{projectId}' version '{version}': {exception.Message}", projectId, exception);
        }
    }

    public Task<AutomationProjectVersionDetail> SetControlReferenceVersionAsync(string projectId, Version version,
        string expectedRevision, string applicationId, string controlId, Version controlVersion,
        CancellationToken cancellationToken = default) =>
        ExecuteWriteAsync(projectId, version, expectedRevision, async (project, versionInfo, existing) =>
        {
            if (string.IsNullOrWhiteSpace(applicationId) || string.IsNullOrWhiteSpace(controlId) || controlVersion == null)
                throw Failure(AutomationProjectManagementErrorCode.InvalidProjectReferences,
                    "Application ID, control ID, and control version are required.", projectId);

            var catalogEntry = controlVersionCatalog.GetControlVersions(applicationId, controlId);
            if (catalogEntry == null || !catalogEntry.ApplicationAvailable)
                throw Failure(AutomationProjectManagementErrorCode.UnknownApplication,
                    $"Application '{applicationId}' is not available.", projectId);
            if (catalogEntry.Versions.Count == 0)
                throw Failure(AutomationProjectManagementErrorCode.UnknownControl,
                    $"Control '{controlId}' was not found in application '{applicationId}'.", projectId);
            if (!catalogEntry.Versions.Contains(controlVersion))
                throw Failure(AutomationProjectManagementErrorCode.UnknownControlVersion,
                    $"Control '{controlId}' version '{controlVersion}' was not found in application '{applicationId}'.", projectId);

            if (!existing.ControlReferences.Any(reference => reference.ApplicationId == applicationId && reference.ControlId == controlId))
                throw Failure(AutomationProjectManagementErrorCode.UnknownControlReference,
                    $"Project version '{version}' has no reference to control '{controlId}' in application '{applicationId}'.", projectId);

            var updated = CloneReferences(existing);
            var updatedReference = updated.ControlReferences.Single(reference =>
                reference.ApplicationId == applicationId && reference.ControlId == controlId);
            updatedReference.Version = controlVersion;
            var manager = CreateReferenceManager(project, versionInfo);
            manager.SetProjectReferences(updated);
            await manager.UpdateControlReferenceAsync(updatedReference).ConfigureAwait(false);
            var persisted = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
            var revision = GetReferencesRevision(projectId, versionInfo, persisted);
            var detail = catalog.GetProjectVersion(projectId, version);
            return detail with { Revision = revision };
        }, cancellationToken);

    private async Task<T> ExecuteWriteAsync<T>(string projectId, Version version, string expectedRevision,
        Func<AutomationProject, VersionInfo, ProjectReferences, Task<T>> write, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw Failure(AutomationProjectManagementErrorCode.InvalidProjectId, "Project ID must not be empty.", projectId);
        if (version == null)
            throw Failure(AutomationProjectManagementErrorCode.InvalidVersion, "A project version is required.", projectId);

        using var activity = Telemetry.DefaultSource?.StartActivity("AutomationProjectReferenceWrite", ActivityKind.Internal);
        activity?.SetTag("ProjectId", projectId);
        activity?.SetTag("ProjectVersion", version.ToString());
        try
        {
            return await writeCoordinator.ExecuteAsync(projectId, version, async () =>
            {
                var (project, versionInfo) = GetProjectVersion(projectId, version);
                if (!versionInfo.IsActive)
                    throw Failure(AutomationProjectManagementErrorCode.PublishedVersionNotEditable,
                        $"Published project version '{version}' cannot be changed.", projectId);
                var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                var currentRevision = GetReferencesRevision(projectId, versionInfo, references);
                if (string.IsNullOrWhiteSpace(expectedRevision))
                    throw Failure(AutomationProjectManagementErrorCode.RevisionRequired,
                        "Supply the revision returned by get_automation_project_references or the last successful reference write.", projectId);
                if (!string.Equals(currentRevision, expectedRevision, StringComparison.Ordinal))
                    throw Failure(AutomationProjectManagementErrorCode.RevisionConflict,
                        "The project version or its authoritative reference snapshot changed since the supplied revision was read.", projectId);
                return await write(project, versionInfo, references).ConfigureAwait(false);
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
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            logger.Error(exception, "Reference update failed for automation project {ProjectId}, version {ProjectVersion}",
                projectId, version);
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Could not update references for project '{projectId}' version '{version}': {exception.Message}", projectId, exception);
        }
    }

    private (AutomationProject Project, VersionInfo VersionInfo) GetProjectVersion(string projectId, Version version)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw Failure(AutomationProjectManagementErrorCode.InvalidProjectId, "Project ID must not be empty.", projectId);
        if (version == null)
            throw Failure(AutomationProjectManagementErrorCode.InvalidVersion, "A project version is required.", projectId);
        try { _ = catalog.GetProjectVersion(projectId, version); }
        catch (AutomationProjectCatalogException exception)
        {
            var code = exception.Code == AutomationProjectCatalogErrorCode.UnknownProject
                ? AutomationProjectManagementErrorCode.UnknownProject : AutomationProjectManagementErrorCode.UnknownVersion;
            throw Failure(code, exception.Message, projectId, exception);
        }
        catch (ArgumentException exception)
        {
            throw Failure(AutomationProjectManagementErrorCode.InvalidProjectId, exception.Message, projectId, exception);
        }
        var project = projectDataManager.GetProjectById(projectId);
        var versionInfo = project?.AvailableVersions.SingleOrDefault(candidate => candidate.Version.Equals(version));
        if (project == null || versionInfo == null)
            throw Failure(project == null ? AutomationProjectManagementErrorCode.UnknownProject : AutomationProjectManagementErrorCode.UnknownVersion,
                project == null ? $"Automation project '{projectId}' is not available." : $"Version '{version}' is not available for project '{projectId}'.", projectId);
        return (project, versionInfo);
    }

    private string GetReferencesRevision(string projectId, VersionInfo versionInfo, ProjectReferences references)
    {
        var projectRevision = projectDataManager.GetProjectVersionRevision(projectId, versionInfo);
        var snapshot = serializer.Serialize(references);
        var bytes = Encoding.UTF8.GetBytes(projectRevision + "\0" + snapshot);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private IReferenceManager CreateReferenceManager(AutomationProject project, VersionInfo versionInfo)
    {
        var fileSystem = new ProjectFileSystem(serializer, applicationSettings);
        fileSystem.Initialize(project, versionInfo);
        return referenceManagerFactory.CreateReferenceManager(project.ProjectId, versionInfo.Version.ToString(), fileSystem);
    }

    private static ProjectReferences CloneReferences(ProjectReferences source) => new()
    {
        EditorReferences = (EditorReferences)source.EditorReferences.Clone(),
        ControlReferences = source.ControlReferences.Select(reference => new ControlReference(reference.ApplicationId,
            reference.ControlId, reference.Version)).ToList(),
        PrefabReferences = source.PrefabReferences.ToList(),
        Fixtures = source.Fixtures.ToList(),
        TestDataSources = source.TestDataSources
    };

    private static AutomationProjectReferencesDetail CreateDetail(string projectId, Version version, string revision,
        EditorReferences references) => new(projectId, version.ToString(), revision,
        references.CommonEditorReferences.ToArray(), references.CodeEditorReferences.ToArray(),
        references.ScriptEditorReferences.ToArray(), references.ScriptEngineReferences.ToArray(),
        references.ScriptImports.ToArray(), references.WhiteListedReferences.ToArray());

    private static AutomationProjectManagementException Failure(AutomationProjectManagementErrorCode code, string message,
        string projectId, Exception? innerException = null) => new(code, message, projectId, innerException);
}
