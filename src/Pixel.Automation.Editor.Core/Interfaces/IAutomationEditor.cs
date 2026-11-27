using Pixel.Automation.Core.Models;
using System;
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

        /// <summary>Save open test definitions and the automation process.</summary>
        Task SaveProjectAsync();

        /// <summary>Reload persisted state for the current project version without switching editor tabs.</summary>
        Task ReloadFromPersistedStateAsync();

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
