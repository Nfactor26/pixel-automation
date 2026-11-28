#nullable enable
using Pixel.Automation.Core.Models;
using Pixel.Persistence.Services.Client.Interfaces;
using System.Collections.Concurrent;

namespace Pixel.Automation.Projects;

/// <summary>Reads local automation project metadata without opening or initializing a project workspace.</summary>
public sealed class AutomationProjectCatalog : IAutomationProjectCatalog
{
    private readonly IProjectDataManager projectDataManager;

    /// <summary>Creates a catalog backed by the local project metadata.</summary>
    public AutomationProjectCatalog(IProjectDataManager projectDataManager)
    {
        this.projectDataManager = projectDataManager ?? throw new ArgumentNullException(nameof(projectDataManager));
    }

    /// <summary>Lists locally available projects and their version metadata in stable order.</summary>
    public IReadOnlyList<AutomationProjectSummary> ListProjects() => projectDataManager.GetAllProjects()
        .Select(CreateSummary)
        .OrderBy(project => project.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(project => project.ProjectId, StringComparer.Ordinal)
        .ToArray();

    /// <summary>Reads one project's metadata and an exact available version.</summary>
    public AutomationProjectVersionDetail GetProjectVersion(string projectId, Version version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(version);

        var project = projectDataManager.GetProjectById(projectId);
        if (project == null)
            throw new AutomationProjectCatalogException(AutomationProjectCatalogErrorCode.UnknownProject,
                projectId, null, $"Automation project '{projectId}' is not present in the local project catalog.");

        var versionInfo = project.AvailableVersions.SingleOrDefault(candidate => candidate.Version.Equals(version));
        if (versionInfo == null)
            throw new AutomationProjectCatalogException(AutomationProjectCatalogErrorCode.UnknownVersion,
                projectId, version.ToString(), $"Version '{version}' is not available for automation project '{projectId}'.");

        return new AutomationProjectVersionDetail(CreateSummary(project), CreateVersionSummary(versionInfo),
            projectDataManager.GetProjectVersionRevision(projectId, versionInfo));
    }

    private static AutomationProjectSummary CreateSummary(AutomationProject project)
    {
        var versions = project.AvailableVersions
            .OrderBy(version => version.Version)
            .Select(CreateVersionSummary)
            .ToArray();
        return new AutomationProjectSummary(project.ProjectId, project.Name, versions,
            project.LatestActiveVersion?.Version.ToString());
    }

    private static AutomationProjectVersionSummary CreateVersionSummary(VersionInfo version) =>
        new(version.Version.ToString(), version.IsActive, version.IsPublished);
}

public interface IAutomationProjectCatalog
{
    IReadOnlyList<AutomationProjectSummary> ListProjects();
    AutomationProjectVersionDetail GetProjectVersion(string projectId, Version version);
}

/// <summary>A stable project and version listing for MCP discovery.</summary>
public sealed record AutomationProjectSummary(string ProjectId, string Name,
    IReadOnlyList<AutomationProjectVersionSummary> AvailableVersions, string? LatestActiveVersion);

/// <summary>One available project's version and publication state.</summary>
public sealed record AutomationProjectVersionSummary(string Version, bool IsActive, bool IsPublished);

/// <summary>A project summary paired with the exact requested version.</summary>
public sealed record AutomationProjectVersionDetail(AutomationProjectSummary Project,
    AutomationProjectVersionSummary RequestedVersion, string Revision, string? Warning = null);

public sealed record AutomationProjectPublishResult(string ProjectId, string Version, string Revision,
    string AssemblyName, bool IsPublished, string? SuccessorVersion,
    IReadOnlyList<string> UncheckedDependents, string? Warning = null);

public interface IAutomationProjectPublishService
{
    Task<AutomationProjectPublishResult> PublishAsync(string projectId, Version version, string expectedRevision,
        CancellationToken cancellationToken = default, Func<Task>? validateBeforePublish = null);
}

/// <summary>Creates and coordinates mutations for Designer automation projects.</summary>
public interface IAutomationProjectManagementService
{
    Task<AutomationProjectVersionDetail> CreateProjectAsync(string name, CancellationToken cancellationToken = default);
    Task<AutomationProjectVersionDetail> SaveProjectAsync(string projectId, Version version, string expectedRevision,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectVersionDetail> ReloadProjectAsync(string projectId, Version version, string expectedRevision,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectPublishResult> PublishProjectAsync(string projectId, Version version,
        string expectedRevision, CancellationToken cancellationToken = default);
    Task<AutomationProjectReferencesDetail> GetProjectReferencesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectReferencesDetail> UpdateProjectReferencesAsync(string projectId, Version version,
        string expectedRevision, EditorReferencesUpdate update, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AutomationProjectControlReference>> ListControlReferencesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectVersionDetail> SetControlReferenceVersionAsync(string projectId, Version version,
        string expectedRevision, string applicationId, string controlId, Version controlVersion,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectFixtureList> ListTestFixturesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectFixtureDetail> GetTestFixtureAsync(string projectId, Version version, string fixtureId,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectFixtureDetail> CreateTestFixtureAsync(string projectId, Version version,
        string expectedRevision, AutomationProjectFixtureCreateRequest request, CancellationToken cancellationToken = default);
    Task<AutomationProjectFixtureDetail> UpdateTestFixtureAsync(string projectId, Version version,
        string expectedRevision, string fixtureId, AutomationProjectFixtureUpdateRequest request,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectVersionDetail> DeleteTestFixtureAsync(string projectId, Version version,
        string expectedRevision, string fixtureId, bool confirmDeleteOwnedTests,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectTestCaseList> ListTestCasesAsync(string projectId, Version version, string fixtureId, CancellationToken cancellationToken = default);
    Task<AutomationProjectTestCaseDetail> GetTestCaseAsync(string projectId, Version version, string fixtureId, string testCaseId, CancellationToken cancellationToken = default);
    Task<AutomationProjectTestCaseDetail> CreateTestCaseAsync(string projectId, Version version, string fixtureId, string expectedRevision, AutomationProjectTestCaseCreateRequest request, CancellationToken cancellationToken = default);
    Task<AutomationProjectTestCaseDetail> UpdateTestCaseAsync(string projectId, Version version, string fixtureId, string testCaseId, string expectedRevision, AutomationProjectTestCaseUpdateRequest request, CancellationToken cancellationToken = default);
    Task<AutomationProjectTestCaseDetail> AssignTestCaseDataSourceAsync(string projectId, Version version, string fixtureId,
        string testCaseId, string dataSourceId, string expectedRevision, CancellationToken cancellationToken = default);
    Task<AutomationProjectVersionDetail> DeleteTestCaseAsync(string projectId, Version version, string fixtureId, string testCaseId, string expectedRevision, string? recoveryCaseId = null, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataModelFileList> ListDataModelFilesAsync(string projectId, Version version, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataModelFileResult> GetDataModelFileAsync(string projectId, Version version, string fileName, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataModelWriteResult> AddDataModelFilesAsync(string projectId, Version version, string expectedRevision, IReadOnlyList<AutomationProjectDataModelFile> files, bool allowBreakingChanges = false, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataModelWriteResult> UpdateDataModelFilesAsync(string projectId, Version version, string expectedRevision, IReadOnlyList<AutomationProjectDataModelFile> files, bool allowBreakingChanges = false, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataModelWriteResult> ReconcileDataModelFilesAsync(string projectId, Version version, string recoveryId, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceList> ListDataSourcesAsync(string projectId, Version version, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> EnsureEmptyDataSourceAsync(string projectId, Version version, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> GetDataSourceAsync(string projectId, Version version, string dataSourceId, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> CreateDataSourceAsync(string projectId, Version version, string expectedRevision, AutomationProjectDataSourceCreateRequest request, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> UpdateDataSourceAsync(string projectId, Version version, string dataSourceId, string expectedRevision, AutomationProjectDataSourceUpdateRequest request, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDetail> RenameDataSourceAsync(string projectId, Version version, string dataSourceId, string expectedRevision, string name, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceDeleteResult> DeleteDataSourceAsync(string projectId, Version version, string dataSourceId, string expectedRevision, string? recoverySourceId = null, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceGroups> ListDataSourceGroupsAsync(string projectId, Version version, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceGroups> CreateDataSourceGroupAsync(string projectId, Version version, string expectedRevision, string groupName, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceGroups> RenameDataSourceGroupAsync(string projectId, Version version, string expectedRevision, string groupName, string newGroupName, CancellationToken cancellationToken = default);
    Task<AutomationProjectDataSourceGroups> MoveDataSourceAsync(string projectId, Version version, string expectedRevision, string dataSourceId, string targetGroup, CancellationToken cancellationToken = default);
}

/// <summary>Optional editor reference collections; null retains the persisted collection.</summary>
public sealed record EditorReferencesUpdate(IReadOnlyList<string>? CommonEditorReferences = null,
    IReadOnlyList<string>? CodeEditorReferences = null, IReadOnlyList<string>? ScriptEditorReferences = null,
    IReadOnlyList<string>? ScriptEngineReferences = null, IReadOnlyList<string>? ScriptImports = null,
    IReadOnlyList<string>? WhiteListedReferences = null);

/// <summary>The complete reference state for one exact project version.</summary>
public sealed record AutomationProjectReferencesDetail(string ProjectId, string Version, string Revision,
    IReadOnlyList<string> CommonEditorReferences, IReadOnlyList<string> CodeEditorReferences,
    IReadOnlyList<string> ScriptEditorReferences, IReadOnlyList<string> ScriptEngineReferences,
    IReadOnlyList<string> ScriptImports, IReadOnlyList<string> WhiteListedReferences, string? Warning = null);

/// <summary>A selected application control revision used by one project version.</summary>
public sealed record AutomationProjectControlReference(string ApplicationId, string ControlId, string? Version);

/// <summary>Serializes writes and reloads for an exact project version.</summary>
public interface IAutomationProjectWriteCoordinator
{
    Task<T> ExecuteProjectAsync<T>(string projectId, Func<Task<T>> action,
        CancellationToken cancellationToken = default);
    Task<T> ExecuteAsync<T>(string projectId, Version version, Func<Task<T>> action,
        CancellationToken cancellationToken = default);
    Task ExecuteAsync(string projectId, Version version, Func<Task> action,
        CancellationToken cancellationToken = default);
}

public sealed class AutomationProjectWriteCoordinator : IAutomationProjectWriteCoordinator
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> versionLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> projectLocks = new(StringComparer.Ordinal);

    public async Task<T> ExecuteProjectAsync<T>(string projectId, Func<Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(action);
        var projectLock = projectLocks.GetOrAdd(projectId, _ => new SemaphoreSlim(1, 1));
        await projectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await action().ConfigureAwait(false); }
        finally { projectLock.Release(); }
    }

    public async Task<T> ExecuteAsync<T>(string projectId, Version version, Func<Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(action);

        var key = $"{projectId}\0{version}";
        var versionLock = this.versionLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await versionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            versionLock.Release();
        }
    }

    public async Task ExecuteAsync(string projectId, Version version, Func<Task> action,
        CancellationToken cancellationToken = default)
    {
        await ExecuteAsync<object>(projectId, version, async () =>
        {
            await action().ConfigureAwait(false);
            return null!;
        }, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>A conflict or validation failure from a project mutation.</summary>
public sealed class AutomationProjectManagementException : Exception
{
    public AutomationProjectManagementErrorCode Code { get; }
    public string? ProjectId { get; }
    public string? EntityId { get; }
    public string? CurrentRevision { get; }
    public AutomationProjectDataModelImpact? DataModelImpact { get; }
    public IReadOnlyList<string>? Diagnostics { get; }

    public AutomationProjectManagementException(AutomationProjectManagementErrorCode code, string message, string? projectId = null,
        Exception? innerException = null, string? entityId = null, string? currentRevision = null,
        AutomationProjectDataModelImpact? dataModelImpact = null, IReadOnlyList<string>? diagnostics = null) : base(message, innerException)
    {
        Code = code;
        ProjectId = projectId;
        EntityId = entityId;
        CurrentRevision = currentRevision;
        DataModelImpact = dataModelImpact;
        Diagnostics = diagnostics;
    }
}

/// <summary>The reason an automation project catalog lookup failed.</summary>
public enum AutomationProjectCatalogErrorCode
{
    /// <summary>The project ID is not present in local metadata.</summary>
    UnknownProject,
    /// <summary>The project exists but does not expose the requested exact version.</summary>
    UnknownVersion
}

/// <summary>Describes a missing project or exact version in the local catalog.</summary>
public sealed class AutomationProjectCatalogException : Exception
{
    public AutomationProjectCatalogErrorCode Code { get; }
    public string ProjectId { get; }
    public string? Version { get; }

    public AutomationProjectCatalogException(AutomationProjectCatalogErrorCode code, string projectId,
        string? version, string message) : base(message)
    {
        Code = code;
        ProjectId = projectId;
        Version = version;
    }
}
