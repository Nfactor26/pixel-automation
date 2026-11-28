using Caliburn.Micro;
using Dawn;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Projects;
using Pixel.Persistence.Services.Client.Interfaces;

namespace Pixel.Automation.Designer.ViewModels.VersionManager;

public class ProjectVersionViewModel : PropertyChangedBase
{
    private readonly AutomationProject automationProject;

    public VersionInfo ProjectVersion { get; }

    public Version Version
    {
        get => ProjectVersion.Version;
        set => ProjectVersion.Version = value;
    }

    public bool IsPublished => ProjectVersion.IsPublished;

    /// <summary>Indicates if this version is the active version, which is open for edit by default.</summary>
    public bool IsActive
    {
        get => ProjectVersion.IsActive;
        set
        {
            if (ProjectVersion.IsActive && !value) ProjectVersion.IsActive = false;
            NotifyOfPropertyChange(() => IsActive);
            NotifyOfPropertyChange(() => IsPublished);
        }
    }

    public bool CanPublish => !IsPublished;
    public bool CanClone => IsPublished;

    public string DataModelAssembly
    {
        get => ProjectVersion.DataModelAssembly;
        private set
        {
            if (ProjectVersion.IsPublished && !string.IsNullOrEmpty(value)) ProjectVersion.DataModelAssembly = value;
            NotifyOfPropertyChange(() => DataModelAssembly);
        }
    }

    public ProjectVersionViewModel(AutomationProject automationProject, VersionInfo projectVersion)
    {
        this.automationProject = Guard.Argument(automationProject, nameof(automationProject)).NotNull();
        ProjectVersion = Guard.Argument(projectVersion, nameof(projectVersion)).NotNull();
    }

    public async Task<VersionInfo> CloneAsync(IProjectDataManager projectDataManager)
    {
        VersionInfo newVersion;
        if (!automationProject.AvailableVersions.Any(item => item.Version.Major == ProjectVersion.Version.Major + 1))
        {
            newVersion = new VersionInfo(new Version(ProjectVersion.Version.Major + 1, 0, 0, 0)) { IsActive = true };
        }
        else
        {
            var versionsWithSameMajor = automationProject.AvailableVersions.Select(item => item.Version)
                .Where(item => item.Major == ProjectVersion.Version.Major);
            var nextMinor = versionsWithSameMajor.Select(item => item.Minor).DefaultIfEmpty(-1).Max() + 1;
            newVersion = new VersionInfo(new Version(ProjectVersion.Version.Major, nextMinor, 0, 0)) { IsActive = true };
        }
        await projectDataManager.AddProjectVersionAsync(automationProject, newVersion, ProjectVersion);
        return newVersion;
    }

    public void ApplyPublishedResult(AutomationProjectPublishResult result)
    {
        ProjectVersion.IsActive = false;
        DataModelAssembly = result.AssemblyName + ".dll";
        NotifyOfPropertyChange(() => IsActive);
        NotifyOfPropertyChange(() => IsPublished);
        NotifyOfPropertyChange(() => CanPublish);
        NotifyOfPropertyChange(() => CanClone);
    }
}
