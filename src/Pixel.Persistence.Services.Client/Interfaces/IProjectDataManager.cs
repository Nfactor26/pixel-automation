using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using System.Collections.Generic;
using System;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Client.Interfaces;

public interface IProjectDataManager
{

    /// <summary>
    /// Load all the automatin project from disk and return loaded projects
    /// </summary>
    /// <returns></returns>
    IEnumerable<AutomationProject> GetAllProjects();

    /// <summary>Load one local automation project by its directory and metadata file ID.</summary>
    /// <param name="projectId">Opaque project identifier.</param>
    /// <returns>The local project, or null when its canonical metadata file is absent.</returns>
    AutomationProject GetProjectById(string projectId);

    /// <summary>Compute a stable revision token for the committed files of one project version.</summary>
    string GetProjectVersionRevision(string projectId, VersionInfo projectVersion);

    Task<ProjectReferences> ReadProjectReferencesAsync(AutomationProject project, VersionInfo projectVersion);

    /// <summary>
    /// Add a new project
    /// </summary>
    /// <param name="automationProject"></param>       
    /// <returns></returns>
    Task AddProjectAsync(AutomationProject automationProject);

    /// <summary>
    /// Add a new version to project by cloning data from an existing version
    /// </summary>
    /// <param name="automationProject"></param>
    /// <param name="newVersion"></param>
    /// <param name="cloneFrom"></param>
    /// <returns></returns>
    Task AddProjectVersionAsync(AutomationProject automationProject, VersionInfo newVersion, VersionInfo cloneFrom);

    /// <summary>
    /// Update details of an existing version of AutomationProject
    /// </summary>
    /// <param name=""></param>
    /// <param name="projectVersion"></param>
    /// <returns></returns>
    Task UpdateProjectVersionAsync(AutomationProject automationProject, VersionInfo projectVersion);

    /// <summary>
    /// Add a data file to a given version of project
    /// </summary>
    /// <param name="automationProject"></param>
    /// <param name="projectVersion"></param>
    /// <param name="fileName"></param>
    /// <param name="filePath"></param>
    /// <param name="tag"></param>
    /// <returns></returns>
    Task AddOrUpdateDataFileAsync(AutomationProject automationProject, VersionInfo projectVersion, string filePath, string tag);

    /// <summary>
    /// Delete a data file belonging to given version of project
    /// </summary>
    /// <param name="automationProject"></param>
    /// <param name="projectVersion"></param>
    /// <param name="filePath"></param>
    /// <returns></returns>
    Task DeleteDataFileAsync(AutomationProject automationProject, VersionInfo projectVersion, string filePath);

    /// <summary>
    /// Download all the newer project files
    /// </summary>
    /// <returns></returns>
    Task DownloadProjectsAsync();

    /// <summary>
    /// Download a file with specified nme for the version of AutomtionProject being managed
    /// </summary>
    /// <returns></returns>
    Task DownloadProjectDataFileByNameAsync(AutomationProject automationProject, VersionInfo projectVersion, string fileName);

    /// <summary>
    /// Download all the data files belonging to the version of AutomationProject being managed
    /// </summary>
    /// <returns></returns>
    Task DownloadProjectDataFilesAsync(AutomationProject automationProject, VersionInfo projectVersion);

    /// <summary>
    /// Download data model files (*.cs) belonging to the version of AutomationProject being managed
    /// </summary>
    /// <param name="automationProject"></param>
    /// <param name="projectVersion"></param>
    /// <returns></returns>
    Task DownloadDataModelFilesAsync(AutomationProject automationProject, VersionInfo projectVersion);

    /// <summary>
    /// Save the data files belonging to the version of AutomationProject being managed
    /// </summary>
    /// <returns></returns>
    Task SaveProjectDataAsync(AutomationProject automationProject, VersionInfo projectVersion);

}

/// <summary>
/// Defines contract for managing test cases, test fixutres and test data asssociated with a specific version of Project 
/// </summary>
public interface IProjectAssetsDataManager : ITestCaseManager, ITestFixtureManager, ITestDataManager
{
    /// <summary>
    /// Initialize the ProjectDataManager with the AutomationProject and it's version to manage
    /// </summary>
    /// <param name="automationProject"></param>
    /// <param name="projectVersion"></param>
    void Initialize(AutomationProject automationProject, VersionInfo projectVersion);

    /// <summary>
    /// Dwnload all files belonging to the active version of project having specific tags
    /// </summary>
    /// <param name="tags"></param>
    /// <returns></returns>
    Task DownloadFilesWithTagsAsync(string[] tags);
}

public interface ITestCaseManager
{
    /// <summary>
    /// Get TestCase matching specified testCaseId
    /// </summary> 
    /// <param name="testCaseId">Identifier of test case</param>
    /// <returns></returns>
    Task<TestCase> GetTestCaseAsync(string testCaseId);       

    /// <summary>Read an exact case, returning null only when it is absent online or locally.</summary>
    Task<TestCase> GetTestCaseIfExistsAsync(string testCaseId);

    /// <summary>Read test cases currently owned by one fixture without modifying the local project cache.</summary>

    /// <summary>
    /// Add a new TestCase
    /// </summary>
    /// <param name="testCase"></param>
    /// <returns></returns>
    Task<TestCase> AddTestCaseAsync(TestCase testCase);

    /// <summary>Ensure a case's initial metadata and process/script assets exist without overwriting committed content.</summary>
    Task<TestCase> EnsureTestCaseCreatedAsync(TestCase testCase);

    /// <summary>
    /// Update an existing TestCase
    /// </summary>
    /// <param name="testCase"></param>
    /// <returns></returns>
    Task<TestCase> UpdateTestCaseAsync(TestCase testCase);

    /// <summary>Persist a case data-source assignment without publishing a rejected online update to the local cache.</summary>
    Task<TestCaseDataSourceAssignmentResult> AssignTestCaseDataSourceAsync(TestCase testCase);

    /// <summary>
    /// (soft) Delete an existing TestCase
    /// </summary>
    /// <param name="testCase"></param>
    /// <returns></returns>
    Task DeleteTestCaseAsync(TestCase testCase);

    /// <summary>
    /// Save data files belonging to a TestFixture
    /// </summary>
    /// <param name="testFixture"></param>
    /// <returns></returns>
    Task SaveTestDataAsync(TestCase testCase);

    /// <summary>
    /// Download data files belonging to a TestCase
    /// </summary>
    /// <param name="testCase"></param>
    /// <returns></returns>
    Task DownloadTestDataAsync(TestCase testCase);

    /// <summary>
    /// Download all the TestCases available for the version of AutomationProject being managed
    /// </summary>
    /// <returns></returns>
    Task DownloadAllTestsAsync();

    /// <summary>
    /// Download all the test cases for fixture with specified identifier
    /// </summary>
    /// <param name="fixtureId">Identifier of the fixture</param>
    /// <returns></returns>
    Task DownloadTestCasesForFixtureAsync(string fixtureId);

}

/// <summary>Outcome of a data-source assignment persistence operation.</summary>
public sealed record TestCaseDataSourceAssignmentResult(TestCase TestCase, bool RemoteCommitted, string Warning = null);

/// <summary>Assignment persistence failed before or during remote acknowledgement.</summary>
public sealed class TestCaseDataSourceAssignmentException : Exception
{
    public bool RemoteCommitUncertain { get; }

    public TestCaseDataSourceAssignmentException(string message, bool remoteCommitUncertain, Exception innerException)
        : base(message, innerException)
    {
        RemoteCommitUncertain = remoteCommitUncertain;
    }
}

public interface ITestFixtureManager
{
    /// <summary>
    /// Get TestFixture matching specified fixture id
    /// </summary> 
    /// <param name="fixtureId">Identifier of test fixture</param>
    /// <returns></returns>
    Task<TestFixture> GetTestFixtureAsync(string fixtureId);

    /// <summary>Read an exact fixture, returning null only when it is absent.</summary>
    Task<TestFixture> GetTestFixtureIfExistsAsync(string fixtureId);

    /// <summary>
    /// Add a new TestFixture
    /// </summary>
    /// <param name="testFixture"></param>
    /// <returns></returns>
    Task<TestFixture> AddTestFixtureAsync(TestFixture testFixture);

    /// <summary>Ensure a fixture's local scaffold and remote assets are present without replacing an existing fixture.</summary>
    Task<TestFixture> EnsureTestFixtureCreatedAsync(TestFixture testFixture);

    /// <summary>
    /// Update an existing TestFixture
    /// </summary>
    /// <param name="testFixture"></param>
    /// <returns></returns>
    Task<TestFixture> UpdateTestFixtureAsync(TestFixture testFixture);

    /// <summary>
    /// (soft) Delete an existing TestFixture
    /// </summary>
    /// <param name="testFixture"></param>
    /// <returns></returns>
    Task DeleteTestFixtureAsync(TestFixture testFixture);

    /// <summary>Ensure a fixture and its owned local files are deleted; safe to repeat after partial deletion.</summary>
    Task EnsureTestFixtureDeletedAsync(TestFixture testFixture);

    /// <summary>
    /// Save data files belonging to a TestFixture
    /// </summary>
    /// <param name="testFixture"></param>
    /// <returns></returns>
    Task SaveFixtureDataAsync(TestFixture testFixture);

    /// <summary>
    /// Download data files belonging to a TestFixture
    /// </summary>
    /// <param name="testFixture"></param>
    /// <returns></returns>
    Task DownloadFixtureDataAsync(TestFixture testFixture);

    /// <summary>
    /// Download all the TestFixtures available for the version of AutomationProject being managed
    /// </summary>
    /// <returns></returns>
    Task DownloadAllFixturesAsync();
}

public interface ITestDataManager
{

    /// <summary>
    /// Add a new Test Data Source to specified group
    /// </summary>
    /// <param name="dataSource">Test data source to be added</param>
    /// <param name="groupName">Name of the group to which data source should be added</param>
    /// <returns></returns>
    Task<TestDataSource> AddTestDataSourceAsync(string groupName, TestDataSource dataSource);

    /// <summary>
    /// Update an existing Test Data Source
    /// </summary>
    /// <param name="dataSource"></param>
    /// <returns></returns>
    Task<TestDataSource> UpdateTestDataSourceAsync(TestDataSource dataSource);

    /// <summary>
    /// (soft) Delete an existing Test Data Source
    /// </summary>
    /// <param name="dataSource"></param>
    /// <returns></returns>
    Task DeleteTestDataSourceAsync(TestDataSource dataSource);

    /// <summary>
    /// Save data files belonging to a Test Data Source
    /// </summary>
    /// <param name="dataSource"></param>
    /// <returns></returns>
    Task SaveTestDataSourceDataAsync(TestDataSource dataSource);

    /// <summary>
    /// Download all the Test Data Source and associated data files
    /// </summary>
    /// <param name="dataSource"></param>
    /// <returns></returns>
    Task DownloadAllTestDataSourcesAsync();

}

