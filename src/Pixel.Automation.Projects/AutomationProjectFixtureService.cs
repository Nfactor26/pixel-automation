#nullable enable
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Components.TestCase;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Reference.Manager.Contracts;
using Pixel.Persistence.Services.Client.Interfaces;
using Serilog;

namespace Pixel.Automation.Projects;

public interface IAutomationProjectFixtureService
{
    Task<AutomationProjectFixtureList> ListFixturesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectFixtureDetail> GetFixtureAsync(string projectId, Version version, string fixtureId,
        CancellationToken cancellationToken = default);
    Task<ProjectReferences> GetFixtureReferencesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default);
    Task<AutomationProjectFixtureDetail> CreateFixtureAsync(string projectId, Version version, string expectedRevision,
        AutomationProjectFixtureCreateRequest request, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null);
    Task<AutomationProjectFixtureDetail> UpdateFixtureAsync(string projectId, Version version, string expectedRevision,
        string fixtureId, AutomationProjectFixtureUpdateRequest request, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null);
    Task<AutomationProjectVersionDetail> DeleteFixtureAsync(string projectId, Version version, string expectedRevision,
        string fixtureId, bool confirmDeleteOwnedTests, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null);
}

/// <summary>Prevents fixture writes from racing with an active Designer edit of that fixture.</summary>
public interface IAutomationProjectFixtureMutationGuard
{
    Task EnsureFixtureCanChangeAsync(string projectId, Version version, string fixtureId,
        CancellationToken cancellationToken = default);
}

public sealed record AutomationProjectFixtureList(string ProjectId, string Version, string Revision,
    IReadOnlyList<AutomationProjectFixtureSummary> Items);

public sealed record AutomationProjectFixtureSummary(string FixtureId, string DisplayName, string Category,
    string? Description, int Order, bool IsMuted, int PostDelay, int DelayFactor, int TestCaseCount,
    IReadOnlyDictionary<string, string> Tags);

public sealed record AutomationProjectFixtureDetail(string ProjectId, string Version, string Revision,
    string FixtureId, string DisplayName, string Category, string? Description, int Order, bool IsMuted,
    int PostDelay, int DelayFactor, IReadOnlyList<string> TestCaseIds, IReadOnlyDictionary<string, string> Tags,
    string? Warning = null);

public sealed record AutomationProjectFixtureCreateRequest(string? DisplayName = null, string? Category = null,
    string? Description = null, int? Order = null, bool? IsMuted = null, int? PostDelay = null,
    int? DelayFactor = null, IReadOnlyDictionary<string, string>? Tags = null, string? RecoveryFixtureId = null);

public sealed record AutomationProjectFixtureUpdateRequest(string? DisplayName = null, string? Category = null,
    string? Description = null, int? Order = null, bool? IsMuted = null, int? PostDelay = null,
    int? DelayFactor = null, IReadOnlyDictionary<string, string>? Tags = null);

/// <summary>Fixture metadata operations over one exact persisted project version.</summary>
public sealed class AutomationProjectFixtureService : IAutomationProjectFixtureService
{
    private const string DeleteMarkerSuffix = ".fixture-delete.pending";
    private readonly IAutomationProjectCatalog catalog;
    private readonly IProjectDataManager projectDataManager;
    private readonly IDataManagerFactory assetsFactory;
    private readonly IReferenceManagerFactory referenceManagerFactory;
    private readonly ISerializer serializer;
    private readonly IApplicationFileSystem applicationFileSystem;
    private readonly ApplicationSettings applicationSettings;
    private readonly IAutomationProjectWriteCoordinator writeCoordinator;
    private readonly IAutomationProjectFixtureMutationGuard? mutationGuard;
    private readonly ILogger logger = Log.ForContext<AutomationProjectFixtureService>();

    public AutomationProjectFixtureService(IAutomationProjectCatalog catalog, IProjectDataManager projectDataManager,
        IDataManagerFactory assetsFactory, IReferenceManagerFactory referenceManagerFactory, ISerializer serializer,
        IApplicationFileSystem applicationFileSystem, ApplicationSettings applicationSettings,
        IAutomationProjectWriteCoordinator writeCoordinator, IAutomationProjectFixtureMutationGuard? mutationGuard = null)
    {
        this.catalog = catalog;
        this.projectDataManager = projectDataManager;
        this.assetsFactory = assetsFactory;
        this.referenceManagerFactory = referenceManagerFactory;
        this.serializer = serializer;
        this.applicationFileSystem = applicationFileSystem;
        this.applicationSettings = applicationSettings;
        this.writeCoordinator = writeCoordinator;
        this.mutationGuard = mutationGuard;
    }

    public async Task<AutomationProjectFixtureList> ListFixturesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default)
    {
        var (project, versionInfo) = Resolve(projectId, version);
        try
        {
            var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
            var assets = CreateAssetsManager(project, versionInfo);
            var fixtures = new List<AutomationProjectFixtureSummary>();
            foreach (var fixtureId in references.Fixtures)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fixture = await ReadFixtureAsync(project, versionInfo, assets, fixtureId).ConfigureAwait(false);
                fixtures.Add(ToSummary(fixture));
            }
            return new AutomationProjectFixtureList(projectId, version.ToString(), GetFixtureRevision(projectId, versionInfo, references),
                fixtures.OrderBy(fixture => fixture.Order).ThenBy(fixture => fixture.DisplayName, StringComparer.Ordinal).ToArray());
        }
        catch (AutomationProjectManagementException) { throw; }
        catch (Exception exception)
        {
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Could not list fixtures for project '{projectId}' version '{version}': {exception.Message}", projectId, exception);
        }
    }

    public async Task<AutomationProjectFixtureDetail> GetFixtureAsync(string projectId, Version version, string fixtureId,
        CancellationToken cancellationToken = default)
    {
        var (project, versionInfo) = Resolve(projectId, version);
        ValidateFixtureId(fixtureId, projectId);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
            if (!references.Fixtures.Contains(fixtureId, StringComparer.Ordinal))
                throw FixtureFailure(AutomationProjectManagementErrorCode.UnknownFixture,
                    $"Fixture '{fixtureId}' is not a member of project '{projectId}' version '{version}'.", projectId, fixtureId);
            var fixture = await ReadFixtureAsync(project, versionInfo, CreateAssetsManager(project, versionInfo), fixtureId)
                .ConfigureAwait(false);
            return ToDetail(projectId, version,
                GetFixtureSnapshotRevision(projectId, versionInfo, references, fixture), fixture);
        }
        catch (AutomationProjectManagementException) { throw; }
        catch (Exception exception)
        {
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Could not read fixture '{fixtureId}': {exception.Message}", projectId, exception);
        }
    }

    public async Task<ProjectReferences> GetFixtureReferencesAsync(string projectId, Version version,
        CancellationToken cancellationToken = default)
    {
        var (project, versionInfo) = Resolve(projectId, version);
        cancellationToken.ThrowIfCancellationRequested();
        return await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
    }

    public Task<AutomationProjectFixtureDetail> CreateFixtureAsync(string projectId, Version version, string expectedRevision,
        AutomationProjectFixtureCreateRequest request, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null) =>
        ExecuteWriteAsync(projectId, version, expectedRevision, async (project, versionInfo, references) =>
        {
            ArgumentNullException.ThrowIfNull(request);
            var versionDirectory = this.applicationFileSystem.GetAutomationProjectWorkingDirectory(project, versionInfo);
            Directory.CreateDirectory(versionDirectory);
            PendingFixture? pending = null;
            TestFixture fixture;
            if (request.RecoveryFixtureId is { } recoveryFixtureId)
            {
                ValidateFixtureId(recoveryFixtureId, projectId);
                var markerPath = CreateMarkerPath(versionDirectory, recoveryFixtureId);
                if (!File.Exists(markerPath))
                    throw FixtureFailure(AutomationProjectManagementErrorCode.FixtureRecoveryNotFound,
                        $"No pending fixture create exists for recoveryFixtureId '{recoveryFixtureId}'.", projectId, recoveryFixtureId);
                fixture = serializer.Deserialize<TestFixture>(markerPath);
                if (!string.Equals(fixture.FixtureId, recoveryFixtureId, StringComparison.Ordinal) ||
                    (request.DisplayName != null && !string.Equals(fixture.DisplayName, request.DisplayName.Trim(), StringComparison.Ordinal)))
                    throw FixtureFailure(AutomationProjectManagementErrorCode.FixtureRecoveryIdentityMismatch,
                        $"The pending fixture marker does not match recoveryFixtureId '{recoveryFixtureId}' and the supplied displayName.",
                        projectId, recoveryFixtureId);
                pending = new PendingFixture(fixture, markerPath);
                var fixtures = await ReadFixturesAsync(project, versionInfo,
                    references.Fixtures.Where(id => !string.Equals(id, fixture.FixtureId, StringComparison.Ordinal)))
                    .ConfigureAwait(false);
                ValidateFixture(fixture, fixtures, projectId, fixture.FixtureId);
            }
            else
            {
                fixture = CreateFixture(request, references.Fixtures.Count + 1);
                var fixtures = await ReadFixturesAsync(project, versionInfo, references.Fixtures).ConfigureAwait(false);
                ValidateFixture(fixture, fixtures, projectId, null);
                var markerPath = CreateMarkerPath(versionDirectory, fixture.FixtureId);
                serializer.Serialize(markerPath, fixture);
                pending = new PendingFixture(fixture, markerPath);
            }

            if (validateBeforeWrite != null)
                await validateBeforeWrite().ConfigureAwait(false);
            using var activity = StartFixtureActivity("CreateAutomationProjectFixture", projectId, version, fixture.FixtureId);
            try
            {
                var assets = CreateAssetsManager(project, versionInfo);
                await assets.EnsureTestFixtureCreatedAsync(fixture).ConfigureAwait(false);
                var referenceManager = CreateReferenceManager(project, versionInfo);
                referenceManager.SetProjectReferences(CloneReferences(references));
                referenceManager.AddFixture(fixture.FixtureId);
                var persistedReferences = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                referenceManager.SetProjectReferences(persistedReferences);
                referenceManager.SaveProjectReferences();
                File.Delete(pending!.MarkerPath);
                var revision = GetFixtureRevision(projectId, versionInfo, persistedReferences);
                logger.Information("Created fixture {FixtureId} for automation project {ProjectId}, version {ProjectVersion}",
                    fixture.FixtureId, projectId, version);
                return ToDetail(projectId, version, revision, fixture);
            }
            catch (Exception exception)
            {
                var currentRevision = await TryGetFixtureRevisionAsync(projectId, project, versionInfo).ConfigureAwait(false);
                activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
                logger.Error(exception, "Fixture {FixtureId} creation partially failed for automation project {ProjectId}, version {ProjectVersion}",
                    fixture.FixtureId, projectId, version);
                throw FixtureFailure(AutomationProjectManagementErrorCode.FixturePartialFailure,
                    $"Fixture '{fixture.FixtureId}' was partially created. Read the revision from get_automation_project_references and retry create_test_fixture with recoveryFixtureId '{fixture.FixtureId}' and the same displayName. Cause: {exception.Message}",
                    projectId, fixture.FixtureId, exception, currentRevision);
            }
        }, cancellationToken, validateBeforeWrite);

    public Task<AutomationProjectFixtureDetail> UpdateFixtureAsync(string projectId, Version version, string expectedRevision,
        string fixtureId, AutomationProjectFixtureUpdateRequest request, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null) =>
        ExecuteWriteAsync(projectId, version, expectedRevision, async (project, versionInfo, references) =>
        {
            ValidateFixtureId(fixtureId, projectId);
            ArgumentNullException.ThrowIfNull(request);
            if (!references.Fixtures.Contains(fixtureId, StringComparer.Ordinal))
                throw FixtureFailure(AutomationProjectManagementErrorCode.UnknownFixture,
                    $"Fixture '{fixtureId}' is not a member of project '{projectId}' version '{version}'.", projectId, fixtureId);
            var assets = CreateAssetsManager(project, versionInfo);
            var fixture = await ReadFixtureAsync(project, versionInfo, assets, fixtureId).ConfigureAwait(false);
            EnsureExpectedRevision(expectedRevision,
                GetFixtureSnapshotRevision(projectId, versionInfo, references, fixture), projectId,
                $"Fixture '{fixtureId}' changed since get_test_fixture returned its revision.");
            var existingFixtures = await ReadFixturesAsync(project, versionInfo, references.Fixtures).ConfigureAwait(false);
            ApplyUpdate(fixture, request);
            ValidateFixture(fixture, existingFixtures, projectId, fixtureId);
            var path = FixtureFilePath(project, versionInfo, fixtureId);
            var originalBytes = File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : null;
            if (validateBeforeWrite != null)
                await validateBeforeWrite().ConfigureAwait(false);
            using var activity = StartFixtureActivity("UpdateAutomationProjectFixture", projectId, version, fixtureId);
            try
            {
                await assets.UpdateTestFixtureAsync(fixture).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                string? restoreWarning = null;
                if (originalBytes != null)
                {
                    try
                    {
                        await File.WriteAllBytesAsync(path, originalBytes, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception restoreException)
                    {
                        restoreWarning = $" Local metadata restore also failed: {restoreException.Message}";
                    }
                }
                activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
                logger.Error(exception, "Fixture {FixtureId} metadata update partially failed for automation project {ProjectId}, version {ProjectVersion}",
                    fixtureId, projectId, version);
                throw FixtureFailure(AutomationProjectManagementErrorCode.FixturePartialFailure,
                    $"Fixture '{fixtureId}' metadata persistence was interrupted. Re-read it with get_test_fixture before retrying. Cause: {exception.Message}{restoreWarning}",
                    projectId, fixtureId, exception,
                    await TryGetFixtureSnapshotRevisionAsync(projectId, project, versionInfo, fixtureId, fixture)
                        .ConfigureAwait(false));
            }

            logger.Information("Updated fixture {FixtureId} metadata for automation project {ProjectId}, version {ProjectVersion}",
                fixtureId, projectId, version);
            try
            {
                var currentReferences = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                return ToDetail(projectId, version,
                    GetFixtureSnapshotRevision(projectId, versionInfo, currentReferences, fixture), fixture);
            }
            catch (Exception exception)
            {
                activity?.SetStatus(ActivityStatusCode.Error, $"Readback failed after commit: {exception.GetType().Name}");
                logger.Warning(exception, "Fixture {FixtureId} was committed for {ProjectId} version {ProjectVersion}, but revision readback failed",
                    fixtureId, projectId, version);
                return ToDetail(projectId, version, string.Empty, fixture) with
                {
                    Warning = $"Fixture '{fixtureId}' was committed, but post-write revision readback failed. Call get_test_fixture before the next write."
                };
            }
        }, cancellationToken, validateBeforeWrite, validateReferenceRevision: false);

    public Task<AutomationProjectVersionDetail> DeleteFixtureAsync(string projectId, Version version,
        string expectedRevision, string fixtureId, bool confirmDeleteOwnedTests,
        CancellationToken cancellationToken = default, Func<Task>? validateBeforeWrite = null) =>
        ExecuteWriteAsync(projectId, version, expectedRevision, async (project, versionInfo, references) =>
        {
            ValidateFixtureId(fixtureId, projectId);
            var versionDirectory = this.applicationFileSystem.GetAutomationProjectWorkingDirectory(project, versionInfo);
            Directory.CreateDirectory(versionDirectory);
            var markerPath = Path.Combine(versionDirectory, $"{fixtureId}{DeleteMarkerSuffix}");
            var isRecovery = File.Exists(markerPath);
            PendingFixtureDelete pendingDelete;
            if (isRecovery)
            {
                pendingDelete = serializer.Deserialize<PendingFixtureDelete>(markerPath);
                if (pendingDelete.FixtureId != fixtureId || pendingDelete.Fixture.FixtureId != fixtureId)
                    throw FixtureFailure(AutomationProjectManagementErrorCode.FixtureRecoveryIdentityMismatch,
                        $"The pending fixture delete marker does not match fixtureId '{fixtureId}'.", projectId, fixtureId);
                if (pendingDelete.Fixture.TestCases.Count > 0 && !pendingDelete.ConfirmDeleteOwnedTests)
                    throw FixtureFailure(AutomationProjectManagementErrorCode.FixtureDeletionConfirmationRequired,
                        $"Fixture '{fixtureId}' owns tests, but its pending delete marker has no recorded confirmation.", projectId, fixtureId);
                EnsureExpectedRevision(expectedRevision,
                    GetFixtureSnapshotRevision(projectId, versionInfo, references, pendingDelete.Fixture), projectId,
                    $"Pending deletion for fixture '{fixtureId}' changed since its recovery revision was issued.");
            }
            else
            {
                if (!references.Fixtures.Contains(fixtureId, StringComparer.Ordinal))
                    throw FixtureFailure(AutomationProjectManagementErrorCode.UnknownFixture,
                        $"Fixture '{fixtureId}' is not a member of project '{projectId}' version '{version}'.", projectId, fixtureId);
                var fixture = await ReadFixtureAsync(project, versionInfo, CreateAssetsManager(project, versionInfo), fixtureId)
                    .ConfigureAwait(false);
                EnsureExpectedRevision(expectedRevision,
                    GetFixtureSnapshotRevision(projectId, versionInfo, references, fixture), projectId,
                    $"Fixture '{fixtureId}' changed since get_test_fixture returned its revision.");
                if (fixture.TestCases.Count > 0 && !confirmDeleteOwnedTests)
                    throw FixtureFailure(AutomationProjectManagementErrorCode.FixtureDeletionConfirmationRequired,
                        $"Fixture '{fixtureId}' owns {fixture.TestCases.Count} test case(s). Set confirmDeleteOwnedTests to true to delete the fixture and its tests.",
                        projectId, fixtureId);
                pendingDelete = new PendingFixtureDelete
                {
                    FixtureId = fixtureId,
                    Fixture = fixture,
                    ConfirmDeleteOwnedTests = confirmDeleteOwnedTests
                };
                if (validateBeforeWrite != null)
                    await validateBeforeWrite().ConfigureAwait(false);
                serializer.Serialize(markerPath, pendingDelete);
            }

            if (isRecovery && validateBeforeWrite != null)
                await validateBeforeWrite().ConfigureAwait(false);
            using var activity = StartFixtureActivity("DeleteAutomationProjectFixture", projectId, version, fixtureId);
            try
            {
                await CreateAssetsManager(project, versionInfo).EnsureTestFixtureDeletedAsync(pendingDelete.Fixture).ConfigureAwait(false);
                var referenceManager = CreateReferenceManager(project, versionInfo);
                referenceManager.SetProjectReferences(CloneReferences(references));
                referenceManager.DeleteFixture(fixtureId);
                var persistedReferences = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                referenceManager.SetProjectReferences(persistedReferences);
                referenceManager.SaveProjectReferences();
                File.Delete(markerPath);
                logger.Information("Deleted fixture {FixtureId} for automation project {ProjectId}, version {ProjectVersion}",
                    fixtureId, projectId, version);
                var detail = catalog.GetProjectVersion(projectId, version) with
                {
                    Revision = GetFixtureRevision(projectId, versionInfo, persistedReferences)
                };
                return detail;
            }
            catch (Exception exception)
            {
                activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
                logger.Error(exception, "Fixture {FixtureId} deletion partially failed for automation project {ProjectId}, version {ProjectVersion}",
                    fixtureId, projectId, version);
                throw FixtureFailure(AutomationProjectManagementErrorCode.FixturePartialFailure,
                    $"Fixture '{fixtureId}' deletion was partially committed. Retry delete_test_fixture with the recovery revision in this error's currentRevision field. Cause: {exception.Message}",
                    projectId, fixtureId, exception,
                    await TryGetFixtureSnapshotRevisionAsync(projectId, project, versionInfo, fixtureId, pendingDelete.Fixture)
                        .ConfigureAwait(false));
            }
        }, cancellationToken, validateBeforeWrite, validateReferenceRevision: false);

    private async Task<T> ExecuteWriteAsync<T>(string projectId, Version version, string expectedRevision,
        Func<AutomationProject, VersionInfo, ProjectReferences, Task<T>> operation, CancellationToken cancellationToken,
        Func<Task>? validateBeforeWrite, bool validateReferenceRevision = true)
    {
        ArgumentNullException.ThrowIfNull(version);
        using var activity = Telemetry.DefaultSource?.StartActivity("AutomationProjectFixtureWrite", ActivityKind.Internal);
        activity?.SetTag("ProjectId", projectId);
        activity?.SetTag("ProjectVersion", version.ToString());
        try
        {
            return await writeCoordinator.ExecuteAsync(projectId, version!, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (project, versionInfo) = Resolve(projectId, version!);
                if (!versionInfo.IsActive)
                    throw Failure(AutomationProjectManagementErrorCode.PublishedVersionNotEditable,
                        $"Published project version '{version}' cannot be changed.", projectId);
                var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(expectedRevision))
                    throw Failure(AutomationProjectManagementErrorCode.RevisionRequired,
                        validateReferenceRevision
                            ? "Supply the revision returned by get_automation_project_references or the last successful create write."
                            : "Supply the revision returned by get_test_fixture or the pending-delete recovery revision.", projectId);
                if (validateReferenceRevision)
                {
                    var currentRevision = GetFixtureRevision(projectId, versionInfo, references);
                    EnsureExpectedRevision(expectedRevision, currentRevision, projectId,
                        "The project version or authoritative reference snapshot changed since the supplied revision was read. Independent remote writers cannot be conditionally excluded by the persistence service.");
                }
                if (validateBeforeWrite != null)
                    await validateBeforeWrite().ConfigureAwait(false);
                return await operation(project, versionInfo, references).ConfigureAwait(false);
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
            logger.Error(exception, "Fixture mutation failed for automation project {ProjectId}, version {ProjectVersion}",
                projectId, version);
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Fixture operation failed for project '{projectId}' version '{version}': {exception.Message}", projectId, exception);
        }
    }

    private (AutomationProject Project, VersionInfo VersionInfo) Resolve(string projectId, Version version)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw Failure(AutomationProjectManagementErrorCode.InvalidProjectId, "Project ID must not be empty.", projectId);
        if (version == null)
            throw Failure(AutomationProjectManagementErrorCode.InvalidVersion, "A project version is required.", projectId);
        try { _ = catalog.GetProjectVersion(projectId, version); }
        catch (AutomationProjectCatalogException exception)
        {
            throw Failure(exception.Code == AutomationProjectCatalogErrorCode.UnknownProject
                ? AutomationProjectManagementErrorCode.UnknownProject : AutomationProjectManagementErrorCode.UnknownVersion,
                exception.Message, projectId, exception);
        }
        catch (ArgumentException exception)
        {
            throw Failure(AutomationProjectManagementErrorCode.InvalidProjectId, exception.Message, projectId, exception);
        }
        var project = projectDataManager.GetProjectById(projectId);
        var versionInfo = project?.AvailableVersions.SingleOrDefault(candidate => candidate.Version.Equals(version));
        if (project == null || versionInfo == null)
            throw Failure(project == null ? AutomationProjectManagementErrorCode.UnknownProject : AutomationProjectManagementErrorCode.UnknownVersion,
                $"Project '{projectId}' or version '{version}' was not found.", projectId);
        return (project, versionInfo);
    }

    private IProjectAssetsDataManager CreateAssetsManager(AutomationProject project, VersionInfo versionInfo)
    {
        var projectFileSystem = CreateFileSystem(project, versionInfo);
        return assetsFactory.CreateProjectAssetsDataManager(project, versionInfo, projectFileSystem);
    }

    private IReferenceManager CreateReferenceManager(AutomationProject project, VersionInfo versionInfo) =>
        referenceManagerFactory.CreateReferenceManager(project.ProjectId, versionInfo.ToString(),
            CreateFileSystem(project, versionInfo));

    private ProjectFileSystem CreateFileSystem(AutomationProject project, VersionInfo versionInfo)
    {
        var projectFileSystem = new ProjectFileSystem(serializer, applicationSettings);
        projectFileSystem.Initialize(project, versionInfo);
        return projectFileSystem;
    }

    private async Task<List<TestFixture>> ReadFixturesAsync(AutomationProject project, VersionInfo versionInfo,
        IEnumerable<string> fixtureIds)
    {
        var assets = CreateAssetsManager(project, versionInfo);
        var fixtures = new List<TestFixture>();
        foreach (var fixtureId in fixtureIds)
        {
            fixtures.Add(await ReadFixtureAsync(project, versionInfo, assets, fixtureId).ConfigureAwait(false));
        }
        return fixtures;
    }

    private async Task<TestFixture> ReadFixtureAsync(AutomationProject project, VersionInfo versionInfo,
        IProjectAssetsDataManager assets, string fixtureId)
    {
        if (fixtureId.IndexOfAny(new[] { '/', '\\', Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0 ||
            fixtureId is "." or "..")
            throw Failure(AutomationProjectManagementErrorCode.InvalidFixtureId,
                "Fixture ID must be a single safe identifier.", project.ProjectId);
        if (!applicationSettings.IsOfflineMode)
        {
            return await assets.GetTestFixtureAsync(fixtureId).ConfigureAwait(false) ??
                throw FixtureFailure(AutomationProjectManagementErrorCode.UnknownFixture,
                    $"Fixture '{fixtureId}' was not found in project '{project.ProjectId}' version '{versionInfo}'.",
                    project.ProjectId, fixtureId);
        }
        var path = FixtureFilePath(project, versionInfo, fixtureId);
        if (!File.Exists(path))
            throw FixtureFailure(AutomationProjectManagementErrorCode.UnknownFixture,
                $"Fixture '{fixtureId}' was not found in project '{project.ProjectId}' version '{versionInfo}'.",
                project.ProjectId, fixtureId);
        return serializer.Deserialize<TestFixture>(path);
    }

    private TestFixture CreateFixture(AutomationProjectFixtureCreateRequest request, int order)
    {
        var fixture = new TestFixture
        {
            DisplayName = request.DisplayName == null ? $"Fixture#{order}" : request.DisplayName.Trim(),
            Category = request.Category == null ? "Default" : request.Category.Trim(),
            Description = request.Description,
            Order = request.Order ?? order,
            IsMuted = request.IsMuted ?? false,
            PostDelay = request.PostDelay ?? applicationSettings.PostDelay,
            DelayFactor = request.DelayFactor ?? applicationSettings.DelayFactor,
            TestFixtureEntity = new TestFixtureEntity()
        };
        fixture.TestFixtureEntity.Tag = fixture.FixtureId;
        if (request.Tags != null)
        {
            foreach (var tag in request.Tags)
                fixture.Tags.Add(tag.Key, tag.Value);
        }
        return fixture;
    }

    private static void ApplyUpdate(TestFixture fixture, AutomationProjectFixtureUpdateRequest update)
    {
        if (update.DisplayName != null) fixture.DisplayName = update.DisplayName.Trim();
        if (update.Category != null) fixture.Category = update.Category.Trim();
        if (update.Description != null) fixture.Description = update.Description;
        if (update.Order.HasValue) fixture.Order = update.Order.Value;
        if (update.IsMuted.HasValue) fixture.IsMuted = update.IsMuted.Value;
        if (update.PostDelay.HasValue) fixture.PostDelay = update.PostDelay.Value;
        if (update.DelayFactor.HasValue) fixture.DelayFactor = update.DelayFactor.Value;
        if (update.Tags != null)
        {
            fixture.Tags.Clear();
            foreach (var tag in update.Tags)
                fixture.Tags.Add(tag.Key, tag.Value);
        }
    }

    private static void ValidateFixture(TestFixture fixture, IEnumerable<TestFixture> existingFixtures,
        string projectId, string? excludeFixtureId)
    {
        if (string.IsNullOrWhiteSpace(fixture.DisplayName))
            throw FixtureFailure(AutomationProjectManagementErrorCode.InvalidFixtureMetadata,
                "Fixture displayName is required.", projectId, fixture.FixtureId);
        if (string.IsNullOrWhiteSpace(fixture.Category))
            throw FixtureFailure(AutomationProjectManagementErrorCode.InvalidFixtureMetadata,
                "Fixture category is required.", projectId, fixture.FixtureId);
        if (existingFixtures.Any(existing => existing.FixtureId != excludeFixtureId &&
                existing.DisplayName.Equals(fixture.DisplayName)))
            throw FixtureFailure(AutomationProjectManagementErrorCode.DuplicateFixtureName,
                $"A fixture named '{fixture.DisplayName}' already exists in this project version.", projectId, fixture.FixtureId);
        if (fixture.Tags.Any(tag => string.IsNullOrWhiteSpace(tag.Key) || string.IsNullOrWhiteSpace(tag.Value)) ||
            fixture.Tags.Select(tag => tag.Key).Distinct().Count() != fixture.Tags.Count)
            throw FixtureFailure(AutomationProjectManagementErrorCode.InvalidFixtureMetadata,
                "Fixture tags must have unique nonempty keys and nonempty values.", projectId, fixture.FixtureId);
    }

    private static string CreateMarkerPath(string versionDirectory, string fixtureId) =>
        Path.Combine(versionDirectory, $".fixture-create-{fixtureId}.pending");

    private string FixtureFilePath(AutomationProject project, VersionInfo versionInfo, string fixtureId) =>
        Path.Combine(applicationFileSystem.GetAutomationProjectWorkingDirectory(project, versionInfo),
            Constants.TestCasesDirectory, fixtureId, $"{fixtureId}.fixture");

    private static void ValidateFixtureId(string fixtureId, string projectId)
    {
        if (string.IsNullOrWhiteSpace(fixtureId) || Path.IsPathRooted(fixtureId) || fixtureId is "." or ".." ||
            fixtureId.IndexOfAny(new[] { '/', '\\', Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0 ||
            fixtureId.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*' }) >= 0)
            throw FixtureFailure(AutomationProjectManagementErrorCode.InvalidFixtureId,
                "Fixture ID must be a single safe identifier.", projectId, fixtureId);
    }

    private static AutomationProjectFixtureSummary ToSummary(TestFixture fixture) => new(fixture.FixtureId,
        fixture.DisplayName, fixture.Category, fixture.Description, fixture.Order, fixture.IsMuted, fixture.PostDelay,
        fixture.DelayFactor, fixture.TestCases.Count, ToTags(fixture));

    private static AutomationProjectFixtureDetail ToDetail(string projectId, Version version, string revision,
        TestFixture fixture) => new(projectId, version.ToString(), revision, fixture.FixtureId, fixture.DisplayName,
        fixture.Category, fixture.Description, fixture.Order, fixture.IsMuted, fixture.PostDelay, fixture.DelayFactor,
        fixture.TestCases.ToArray(), ToTags(fixture));

    private static IReadOnlyDictionary<string, string> ToTags(TestFixture fixture) => fixture.Tags
        .ToDictionary(tag => tag.Key, tag => tag.Value, StringComparer.Ordinal);

    private string GetFixtureRevision(string projectId, VersionInfo versionInfo, ProjectReferences references)
    {
        var projectRevision = projectDataManager.GetProjectVersionRevision(projectId, versionInfo);
        var snapshot = serializer.Serialize(references);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(projectRevision + "\0" + snapshot)));
    }

    private string GetFixtureSnapshotRevision(string projectId, VersionInfo versionInfo,
        ProjectReferences references, TestFixture fixture)
    {
        var referencesRevision = GetFixtureRevision(projectId, versionInfo, references);
        var fixtureSnapshot = serializer.Serialize(fixture);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(referencesRevision + "\0" + fixtureSnapshot)));
    }

    private static void EnsureExpectedRevision(string expectedRevision, string currentRevision, string projectId,
        string conflictMessage)
    {
        if (!string.Equals(expectedRevision, currentRevision, StringComparison.Ordinal))
            throw Failure(AutomationProjectManagementErrorCode.RevisionConflict, conflictMessage, projectId);
    }

    private async Task<string?> TryGetFixtureRevisionAsync(string projectId, AutomationProject project, VersionInfo versionInfo)
    {
        try
        {
            var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
            return GetFixtureRevision(projectId, versionInfo, references);
        }
        catch (Exception exception)
        {
            logger.Warning(exception, "Could not read the current fixture revision for project {ProjectId}, version {ProjectVersion}",
                projectId, versionInfo.Version);
            return null;
        }
    }

    private async Task<string?> TryGetFixtureSnapshotRevisionAsync(string projectId, AutomationProject project,
        VersionInfo versionInfo, string fixtureId, TestFixture fallbackFixture)
    {
        try
        {
            var references = await projectDataManager.ReadProjectReferencesAsync(project, versionInfo).ConfigureAwait(false);
            var fixture = fallbackFixture;
            try
            {
                fixture = await ReadFixtureAsync(project, versionInfo, CreateAssetsManager(project, versionInfo), fixtureId)
                    .ConfigureAwait(false);
            }
            catch
            {
                // A completed remote deletion may make the pending marker the only remaining fixture snapshot.
            }
            return GetFixtureSnapshotRevision(projectId, versionInfo, references, fixture);
        }
        catch (Exception exception)
        {
            logger.Warning(exception, "Could not read the current fixture snapshot revision for project {ProjectId}, version {ProjectVersion}, fixture {FixtureId}",
                projectId, versionInfo.Version, fixtureId);
            return null;
        }
    }

    private static ProjectReferences CloneReferences(ProjectReferences references) => new()
    {
        EditorReferences = (Pixel.Automation.Core.Models.EditorReferences)references.EditorReferences.Clone(),
        ControlReferences = references.ControlReferences.Select(reference => new ControlReference(reference.ApplicationId,
            reference.ControlId, reference.Version)).ToList(),
        PrefabReferences = references.PrefabReferences.ToList(),
        Fixtures = references.Fixtures.ToList(),
        TestDataSources = references.TestDataSources
    };

    private static Activity? StartFixtureActivity(string operation, string projectId, Version version, string fixtureId)
    {
        var activity = Telemetry.DefaultSource?.StartActivity(operation, ActivityKind.Internal);
        activity?.SetTag("ProjectId", projectId);
        activity?.SetTag("ProjectVersion", version.ToString());
        activity?.SetTag("FixtureId", fixtureId);
        return activity;
    }

    private static AutomationProjectManagementException Failure(AutomationProjectManagementErrorCode code,
        string message, string projectId, Exception? exception = null) => new(code, message, projectId, exception);

    private static AutomationProjectManagementException FixtureFailure(AutomationProjectManagementErrorCode code,
        string message, string projectId, string? fixtureId, Exception? exception = null, string? revision = null) =>
        new(code, message, projectId, exception, fixtureId, revision);

    private sealed record PendingFixture(TestFixture Fixture, string MarkerPath);
    private sealed class PendingFixtureDelete
    {
        public PendingFixtureDelete() { }
        public string FixtureId { get; set; } = string.Empty;
        public TestFixture Fixture { get; set; } = new();
        public bool ConfirmDeleteOwnedTests { get; set; }
    }
}
