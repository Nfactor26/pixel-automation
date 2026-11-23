using Pixel.Automation.Core.Models;
using System;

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

    /// <summary>Refreshes a saved control after verifying its exact revision and screen membership.</summary>
    /// <param name="applicationId">Owner application ID.</param>
    /// <param name="screenId">Committed screen ID.</param>
    /// <param name="controlId">Assigned control ID.</param>
    /// <param name="version">Exact committed control revision.</param>
    /// <returns>True when the committed control is readable and its explorer model was updated.</returns>
    Task<bool> RefreshAddedControlAsync(string applicationId, string screenId, string controlId, Version version);
}
