using Pixel.Automation.Core.TestData;
using System.Threading.Tasks;

using System.Collections.Generic;
using Pixel.Automation.Core.Models;

namespace Pixel.Automation.Editor.Core.Interfaces
{
    /// <summary>
    /// Module for managing the <see cref="TestDataSource"/> e.g. create or edit.
    /// </summary>
    public interface ITestDataRepository
    {
        Task RefreshFromDiskAsync();
        Task RefreshFromDiskAsync(ProjectReferences references);
        Task<TestDataExplorerReloadSnapshot> StageReloadFromDiskAsync(ProjectReferences references = null);
        void CommitReloadFromDisk(TestDataExplorerReloadSnapshot snapshot);
        bool HasUnsavedChangesForSource(string dataSourceId);
        bool IsSourceBeingEdited(string dataSourceId);
        bool HasAnyUnsavedChanges { get; }
        /// <summary>
        /// Show the wizard for creating a coded test data source
        /// </summary>
        Task CreateCodedTestDataSource();

        /// <summary>
        /// Show the wizard for creating a csv backed test data source
        /// </summary>
        Task CreateCsvTestDataSource();

        /// <summary>
        /// Open an existing TestData source for edit
        /// </summary>
        /// <param name="testDataSource"></param>
        Task EditDataSource(TestDataSource testDataSource);
    }
    public sealed record TestDataExplorerReloadSnapshot(
        IReadOnlyDictionary<string, IReadOnlyList<TestDataSource>> SourcesByGroup,
        string SelectedGroup, string SelectedDataSourceId);
}
