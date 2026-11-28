#nullable enable
using Pixel.Automation.Core;
using Pixel.Automation.Core.Components;
using Pixel.Automation.Core.Components.Entities;
using Pixel.Automation.Core.Components.TestCase;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Reference.Manager.Contracts;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Scripting.Editor.Core.Contracts;
using Serilog;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Pixel.Automation.Projects;

/// <summary>Creates a project and its standard initial version files, and recovers initial asset persistence.</summary>
public interface IAutomationProjectCreationService
{
    string? ValidateProjectName(string name);
    Task<AutomationProject> CreateProjectAsync(string name, CancellationToken cancellationToken = default);
    Task<bool> RecoverInitialScaffoldAsync(string projectId, Version projectVersion,
        CancellationToken cancellationToken = default);
}

public sealed class AutomationProjectCreationService : IAutomationProjectCreationService
{
    private const string PendingMarker = ".initial-scaffold.pending";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> NameLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger logger = Log.ForContext<AutomationProjectCreationService>();
    private readonly IAutomationProjectCatalog catalog;
    private readonly ISerializer serializer;
    private readonly IProjectDataManager persistence;
    private readonly IApplicationFileSystem fileSystem;
    private readonly ICodeGenerator codeGenerator;
    private readonly IReferenceManagerFactory referenceManagerFactory;
    private readonly ApplicationSettings applicationSettings;

    public AutomationProjectCreationService(IAutomationProjectCatalog catalog, ISerializer serializer,
        IProjectDataManager persistence, IApplicationFileSystem fileSystem, ICodeGenerator codeGenerator,
        IReferenceManagerFactory referenceManagerFactory, ApplicationSettings applicationSettings)
    {
        this.catalog = catalog;
        this.serializer = serializer;
        this.persistence = persistence;
        this.fileSystem = fileSystem;
        this.codeGenerator = codeGenerator;
        this.referenceManagerFactory = referenceManagerFactory;
        this.applicationSettings = applicationSettings;
    }

    public string? ValidateProjectName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !System.Text.RegularExpressions.Regex.IsMatch(name.Trim(), "^([A-Za-z]|[_ ]){4,}$"))
            return "Name must contain only alphabets, spaces, or underscores and be at least 4 characters long.";
        if (catalog.ListProjects().Any(project => project.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)))
            return "An automation project already exists with this name.";
        return null;
    }

    public async Task<AutomationProject> CreateProjectAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = name?.Trim() ?? string.Empty;
        using var activity = Telemetry.DefaultSource?.StartActivity(nameof(CreateProjectAsync), ActivityKind.Internal);
        activity?.SetTag("ProjectName", normalizedName);
        var nameLock = NameLocks.GetOrAdd(normalizedName, _ => new SemaphoreSlim(1, 1));
        await nameLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var validationError = ValidateProjectName(normalizedName);
            if (validationError != null)
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.InvalidName,
                    validationError);

            var project = new AutomationProject
            {
                Name = normalizedName,
                Namespace = $"{Constants.NamespacePrefix}.{normalizedName.Replace(' ', '.')}"
            };
            var version = new VersionInfo(new Version(1, 0, 0, 0)) { IsActive = true };
            project.AvailableVersions.Add(version);
            activity?.SetTag("ProjectId", project.ProjectId);
            activity?.SetTag("Namespace", project.Namespace);
            activity?.SetTag("ProjectVersion", version.ToString());
            var projectDirectory = fileSystem.GetAutomationProjectDirectory(project);
            if (Directory.Exists(projectDirectory))
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.InvalidName,
                    $"An automation project named '{normalizedName}' already exists.");

            try
            {
                Directory.CreateDirectory(projectDirectory);
                await persistence.AddProjectAsync(project).ConfigureAwait(false);
                serializer.Serialize(fileSystem.GetAutomationProjectFile(project), project, null);
                await CreateInitialScaffoldAsync(project, version, cancellationToken).ConfigureAwait(false);
                logger.Information("Created automation project {ProjectName} ({ProjectId}), version {ProjectVersion}",
                    project.Name, project.ProjectId, version);
                return project;
            }
            catch (AutomationProjectManagementException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.CreateFailed,
                    $"Could not create the project: {exception.Message}", project.ProjectId, exception);
            }
        }
        catch (AutomationProjectManagementException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Code.ToString());
            activity?.SetTag("ProjectErrorCode", exception.Code.ToString());
            if (exception.Code != AutomationProjectManagementErrorCode.InvalidName)
            {
                logger.Error(exception, "Could not persist automation project {ProjectName} ({ProjectId})",
                    normalizedName, exception.ProjectId);
            }
            throw;
        }
        finally
        {
            nameLock.Release();
        }
    }

    private async Task CreateInitialScaffoldAsync(AutomationProject project, VersionInfo version,
        CancellationToken cancellationToken)
    {
        var versionDirectory = fileSystem.GetAutomationProjectWorkingDirectory(project, version);
        var stagingDirectory = Path.Combine(fileSystem.GetAutomationProjectDirectory(project), $".initial-scaffold-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(stagingDirectory);
            foreach (var directory in new[] { Constants.ScriptsDirectory, Constants.DataModelDirectory,
                Constants.ReferencesDirectory, Constants.TemporaryDirectory, Constants.TestCasesDirectory,
                Constants.TestDataDirectory })
                Directory.CreateDirectory(Path.Combine(stagingDirectory, directory));

            var root = new ProcessRootEntity();
            root.Components.Add(new ApplicationPoolEntity());
            root.Components.Add(new OneTimeSetUpEntity { Name = "Environment Setup" });
            root.Components.Add(new OneTimeTearDownEntity { Name = "Environment Teardown" });
            serializer.Serialize(Path.Combine(stagingDirectory, Constants.AutomationProcessFileName), root);
            var model = codeGenerator.CreateClassGenerator(Constants.AutomationProcessDataModelName, project.Namespace,
                new[] { typeof(object).Namespace }).GetGeneratedCode();
            await File.WriteAllTextAsync(Path.Combine(stagingDirectory, Constants.DataModelDirectory,
                $"{Constants.AutomationProcessDataModelName}.cs"), model, cancellationToken).ConfigureAwait(false);
            var script = string.Join(Environment.NewLine, "string dataSourceSuffix = string.Empty;", string.Empty,
                "//Default Initialization function", "void " + Constants.DefaultInitFunction, "{", string.Empty, "}");
            await File.WriteAllTextAsync(Path.Combine(stagingDirectory, Constants.ScriptsDirectory,
                Constants.InitializeEnvironmentScript), script, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(stagingDirectory, PendingMarker),
                "Initial scaffold assets require persistence replay.", cancellationToken).ConfigureAwait(false);
            Directory.Move(stagingDirectory, versionDirectory);
        }
        catch (Exception exception)
        {
            if (Directory.Exists(stagingDirectory))
            {
                try { Directory.Delete(stagingDirectory, true); }
                catch (Exception cleanupException)
                {
                    throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.ScaffoldCleanupFailed,
                        $"Scaffold generation failed ({exception.Message}) and staging cleanup failed ({cleanupException.Message}). " +
                        $"Remove '{stagingDirectory}' before retrying.", project.ProjectId, cleanupException);
                }
            }
            throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.ScaffoldFailed,
                $"Could not create the initial project files: {exception.Message}", project.ProjectId, exception);
        }

        try
        {
            await PersistInitialAssetsAsync(project, version, versionDirectory).ConfigureAwait(false);
            File.Delete(Path.Combine(versionDirectory, PendingMarker));
        }
        catch (Exception exception)
        {
            throw new AutomationProjectManagementException(AutomationProjectManagementErrorCode.ScaffoldPartialFailure,
                $"Project metadata and local scaffold were created, but initial asset persistence failed: {exception.Message}",
                project.ProjectId, exception);
        }
    }

    public async Task<bool> RecoverInitialScaffoldAsync(string projectId, Version projectVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(projectVersion);
        var project = persistence.GetProjectById(projectId) ?? throw new FileNotFoundException(
            $"Project metadata for pending scaffold '{projectId}' was not found.");
        var version = project.AvailableVersions.SingleOrDefault(candidate => candidate.Version.Equals(projectVersion))
            ?? throw new FileNotFoundException($"Version '{projectVersion}' for pending scaffold '{projectId}' was not found.");
        var directory = fileSystem.GetAutomationProjectWorkingDirectory(project, version);
        if (!File.Exists(Path.Combine(directory, PendingMarker))) return false;
        using var activity = Telemetry.DefaultSource?.StartActivity(nameof(RecoverInitialScaffoldAsync), ActivityKind.Internal);
        activity?.SetTag("ProjectId", projectId);
        activity?.SetTag("ProjectVersion", version.ToString());
        try
        {
            await PersistInitialAssetsAsync(project, version, directory).ConfigureAwait(false);
            File.Delete(Path.Combine(directory, PendingMarker));
            logger.Information("Recovered initial assets for automation project {ProjectId}, version {ProjectVersion}",
                projectId, version);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            throw;
        }
    }

    private async Task PersistInitialAssetsAsync(AutomationProject project, VersionInfo version, string directory)
    {
        var projectFileSystem = new ProjectFileSystem(serializer, applicationSettings);
        projectFileSystem.Initialize(project, version);
        await referenceManagerFactory.CreateReferenceManagerForProjectCreationAsync(project.ProjectId,
            version.ToString(), projectFileSystem).ConfigureAwait(false);

        foreach (var asset in new[]
        {
            Path.Combine(directory, Constants.AutomationProcessFileName),
            Path.Combine(directory, Constants.DataModelDirectory, $"{Constants.AutomationProcessDataModelName}.cs"),
            Path.Combine(directory, Constants.ScriptsDirectory, Constants.InitializeEnvironmentScript)
        })
        {
            if (!File.Exists(asset)) throw new FileNotFoundException($"Pending initial project asset '{asset}' is missing.", asset);
            await persistence.AddOrUpdateDataFileAsync(project, version, asset, project.ProjectId).ConfigureAwait(false);
        }
    }
}

public enum AutomationProjectManagementErrorCode
{
    InvalidName,
    CreateFailed,
    ScaffoldFailed,
    ScaffoldCleanupFailed,
    ScaffoldPartialFailure,
    DirtyReloadConflict,
    RevisionRequired,
    RevisionConflict,
    InvalidProjectId,
    InvalidVersion,
    PersistenceFailure,
    UnknownProject,
    UnknownVersion,
    InvalidProjectReferences,
    UnknownApplication,
    UnknownControl,
    UnknownControlVersion,
    UnknownControlReference,
    ReferenceRefreshDeferred,
    UnknownFixture,
    InvalidFixtureId,
    InvalidFixtureMetadata,
    DuplicateFixtureName,
    FixtureDeletionConfirmationRequired,
    UnsavedFixtureConflict,
    FixturePartialFailure,
    FixtureRecoveryNotFound,
    FixtureRecoveryIdentityMismatch,
    UnknownTestCase,
    InvalidTestCaseId,
    InvalidTestCaseMetadata,
    DuplicateTestCaseName,
    UnsavedTestCaseConflict,
    TestCasePartialFailure,
    TestCaseRecoveryNotFound,
    TestCaseRecoveryIdentityMismatch,
    TestCaseAssignmentUncertain,
    InvalidDataModelFileName,
    InvalidDataModelFiles,
    DuplicateDataModelFile,
    UnknownDataModelFile,
    DataModelCompilationFailed,
    BreakingDataModelChange,
    BreakingDataModelChangeNotAllowed,
    DirtyDataModelBuffer,
    DataModelPersistencePartialFailure,
    PublishedVersionNotEditable,
    DataModelReconciliationRequired,
    DataModelRecoveryStateInvalid,
    DataModelRecoveryNotFound,
    UnknownDataSource,
    InvalidDataSource,
    DuplicateDataSourceName,
    DataSourceAssigned,
    UnknownDataSourceGroup,
    DuplicateDataSourceGroup,
    InvalidDataSourceGroup,
    DataSourcePartialFailure,
    DataSourceRecoveryNotFound,
    DataSourceRecoveryRequired,
    DataSourceRecoveryIdentityMismatch,
    UnknownDataSourceTargetType,
    InvalidDataSourceTargetType,
    UnsavedDataSourceConflict,
    PublishValidationFailed,
    PublishPartialFailure,
    PublishRecoveryRequired,
    DirtyPublishConflict
}
