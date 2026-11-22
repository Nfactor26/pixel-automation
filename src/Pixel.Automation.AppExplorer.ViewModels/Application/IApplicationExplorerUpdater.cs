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

    /// <summary>Reloads committed screen membership after verifying the assigned screen ID, without changing selection.</summary>
    /// <param name="applicationId">ID of the application whose committed snapshot is reloaded.</param>
    /// <param name="screenId">Assigned ID that must be present before the explorer model is replaced.</param>
    Task RefreshAddedScreenAsync(string applicationId, string screenId);
}
