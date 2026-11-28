using System.Threading.Tasks;

using System.Collections.Generic;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Core.Models;

namespace Pixel.Automation.Editor.Core.Interfaces
{
    public interface ITestExplorer
    {
        /// <summary>Whether any open fixture or case contains unsaved edits.</summary>
        bool HasUnsavedChanges { get; }

        bool HasUnsavedChangesForFixture(string fixtureId);
        bool IsFixtureBeingEdited(string fixtureId);
        bool HasUnsavedChangesForTestCase(string fixtureId, string testCaseId);
        bool IsTestCaseBeingEdited(string fixtureId, string testCaseId);

        Task ApplyPersistedFixtureChangeAsync(TestFixture fixture, bool deleted, ProjectReferences references);
        Task ApplyPersistedTestCaseChangesAsync(TestFixture fixture, IReadOnlyList<TestCase> testCases, ProjectReferences references);

        Task RefreshFromDiskAsync();

        Task<TestExplorerReloadSnapshot> StageReloadFromDiskAsync(ProjectReferences references = null);

        Task CommitReloadFromDiskAsync(TestExplorerReloadSnapshot snapshot);

        Task ReopenAfterDiskRefreshAsync();

        /// <summary>
        /// Add a new test fixture to the automation project
        /// </summary>
        /// <returns></returns>
        Task AddTestFixtureAsync();

        /// <summary>
        /// Open a TestFixture for edit given it's fixtureId
        /// </summary>
        /// <param name="fixtureId"></param>
        /// <returns></returns>
        Task OpenTestFixtureAsync(string fixtureId);

        /// <summary>
        /// Close an open TestFixture given it's fixtureId 
        /// </summary>
        /// <param name="fixtureId"></param>
        /// <returns></returns>
        Task CloseTestFixtureAsync(string fixtureId);

        /// <summary>
        /// Open a TestCase for edit given it's testCaseId
        /// </summary>
        /// <param name="testCaseId"></param>
        /// <returns></returns>
        Task OpenTestCaseAsync(string testCaseId);

        /// <summary>
        /// Close an open TestCase given it's testCaseId
        /// </summary>
        /// <param name="testCaseId"></param>
        /// <returns></returns>
        Task CloseTestCaseAsync(string testCaseId);

        /// <summary>
        /// Execute the OneTimeSetUpEntity component from automation process
        /// </summary>
        /// <returns></returns>
        Task SetUpEnvironmentAsync();

        /// <summary>
        /// Execute the OneTimeTearDownEntity component from automation process
        /// </summary>
        /// <returns></returns>
        Task TearDownEnvironmentAsync();

        /// <summary>
        /// Save all the open test cases locally on disk
        /// Changes are pushed to persistent storage when project is saved.
        /// </summary>
        Task SaveAll();
    }
    public sealed record TestExplorerReloadSnapshot(IReadOnlyList<TestFixture> Fixtures,
        IReadOnlyList<TestCase> TestCases, IReadOnlyList<string> OpenFixtureIds, IReadOnlyList<string> OpenCaseIds);
}
