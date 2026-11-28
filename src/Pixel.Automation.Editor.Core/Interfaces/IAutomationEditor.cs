using Pixel.Automation.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pixel.Automation.Editor.Core.Interfaces
{
    public interface IAutomationEditor : IEditor, IDisposable
    {
        /// <summary>
        /// Project loaded in to Automation Editor
        /// </summary>
        AutomationProject CurrentProject { get; }

        /// <summary>Version currently loaded in the editor.</summary>
        VersionInfo CurrentVersion { get; }

        /// <summary>Whether an open fixture or case has edits not yet persisted.</summary>
        bool HasUnsavedChanges { get; }
        Task<bool> HasUnsavedDataModelChangesAsync();
        Task<string> RefreshDataModelAfterPersistedWriteAsync();

        bool HasUnsavedFixtureChanges(string fixtureId);
        bool IsFixtureBeingEdited(string fixtureId);
        bool HasUnsavedTestCaseChanges(string fixtureId, string testCaseId);
        bool IsTestCaseBeingEdited(string fixtureId, string testCaseId);
        bool HasUnsavedDataSourceChanges(string dataSourceId);
        bool IsDataSourceBeingEdited(string dataSourceId);
        bool HasAnyUnsavedDataSourceChanges { get; }
        Task RefreshDataSourcesAfterPersistedWriteAsync(ProjectReferences references);

        Task ApplyPersistedFixtureChangeAsync(Pixel.Automation.Core.TestData.TestFixture fixture, bool deleted,
            ProjectReferences references);

        /// <summary>Refresh case membership and exact case view models for one persisted fixture.</summary>
        Task ApplyPersistedTestCaseChangesAsync(Pixel.Automation.Core.TestData.TestFixture fixture,
            IReadOnlyList<Pixel.Automation.Core.TestData.TestCase> testCases, ProjectReferences references);

        /// <summary>Save open test definitions and the automation process.</summary>
        Task SaveProjectAsync();

        /// <summary>Reload persisted state for the current project version without switching editor tabs.</summary>
        Task ReloadFromPersistedStateAsync();

        /// <summary>Refresh editor services after a persisted project reference update.</summary>
        Task<bool> RefreshReferencesAsync();

        /// <summary>Adopt persisted control references without recompiling or reinitializing the editor.</summary>
        Task ApplyControlReferencesAsync();

        /// <summary>
        /// Load project from the current workspace
        /// </summary>
        /// <param name="project"></param>
        Task DoLoad(AutomationProject project, VersionInfo versionInfo = null);

        /// <summary>
        /// Manage prefab references for the project.
        /// </summary>
        /// <returns></returns>

        Task ManagePrefabReferencesAsync();       

    }
}
