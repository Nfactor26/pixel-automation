using Pixel.Automation.Core.Models;

namespace Pixel.Automation.AppExplorer.ViewModels.Application;

/// <summary>Updates the explorer projection after an application has been committed.</summary>
public interface IApplicationExplorerUpdater
{
    /// <param name="application">Persisted application description to display.</param>
    /// <param name="selectApplication">Select the new application, or preserve the current selection.</param>
    Task AddCreatedApplicationAsync(ApplicationDescription application, bool selectApplication);

    /// <summary>Refreshes an existing committed application and notifies open automation editors.</summary>
    Task RefreshUpdatedApplicationAsync(ApplicationDescription application, string revision);
}
