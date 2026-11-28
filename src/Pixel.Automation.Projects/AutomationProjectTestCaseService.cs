#nullable enable
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Components.TestCase;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using Serilog;

namespace Pixel.Automation.Projects;

public interface IAutomationProjectTestCaseService
{
    Task<AutomationProjectTestCaseList> ListCasesAsync(string projectId, Version version, string fixtureId, CancellationToken cancellationToken = default);
    Task<AutomationProjectTestCaseDetail> GetCaseAsync(string projectId, Version version, string fixtureId, string caseId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TestCase>> ListCaseModelsAsync(string projectId, Version version, string fixtureId, CancellationToken cancellationToken = default);
    Task<AutomationProjectTestCaseDetail> CreateCaseAsync(string projectId, Version version, string fixtureId, string expectedRevision, AutomationProjectTestCaseCreateRequest request, CancellationToken cancellationToken = default, Func<Task>? validateBeforeWrite = null);
    Task<AutomationProjectTestCaseDetail> UpdateCaseAsync(string projectId, Version version, string fixtureId, string caseId, string expectedRevision, AutomationProjectTestCaseUpdateRequest request, CancellationToken cancellationToken = default, Func<Task>? validateBeforeWrite = null);
    Task<AutomationProjectTestCaseDetail> AssignDataSourceAsync(string projectId, Version version, string fixtureId,
        string caseId, string expectedRevision, string dataSourceId, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null);
    Task<AutomationProjectVersionDetail> DeleteCaseAsync(string projectId, Version version, string fixtureId, string caseId, string expectedRevision, string? recoveryCaseId = null, CancellationToken cancellationToken = default, Func<Task>? validateBeforeWrite = null);
}

public sealed record AutomationProjectTestCaseList(string ProjectId, string Version, string FixtureId, string Revision,
    IReadOnlyList<AutomationProjectTestCaseSummary> Items);
public sealed record AutomationProjectTestCaseSummary(string TestCaseId, string FixtureId, string DisplayName,
    string? Description, int Order, bool IsMuted, int PostDelay, int DelayFactor, string Priority,
    string? TestDataId, IReadOnlyDictionary<string, string> Tags);
public sealed record AutomationProjectTestCaseDetail(string ProjectId, string Version, string FixtureId,
    string TestCaseId, string Revision, string DisplayName, string? Description, int Order, bool IsMuted,
    int PostDelay, int DelayFactor, string Priority, string? TestDataId, IReadOnlyDictionary<string, string> Tags,
    string? Warning = null);
public sealed record AutomationProjectTestCaseCreateRequest(string? DisplayName = null, string? Description = null,
    int? Order = null, bool? IsMuted = null, int? PostDelay = null, int? DelayFactor = null,
    Pixel.Automation.Core.Enums.Priority? Priority = null, IReadOnlyDictionary<string, string>? Tags = null,
    string? RecoveryCaseId = null);
public sealed record AutomationProjectTestCaseUpdateRequest(string? DisplayName = null, string? Description = null,
    int? Order = null, bool? IsMuted = null, int? PostDelay = null, int? DelayFactor = null,
    Pixel.Automation.Core.Enums.Priority? Priority = null, IReadOnlyDictionary<string, string>? Tags = null);

/// <summary>Persists test case definitions for exact project versions.</summary>
public sealed class AutomationProjectTestCaseService : IAutomationProjectTestCaseService
{
    private const string CreateMarkerSuffix = ".case-create.pending";
    private const string DeleteMarkerSuffix = ".case-delete.pending";
    private readonly IAutomationProjectCatalog catalog;
    private readonly IProjectDataManager projectDataManager;
    private readonly IDataManagerFactory assetsFactory;
    private readonly ISerializer serializer;
    private readonly ITestDataRepositoryClient testDataRepository;
    private readonly IApplicationFileSystem applicationFileSystem;
    private readonly ApplicationSettings settings;
    private readonly IAutomationProjectWriteCoordinator coordinator;
    private readonly ILogger logger = Log.ForContext<AutomationProjectTestCaseService>();

    public AutomationProjectTestCaseService(IAutomationProjectCatalog catalog, IProjectDataManager projectDataManager,
        IDataManagerFactory assetsFactory, ISerializer serializer, IApplicationFileSystem applicationFileSystem, ApplicationSettings settings,
        IAutomationProjectWriteCoordinator coordinator, ITestDataRepositoryClient testDataRepository)
    {
        this.catalog = catalog;
        this.projectDataManager = projectDataManager;
        this.assetsFactory = assetsFactory;
        this.serializer = serializer;
        this.testDataRepository = testDataRepository;
        this.applicationFileSystem = applicationFileSystem;
        this.settings = settings;
        this.coordinator = coordinator;
    }

    public async Task<AutomationProjectTestCaseList> ListCasesAsync(string projectId, Version version, string fixtureId,
        CancellationToken cancellationToken = default)
    {
        var (project, info) = Resolve(projectId, version);
        ValidateId(fixtureId, projectId, "fixture");
        try
        {
            var refs = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
            EnsureFixtureMember(refs, fixtureId, projectId, version);
            var assets = CreateAssets(project, info);
            var fixture = await ReadFixtureAsync(assets, project, info, fixtureId).ConfigureAwait(false);
            var cases = new List<TestCase>();
            foreach (var id in fixture.TestCases)
            {
                var testCase = await ReadCaseAsync(assets, project, info, fixture, id).ConfigureAwait(false);
                EnsureParent(testCase, fixtureId, projectId);
                cases.Add(testCase);
            }
            return new AutomationProjectTestCaseList(projectId, version.ToString(), fixtureId,
                GetRevision(projectId, info, refs, fixture), cases.OrderBy(x => x.Order).Select(ToSummary).ToArray());
        }
        catch (AutomationProjectManagementException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Could not list cases for fixture '{fixtureId}': {exception.Message}", projectId, fixtureId, exception);
        }
    }

    public async Task<AutomationProjectTestCaseDetail> GetCaseAsync(string projectId, Version version, string fixtureId,
        string caseId, CancellationToken cancellationToken = default)
    {
        var (project, info) = Resolve(projectId, version);
        ValidateId(fixtureId, projectId, "fixture");
        ValidateId(caseId, projectId, "case");
        try
        {
            var refs = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
            EnsureFixtureMember(refs, fixtureId, projectId, version);
            var assets = CreateAssets(project, info);
            var fixture = await ReadFixtureAsync(assets, project, info, fixtureId).ConfigureAwait(false);
            if (!fixture.TestCases.Contains(caseId, StringComparer.Ordinal)) throw UnknownCase(projectId, fixtureId, caseId);
            var testCase = await ReadCaseAsync(assets, project, info, fixture, caseId).ConfigureAwait(false);
            EnsureParent(testCase, fixtureId, projectId);
            return ToDetail(projectId, version, refs, info, fixture, testCase);
        }
        catch (AutomationProjectManagementException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Could not read case '{caseId}': {exception.Message}", projectId, caseId, exception);
        }
    }

    public async Task<IReadOnlyList<TestCase>> ListCaseModelsAsync(string projectId, Version version, string fixtureId,
        CancellationToken cancellationToken = default)
    {
        var (project, info) = Resolve(projectId, version);
        ValidateId(fixtureId, projectId, "fixture");
        var references = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
        EnsureFixtureMember(references, fixtureId, projectId, version);
        var assets = CreateAssets(project, info);
        var fixture = await ReadFixtureAsync(assets, project, info, fixtureId).ConfigureAwait(false);
        var testCases = new List<TestCase>();
        foreach (var caseId in fixture.TestCases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var testCase = await ReadCaseAsync(assets, project, info, fixture, caseId).ConfigureAwait(false);
            EnsureParent(testCase, fixtureId, projectId);
            testCases.Add(testCase);
        }
        return testCases;
    }

    public Task<AutomationProjectTestCaseDetail> CreateCaseAsync(string projectId, Version version, string fixtureId,
        string expectedRevision, AutomationProjectTestCaseCreateRequest request, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null) => ExecuteAsync(projectId, version, expectedRevision, async (project, info, refs, fixture, assets) =>
    {
        ArgumentNullException.ThrowIfNull(request);
        TestCase testCase;
        string? marker = null;
        if (request.RecoveryCaseId is { } recoveryId)
        {
            ValidateId(recoveryId, projectId, "case");
            marker = CreateMarker(info, project, recoveryId);
            if (!File.Exists(marker)) throw CaseFailure(AutomationProjectManagementErrorCode.TestCaseRecoveryNotFound, $"No pending case create exists for recoveryCaseId '{recoveryId}'.", projectId, fixtureId, recoveryId);
            testCase = serializer.Deserialize<TestCase>(marker);
            if (testCase.TestCaseId != recoveryId || testCase.FixtureId != fixtureId || (request.DisplayName != null && testCase.DisplayName != request.DisplayName.Trim()))
                throw CaseFailure(AutomationProjectManagementErrorCode.TestCaseRecoveryIdentityMismatch, "The pending case marker does not match the exact recoveryCaseId, fixture, and supplied display name.", projectId, fixtureId, recoveryId);
        }
        else
        {
            testCase = CreateCase(fixtureId, fixture.TestCases.Count + 1, request);
            Validate(testCase, await ReadCasesAsync(assets, project, info, fixture).ConfigureAwait(false), projectId, null);
            if (await assets.GetTestCaseIfExistsAsync(testCase.TestCaseId).ConfigureAwait(false) != null)
                throw CaseFailure(AutomationProjectManagementErrorCode.InvalidTestCaseId,
                    $"Generated case ID '{testCase.TestCaseId}' is already present in the exact project version.", projectId, fixtureId, testCase.TestCaseId);
            marker = CreateMarker(info, project, testCase.TestCaseId);
            serializer.Serialize(marker, testCase);
        }
        if (validateBeforeWrite != null) await validateBeforeWrite().ConfigureAwait(false);
        using var activity = StartActivity("CreateAutomationProjectTestCase", projectId, version, fixtureId, testCase.TestCaseId);
        try
        {
            if (request.RecoveryCaseId == null)
            {
                await assets.AddTestCaseAsync(testCase).ConfigureAwait(false);
            }
            else
            {
                testCase = await assets.EnsureTestCaseCreatedAsync(testCase).ConfigureAwait(false);
            }
            if (!fixture.TestCases.Contains(testCase.TestCaseId, StringComparer.Ordinal)) fixture.TestCases.Add(testCase.TestCaseId);
            await assets.UpdateTestFixtureAsync(fixture).ConfigureAwait(false);
            if (marker != null && File.Exists(marker)) File.Delete(marker);
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            logger.Error(ex, "Case {TestCaseId} create partially failed for {ProjectId} version {ProjectVersion} fixture {FixtureId}", testCase.TestCaseId, projectId, version, fixtureId);
            throw CaseFailure(AutomationProjectManagementErrorCode.TestCasePartialFailure, $"Case '{testCase.TestCaseId}' was partially created. Re-read list_test_cases for the current revision, then retry create_test_case with recoveryCaseId '{testCase.TestCaseId}' and the same displayName.", projectId, fixtureId, testCase.TestCaseId, ex);
        }
        logger.Information("Created test case {TestCaseId} for project {ProjectId} version {ProjectVersion} fixture {FixtureId}", testCase.TestCaseId, projectId, version, fixtureId);
        try
        {
            var latestRefs = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
            var latestFixture = await ReadFixtureAsync(assets, project, info, fixtureId).ConfigureAwait(false);
            return ToDetail(projectId, version, latestRefs, info, latestFixture, testCase);
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, $"Readback failed after commit: {exception.GetType().Name}");
            logger.Warning(exception, "Case {TestCaseId} was committed for {ProjectId} version {ProjectVersion}, but readback failed", testCase.TestCaseId, projectId, version);
            return ToDetail(projectId, version, refs, info, fixture, testCase) with
            { Revision = string.Empty, Warning = $"Case '{testCase.TestCaseId}' was committed, but post-write readback failed. Call get_test_case before the next write." };
        }
    }, cancellationToken, validateBeforeWrite, checkCaseRevision: false, fixtureId: fixtureId);

    public Task<AutomationProjectTestCaseDetail> UpdateCaseAsync(string projectId, Version version, string fixtureId,
        string caseId, string expectedRevision, AutomationProjectTestCaseUpdateRequest request, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null) => ExecuteAsync(projectId, version, expectedRevision, async (project, info, refs, fixture, assets) =>
    {
        ValidateId(caseId, projectId, "case");
        ArgumentNullException.ThrowIfNull(request);
        if (!fixture.TestCases.Contains(caseId, StringComparer.Ordinal)) throw UnknownCase(projectId, fixtureId, caseId);
        var testCase = await ReadCaseAsync(assets, project, info, fixture, caseId).ConfigureAwait(false);
        EnsureParent(testCase, fixtureId, projectId);
        EnsureRevision(expectedRevision, GetCaseRevision(projectId, info, refs, fixture, testCase), projectId, caseId);
        var existing = await ReadCasesAsync(assets, project, info, fixture).ConfigureAwait(false);
        ApplyUpdate(testCase, request);
        Validate(testCase, existing, projectId, caseId);
        if (validateBeforeWrite != null) await validateBeforeWrite().ConfigureAwait(false);
        using var activity = StartActivity("UpdateAutomationProjectTestCase", projectId, version, fixtureId, caseId);
        try
        {
            await assets.UpdateTestCaseAsync(testCase).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            throw CaseFailure(AutomationProjectManagementErrorCode.TestCasePartialFailure, $"Case '{caseId}' metadata persistence failed. Re-read it before retrying. Cause: {ex.Message}", projectId, fixtureId, caseId, ex);
        }
        try
        {
            var latestRefs = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
            var latestFixture = await ReadFixtureAsync(assets, project, info, fixtureId).ConfigureAwait(false);
            logger.Information("Updated test case {TestCaseId} metadata for project {ProjectId} version {ProjectVersion} fixture {FixtureId}", caseId, projectId, version, fixtureId);
            return ToDetail(projectId, version, latestRefs, info, latestFixture, testCase);
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Readback failed after commit");
            logger.Warning(ex, "Case {TestCaseId} committed for {ProjectId} but readback failed", caseId, projectId);
            return ToDetail(projectId, version, refs, info, fixture, testCase) with
            {
                Revision = string.Empty,
                Warning = $"Case '{caseId}' was committed, but post-write readback failed. Call get_test_case before the next write."
            };
        }
    }, cancellationToken, validateBeforeWrite, checkCaseRevision: true, requestedCaseId: caseId, fixtureId: fixtureId);

    public Task<AutomationProjectTestCaseDetail> AssignDataSourceAsync(string projectId, Version version,
        string fixtureId, string caseId, string expectedRevision, string dataSourceId,
        CancellationToken cancellationToken = default, Func<Task>? validateBeforeWrite = null) =>
        ExecuteAsync(projectId, version, expectedRevision, async (project, info, refs, fixture, assets) =>
        {
            ValidateId(caseId, projectId, "case");
            ValidateId(dataSourceId, projectId, "data source");
            if (catalog.GetProjectVersion(projectId, version).RequestedVersion.IsPublished)
                throw Failure(AutomationProjectManagementErrorCode.PublishedVersionNotEditable,
                    $"Published project version '{version}' cannot be changed.", projectId, caseId);
            if (!fixture.TestCases.Contains(caseId, StringComparer.Ordinal))
                throw UnknownCase(projectId, fixtureId, caseId);
            var testCase = await ReadCaseAsync(assets, project, info, fixture, caseId).ConfigureAwait(false);
            EnsureParent(testCase, fixtureId, projectId);
            EnsureRevision(expectedRevision, GetCaseRevision(projectId, info, refs, fixture, testCase), projectId, caseId);
            await ValidateAssignableDataSourceAsync(project, info, refs, dataSourceId, cancellationToken).ConfigureAwait(false);
            if (validateBeforeWrite != null) await validateBeforeWrite().ConfigureAwait(false);

            var previousDataSourceId = testCase.TestDataId;
            testCase.TestDataId = dataSourceId;
            using var activity = StartActivity("AssignAutomationProjectTestCaseDataSource", projectId, version, fixtureId, caseId);
            activity?.SetTag("DataSourceId", dataSourceId);
            try
            {
                var writeResult = await assets.AssignTestCaseDataSourceAsync(testCase).ConfigureAwait(false);
                testCase = writeResult.TestCase;
                var committedWarning = writeResult.Warning;
                return await ReadAssignmentResultAsync(project, info, refs, fixture, assets, testCase,
                    committedWarning, projectId, version, fixtureId, caseId, dataSourceId, activity).ConfigureAwait(false);
            }
            catch (TestCaseDataSourceAssignmentException exception)
            {
                testCase.TestDataId = previousDataSourceId;
                activity?.SetStatus(ActivityStatusCode.Error, exception.RemoteCommitUncertain ? "Remote acknowledgement uncertain" : "Remote write rejected");
                var code = exception.RemoteCommitUncertain
                    ? AutomationProjectManagementErrorCode.TestCaseAssignmentUncertain
                    : AutomationProjectManagementErrorCode.PersistenceFailure;
                throw CaseFailure(code, exception.Message, projectId, fixtureId, caseId, exception);
            }
            catch (Exception exception)
            {
                testCase.TestDataId = previousDataSourceId;
                activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
                logger.Error(exception, "Data source assignment failed for case {TestCaseId} in {ProjectId} version {ProjectVersion} fixture {FixtureId} source {DataSourceId}",
                    caseId, projectId, version, fixtureId, dataSourceId);
                throw CaseFailure(AutomationProjectManagementErrorCode.PersistenceFailure,
                    $"Data source assignment for case '{caseId}' failed before commit: {exception.Message}",
                    projectId, fixtureId, caseId, exception);
            }
        }, cancellationToken, validateBeforeWrite, checkCaseRevision: true, requestedCaseId: caseId, fixtureId: fixtureId);

    public Task<AutomationProjectVersionDetail> DeleteCaseAsync(string projectId, Version version, string fixtureId,
        string caseId, string expectedRevision, string? recoveryCaseId = null, CancellationToken cancellationToken = default,
        Func<Task>? validateBeforeWrite = null) => ExecuteAsync(projectId, version, expectedRevision, async (project, info, refs, fixture, assets) =>
    {
        var recovering = recoveryCaseId != null;
        var targetId = recovering ? recoveryCaseId! : caseId;
        ValidateId(targetId, projectId, "case");
        var projectVersionDetail = catalog.GetProjectVersion(projectId, version);
        TestCase testCase;
        string? marker = null;
        if (recovering)
        {
            if (targetId != caseId) throw CaseFailure(AutomationProjectManagementErrorCode.TestCaseRecoveryIdentityMismatch, "recoveryCaseId must match testCaseId.", projectId, fixtureId, targetId);
            marker = DeleteMarker(info, project, targetId);
            if (!File.Exists(marker)) throw CaseFailure(AutomationProjectManagementErrorCode.TestCaseRecoveryNotFound, $"No pending case delete exists for recoveryCaseId '{targetId}'.", projectId, fixtureId, targetId);
            testCase = serializer.Deserialize<TestCase>(marker);
            if (!string.Equals(testCase.TestCaseId, targetId, StringComparison.Ordinal) ||
                !string.Equals(testCase.FixtureId, fixtureId, StringComparison.Ordinal))
                throw CaseFailure(AutomationProjectManagementErrorCode.TestCaseRecoveryIdentityMismatch,
                    "The pending delete marker does not match the requested case and parent fixture.", projectId, fixtureId, targetId);
            EnsureRevision(expectedRevision, GetCaseRevision(projectId, info, refs, fixture, testCase), projectId, targetId);
        }
        else
        {
            if (!fixture.TestCases.Contains(targetId, StringComparer.Ordinal)) throw UnknownCase(projectId, fixtureId, targetId);
            testCase = await ReadCaseAsync(assets, project, info, fixture, targetId).ConfigureAwait(false);
            EnsureParent(testCase, fixtureId, projectId);
            EnsureRevision(expectedRevision, GetCaseRevision(projectId, info, refs, fixture, testCase), projectId, targetId);
            marker = DeleteMarker(info, project, targetId);
            serializer.Serialize(marker, testCase);
        }
        if (validateBeforeWrite != null) await validateBeforeWrite().ConfigureAwait(false);
        using var activity = StartActivity("DeleteAutomationProjectTestCase", projectId, version, fixtureId, targetId);
        try
        {
            fixture.TestCases.Remove(targetId);
            await assets.UpdateTestFixtureAsync(fixture).ConfigureAwait(false);
            await assets.DeleteTestCaseAsync(testCase).ConfigureAwait(false);
            if (File.Exists(marker)) File.Delete(marker);
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            string currentRevision;
            try
            {
                var currentRefs = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
                var currentFixture = await ReadFixtureAsync(assets, project, info, fixtureId).ConfigureAwait(false);
                currentRevision = GetCaseRevision(projectId, info, currentRefs, currentFixture, testCase);
            }
            catch (Exception)
            {
                currentRevision = GetCaseRevision(projectId, info, refs, fixture, testCase);
            }
            throw CaseFailure(AutomationProjectManagementErrorCode.TestCasePartialFailure, $"Case '{targetId}' deletion was partially committed. Retry delete_test_case with recoveryCaseId '{targetId}' and this error's currentRevision.", projectId, fixtureId, targetId, ex, currentRevision);
        }
        logger.Information("Deleted test case {TestCaseId} from project {ProjectId} version {ProjectVersion} fixture {FixtureId}", targetId, projectId, version, fixtureId);
        return projectVersionDetail with { Revision = GetRevision(projectId, info, refs, fixture) };
    }, cancellationToken, validateBeforeWrite, checkCaseRevision: true, requestedCaseId: caseId, fixtureId: fixtureId,
        allowMissingCaseMembership: recoveryCaseId != null);

    private async Task<T> ExecuteAsync<T>(string projectId, Version version, string expectedRevision,
        Func<AutomationProject, VersionInfo, ProjectReferences, TestFixture, IProjectAssetsDataManager, Task<T>> action,
        CancellationToken cancellationToken, Func<Task>? validateBeforeWrite, bool checkCaseRevision,
        string? requestedCaseId = null, string? fixtureId = null, bool allowMissingCaseMembership = false)
    {
        using var activity = Telemetry.DefaultSource?.StartActivity("AutomationProjectTestCaseWrite", ActivityKind.Internal);
        activity?.SetTag("ProjectId", projectId);
        activity?.SetTag("ProjectVersion", version.ToString());
        activity?.SetTag("FixtureId", fixtureId);
        activity?.SetTag("TestCaseId", requestedCaseId);
        try
        {
            return await coordinator.ExecuteAsync(projectId, version, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (project, info) = Resolve(projectId, version);
                if (!info.IsActive)
                    throw Failure(AutomationProjectManagementErrorCode.PublishedVersionNotEditable,
                        $"Published project version '{version}' cannot be changed.", projectId);
                var refs = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(expectedRevision))
                    throw Failure(AutomationProjectManagementErrorCode.RevisionRequired,
                        checkCaseRevision ? "Supply the revision returned by get_test_case." : "Supply the revision returned by list_test_cases or get_test_fixture.", projectId);
                var assets = CreateAssets(project, info);
                if (fixtureId == null) throw Failure(AutomationProjectManagementErrorCode.InvalidFixtureId, "Fixture ID is required.", projectId);
                ValidateId(fixtureId, projectId, "fixture");
                EnsureFixtureMember(refs, fixtureId, projectId, version);
                var fixture = await ReadFixtureAsync(assets, project, info, fixtureId).ConfigureAwait(false);
                if (!allowMissingCaseMembership && requestedCaseId != null && !fixture.TestCases.Contains(requestedCaseId, StringComparer.Ordinal))
                    throw UnknownCase(projectId, fixtureId, requestedCaseId);
                if (!checkCaseRevision) EnsureRevision(expectedRevision, GetRevision(projectId, info, refs, fixture), projectId, null);
                if (validateBeforeWrite != null) await validateBeforeWrite().ConfigureAwait(false);
                return await action(project, info, refs, fixture, assets).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (AutomationProjectManagementException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.Error(exception, "Test case mutation failed for project {ProjectId} version {ProjectVersion}", projectId, version);
            throw Failure(AutomationProjectManagementErrorCode.PersistenceFailure,
                $"Test case operation failed: {exception.Message}", projectId, requestedCaseId, exception);
        }
    }

    private (AutomationProject, VersionInfo) Resolve(string projectId, Version version)
    {
        try
        {
            _ = catalog.GetProjectVersion(projectId, version);
        }
        catch (AutomationProjectCatalogException exception)
        {
            var errorCode = exception.Code == AutomationProjectCatalogErrorCode.UnknownProject
                ? AutomationProjectManagementErrorCode.UnknownProject
                : AutomationProjectManagementErrorCode.UnknownVersion;
            throw Failure(errorCode, exception.Message, projectId, null, exception);
        }
        var project = projectDataManager.GetProjectById(projectId);
        var info = project?.AvailableVersions.SingleOrDefault(item => item.Version.Equals(version));
        if (project == null || info == null) throw Failure(project == null ? AutomationProjectManagementErrorCode.UnknownProject : AutomationProjectManagementErrorCode.UnknownVersion, "Project or exact version was not found.", projectId);
        return (project, info);
    }
    private IProjectAssetsDataManager CreateAssets(AutomationProject project, VersionInfo info)
    {
        var fileSystem = new ProjectFileSystem(serializer, settings);
        fileSystem.Initialize(project, info);
        return assetsFactory.CreateProjectAssetsDataManager(project, info, fileSystem);
    }
    private async Task<TestFixture> ReadFixtureAsync(IProjectAssetsDataManager assets, AutomationProject project, VersionInfo info, string fixtureId)
    {
        if (!settings.IsOfflineMode)
        {
            var remoteFixture = await assets.GetTestFixtureIfExistsAsync(fixtureId).ConfigureAwait(false);
            return remoteFixture ?? throw CaseFailure(AutomationProjectManagementErrorCode.UnknownFixture,
                $"Fixture '{fixtureId}' was not found in the authoritative project version.", project.ProjectId, fixtureId);
        }
        var path = Path.Combine(applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info),
            Constants.TestCasesDirectory, fixtureId, $"{fixtureId}.fixture");
        if (!File.Exists(path)) throw CaseFailure(AutomationProjectManagementErrorCode.UnknownFixture, $"Fixture '{fixtureId}' was not found.", project.ProjectId, fixtureId);
        return serializer.Deserialize<TestFixture>(path);
    }
    private async Task<TestCase> ReadCaseAsync(IProjectAssetsDataManager assets, AutomationProject project, VersionInfo info, TestFixture fixture, string caseId)
    {
        if (!settings.IsOfflineMode)
        {
            var remoteCase = await assets.GetTestCaseIfExistsAsync(caseId).ConfigureAwait(false);
            return remoteCase ?? throw CaseFailure(AutomationProjectManagementErrorCode.UnknownTestCase,
                $"Test case '{caseId}' was not found in the authoritative project version.", project.ProjectId, fixture.FixtureId, caseId);
        }
        var path = CaseFile(project, info, fixture.FixtureId, caseId);
        if (!File.Exists(path)) throw CaseFailure(AutomationProjectManagementErrorCode.UnknownTestCase, $"Test case '{caseId}' was not found in fixture '{fixture.FixtureId}'.", project.ProjectId, fixture.FixtureId, caseId);
        return serializer.Deserialize<TestCase>(path);
    }

    private async Task ValidateAssignableDataSourceAsync(AutomationProject project, VersionInfo info,
        ProjectReferences references, string dataSourceId, CancellationToken cancellationToken)
    {
        if (!references.TestDataSources.Any(group => group.Collection.Contains(dataSourceId, StringComparer.Ordinal)))
            throw CaseFailure(AutomationProjectManagementErrorCode.UnknownDataSource,
                $"Data source '{dataSourceId}' does not belong to this project version.", project.ProjectId, dataSourceId);

        var versionDirectory = applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info);
        if (File.Exists(Path.Combine(versionDirectory, $".datasource-create-{dataSourceId}.pending")) ||
            File.Exists(Path.Combine(versionDirectory, $".datasource-delete-{dataSourceId}.pending")))
            throw CaseFailure(AutomationProjectManagementErrorCode.DataSourceRecoveryRequired,
                $"Data source '{dataSourceId}' has a pending create or delete and cannot be assigned.", project.ProjectId, dataSourceId);

        TestDataSource? source;
        if (settings.IsOfflineMode)
        {
            var sourcePath = Path.Combine(versionDirectory, Constants.TestDataDirectory, $"{dataSourceId}.dat");
            if (!File.Exists(sourcePath)) source = null;
            else source = serializer.Deserialize<TestDataSource>(sourcePath);
        }
        else
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidates = await testDataRepository.GetAllForProjectAsync(project.ProjectId, info.ToString(),
                DateTime.MinValue.ToUniversalTime()).ConfigureAwait(false);
            source = candidates.Where(item => string.Equals(item.DataSourceId, dataSourceId, StringComparison.Ordinal))
                .LastOrDefault();
        }

        if (source == null || source.IsDeleted)
            throw CaseFailure(AutomationProjectManagementErrorCode.UnknownDataSource,
                $"Data source '{dataSourceId}' is not an active saved source in this project version.", project.ProjectId, dataSourceId);
        if (!string.Equals(source.DataSourceId, dataSourceId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(source.Name) || string.IsNullOrWhiteSpace(source.ScriptFile) ||
            source.MetaData == null || string.IsNullOrWhiteSpace(source.MetaData.TargetTypeName) ||
            !Enum.IsDefined(source.DataSource))
            throw CaseFailure(AutomationProjectManagementErrorCode.InvalidDataSource,
                $"Data source '{dataSourceId}' has invalid saved metadata and cannot be assigned.", project.ProjectId, dataSourceId);
    }

    private async Task<AutomationProjectTestCaseDetail> ReadAssignmentResultAsync(AutomationProject project,
        VersionInfo info, ProjectReferences references, TestFixture fixture, IProjectAssetsDataManager assets,
        TestCase testCase, string? persistenceWarning, string projectId, Version version, string fixtureId,
        string caseId, string dataSourceId, Activity? activity)
    {
        try
        {
            var latestReferences = await projectDataManager.ReadProjectReferencesAsync(project, info).ConfigureAwait(false);
            var latestFixture = await ReadFixtureAsync(assets, project, info, fixtureId).ConfigureAwait(false);
            var latestCase = await ReadCaseAsync(assets, project, info, latestFixture, caseId).ConfigureAwait(false);
            logger.Information("Assigned data source {DataSourceId} to case {TestCaseId} in {ProjectId} version {ProjectVersion} fixture {FixtureId}",
                dataSourceId, caseId, projectId, version, fixtureId);
            return ToDetail(projectId, version, latestReferences, info, latestFixture, latestCase) with
            { Warning = JoinWarnings(persistenceWarning, null) };
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Readback failed after commit");
            logger.Warning(exception, "Data source assignment committed for {TestCaseId} in {ProjectId} version {ProjectVersion} fixture {FixtureId} source {DataSourceId}, but readback failed",
                caseId, projectId, version, fixtureId, dataSourceId);
            var warning = JoinWarnings(persistenceWarning,
                $"Post-commit case readback failed: {exception.Message}. Call get_test_case before the next write.");
            return ToDetail(projectId, version, references, info, fixture, testCase) with
            { Revision = string.Empty, Warning = warning };
        }
    }

    private static string? JoinWarnings(string? first, string? second)
    {
        var warnings = new[] { first, second }.Where(value => !string.IsNullOrWhiteSpace(value));
        return warnings.Any() ? string.Join(" ", warnings) : null;
    }
    private async Task<List<TestCase>> ReadCasesAsync(IProjectAssetsDataManager assets, AutomationProject project, VersionInfo info, TestFixture fixture)
    {
        var result = new List<TestCase>();
        foreach (var id in fixture.TestCases)
        {
            result.Add(await ReadCaseAsync(assets, project, info, fixture, id).ConfigureAwait(false));
        }
        return result;
    }
    private TestCase CreateCase(string fixtureId, int order, AutomationProjectTestCaseCreateRequest request)
    {
        var name = request.DisplayName == null ? $"Test#{order}" : request.DisplayName.Trim();
        var result = new TestCase
        {
            FixtureId = fixtureId,
            DisplayName = name,
            Order = request.Order ?? order,
            Description = request.Description,
            IsMuted = request.IsMuted ?? false,
            PostDelay = request.PostDelay ?? settings.PostDelay,
            DelayFactor = request.DelayFactor ?? settings.DelayFactor,
            Priority = request.Priority ?? Pixel.Automation.Core.Enums.Priority.Default,
            TestCaseEntity = new TestCaseEntity { Name = name }
        };
        result.TestCaseEntity.Tag = result.TestCaseId;
        if (request.Tags != null)
        {
            foreach (var tag in request.Tags)
            {
                result.Tags.Add(tag.Key, tag.Value);
            }
        }
        return result;
    }
    private static void ApplyUpdate(TestCase testCase, AutomationProjectTestCaseUpdateRequest update)
    {
        if (update.DisplayName != null) testCase.DisplayName = update.DisplayName.Trim();
        if (update.Description != null) testCase.Description = update.Description;
        if (update.Order.HasValue) testCase.Order = update.Order.Value;
        if (update.IsMuted.HasValue) testCase.IsMuted = update.IsMuted.Value;
        if (update.PostDelay.HasValue) testCase.PostDelay = update.PostDelay.Value;
        if (update.DelayFactor.HasValue) testCase.DelayFactor = update.DelayFactor.Value;
        if (update.Priority.HasValue) testCase.Priority = update.Priority.Value;
        if (update.Tags != null)
        {
            testCase.Tags.Clear();
            foreach (var tag in update.Tags)
            {
                testCase.Tags.Add(tag.Key, tag.Value);
            }
        }
    }
    private static void Validate(TestCase testCase, IEnumerable<TestCase> existing, string projectId, string? excluded)
    {
        if (string.IsNullOrWhiteSpace(testCase.DisplayName))
        {
            throw CaseFailure(AutomationProjectManagementErrorCode.InvalidTestCaseMetadata,
                "Case displayName is required.", projectId, testCase.FixtureId, testCase.TestCaseId);
        }
        if (existing.Any(x => x.TestCaseId != excluded && string.Equals(x.DisplayName, testCase.DisplayName, StringComparison.Ordinal)))
        {
            throw CaseFailure(AutomationProjectManagementErrorCode.DuplicateTestCaseName,
                $"A case named '{testCase.DisplayName}' already exists in this fixture.", projectId, testCase.FixtureId, testCase.TestCaseId);
        }
        if (testCase.PostDelay < 0 || testCase.DelayFactor < 0 || testCase.DelayFactor > 100 ||
            testCase.Tags.Tags.Any(tag => string.IsNullOrWhiteSpace(tag.Key) || string.IsNullOrWhiteSpace(tag.Value)))
        {
            throw CaseFailure(AutomationProjectManagementErrorCode.InvalidTestCaseMetadata,
                "Case delays, delay factor, and tags are invalid.", projectId, testCase.FixtureId, testCase.TestCaseId);
        }
    }
    private string GetRevision(string projectId, VersionInfo info, ProjectReferences refs, TestFixture fixture)
    {
        var referenceRevision = Hash(projectDataManager.GetProjectVersionRevision(projectId, info) + "\0" + serializer.Serialize(refs));
        return Hash(referenceRevision + "\0" + serializer.Serialize(fixture));
    }
    private string GetCaseRevision(string projectId, VersionInfo info, ProjectReferences refs, TestFixture fixture, TestCase testCase)
    {
        return Hash(GetRevision(projectId, info, refs, fixture) + "\0" + serializer.Serialize(testCase));
    }

    private static string Hash(string value)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    private static void EnsureRevision(string expected, string current, string projectId, string? caseId)
    {
        if (!string.Equals(expected, current, StringComparison.Ordinal))
        {
            throw Failure(AutomationProjectManagementErrorCode.RevisionConflict,
                "The authoritative fixture membership or case metadata changed since the revision was read. " +
                "Independent remote writers cannot be conditionally excluded by the persistence service.",
                projectId, caseId, currentRevision: current);
        }
    }

    private static void EnsureFixtureMember(ProjectReferences refs, string fixtureId, string projectId, Version version)
    {
        if (!refs.Fixtures.Contains(fixtureId, StringComparer.Ordinal))
        {
            throw CaseFailure(AutomationProjectManagementErrorCode.UnknownFixture,
                $"Fixture '{fixtureId}' does not belong to project '{projectId}' version '{version}'.", projectId, fixtureId);
        }
    }

    private static void EnsureParent(TestCase testCase, string fixtureId, string projectId)
    {
        if (!string.Equals(testCase.FixtureId, fixtureId, StringComparison.Ordinal))
        {
            throw CaseFailure(AutomationProjectManagementErrorCode.UnknownTestCase,
                $"Case '{testCase.TestCaseId}' belongs to fixture '{testCase.FixtureId}', not '{fixtureId}'.",
                projectId, fixtureId, testCase.TestCaseId);
        }
    }

    private static void ValidateId(string id, string projectId, string kind)
    {
        var isInvalid = string.IsNullOrWhiteSpace(id) || Path.IsPathRooted(id) || id is "." or ".." ||
            id.IndexOfAny(new[] { '/', '\\', '<', '>', ':', '"', '|', '?', '*' }) >= 0;
        if (isInvalid)
        {
            var errorCode = kind == "case"
                ? AutomationProjectManagementErrorCode.InvalidTestCaseId
                : AutomationProjectManagementErrorCode.InvalidFixtureId;
            throw Failure(errorCode, $"{kind} ID must be a single safe identifier.", projectId, id);
        }
    }

    private string CaseFile(AutomationProject project, VersionInfo info, string fixtureId, string caseId)
    {
        var versionDirectory = applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info);
        return Path.Combine(versionDirectory, Constants.TestCasesDirectory, fixtureId, caseId, $"{caseId}.test");
    }

    private string CreateMarker(VersionInfo info, AutomationProject project, string caseId)
    {
        var versionDirectory = applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info);
        return Path.Combine(versionDirectory, Constants.TestCasesDirectory, $".case-create-{caseId}{CreateMarkerSuffix}");
    }

    private string DeleteMarker(VersionInfo info, AutomationProject project, string caseId)
    {
        var versionDirectory = applicationFileSystem.GetAutomationProjectWorkingDirectory(project, info);
        return Path.Combine(versionDirectory, Constants.TestCasesDirectory, $".case-delete-{caseId}{DeleteMarkerSuffix}");
    }

    private static AutomationProjectTestCaseSummary ToSummary(TestCase testCase)
    {
        return new AutomationProjectTestCaseSummary(testCase.TestCaseId, testCase.FixtureId, testCase.DisplayName,
            testCase.Description, testCase.Order, testCase.IsMuted, testCase.PostDelay, testCase.DelayFactor,
            testCase.Priority.ToString(), testCase.TestDataId,
            testCase.Tags.Tags.ToDictionary(tag => tag.Key, tag => tag.Value));
    }

    private AutomationProjectTestCaseDetail ToDetail(string projectId, Version version, ProjectReferences refs,
        VersionInfo info, TestFixture fixture, TestCase testCase)
    {
        return new AutomationProjectTestCaseDetail(projectId, version.ToString(), fixture.FixtureId,
            testCase.TestCaseId, GetCaseRevision(projectId, info, refs, fixture, testCase), testCase.DisplayName,
            testCase.Description, testCase.Order, testCase.IsMuted, testCase.PostDelay, testCase.DelayFactor,
            testCase.Priority.ToString(), testCase.TestDataId,
            testCase.Tags.Tags.ToDictionary(tag => tag.Key, tag => tag.Value));
    }

    private static Activity? StartActivity(string name, string project, Version version, string fixture, string caseId)
    {
        var activity = Telemetry.DefaultSource?.StartActivity(name, ActivityKind.Internal);
        activity?.SetTag("ProjectId", project);
        activity?.SetTag("ProjectVersion", version.ToString());
        activity?.SetTag("FixtureId", fixture);
        activity?.SetTag("TestCaseId", caseId);
        return activity;
    }

    private static AutomationProjectManagementException UnknownCase(string project, string fixture, string id)
    {
        return CaseFailure(AutomationProjectManagementErrorCode.UnknownTestCase,
            $"Case '{id}' is not a member of fixture '{fixture}'.", project, fixture, id);
    }

    private static AutomationProjectManagementException Failure(AutomationProjectManagementErrorCode code,
        string message, string project, string? entity = null, Exception? inner = null, string? currentRevision = null)
    {
        return new AutomationProjectManagementException(code, message, project, inner, entity, currentRevision);
    }

    private static AutomationProjectManagementException CaseFailure(AutomationProjectManagementErrorCode code,
        string message, string project, string fixture, string? entity = null, Exception? inner = null,
        string? currentRevision = null)
    {
        return new AutomationProjectManagementException(code, message, project, inner, entity ?? fixture, currentRevision);
    }
}
