#nullable enable
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Projects;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using System.IO;

namespace Pixel.Automation.Designer.ViewModels.Mcp;

/// <summary>Adapts Designer's saved application inventory to the project-layer control catalog contract.</summary>
public sealed class DesignerAutomationControlVersionCatalog : IAutomationControlVersionCatalog
{
    private readonly IApplicationDataManager applicationDataManager;

    public DesignerAutomationControlVersionCatalog(IApplicationDataManager applicationDataManager)
    {
        this.applicationDataManager = applicationDataManager;
    }

    public AutomationControlVersionCatalogEntry? GetControlVersions(string applicationId, string controlId)
    {
        var application = applicationDataManager.GetSavedApplication(applicationId);
        if (application == null || application.IsDeleted)
        {
            return null;
        }

        try
        {
            var versions = applicationDataManager.GetAllVersionsOfControl(applicationId, controlId)
                .Where(control => !control.IsDeleted && control.Version != null)
                .Select(control => control.Version)
                .ToArray();
            return new AutomationControlVersionCatalogEntry(true, versions);
        }
        catch (DirectoryNotFoundException)
        {
            return new AutomationControlVersionCatalogEntry(true, Array.Empty<Version>());
        }
    }
}
