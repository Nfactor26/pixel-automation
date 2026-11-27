using Dawn;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Editor.Core;
using Pixel.Automation.Projects;
using Serilog;
using System.Diagnostics;

namespace Pixel.Automation.Designer.ViewModels
{
    public class NewProjectViewModel : SmartScreen, INewProject
    {
        private readonly ILogger logger = Log.ForContext<NewProjectViewModel>();
        private readonly IAutomationProjectCreationService creationService;
        public AutomationProject NewProject { get; private set; }

        public string Name
        {
            get => this.NewProject.Name;
            set
            {
                this.NewProject.Name = value ?? string.Empty;
                ValidateProjectName(this.NewProject.Name);
                NotifyOfPropertyChange(() => Name);
                NotifyOfPropertyChange(() => CanCreateNewProject);
            }
        }

        public NewProjectViewModel(IAutomationProjectCreationService creationService)
        {
            this.DisplayName = "Create New Project";
            this.creationService = Guard.Argument(creationService, nameof(creationService)).NotNull().Value;
            this.NewProject = new AutomationProject();
            this.NewProject.AvailableVersions.Add(new VersionInfo(new Version(1, 0, 0, 0)) { IsActive = true });
        }

        public async Task CreateNewProject()
        {
            using (var activity = Telemetry.DefaultSource?.StartActivity(nameof(CreateNewProject), ActivityKind.Internal))
            {
                activity?.SetTag("ProjectName", this.Name.Trim());
                try
                {
                    if (!CanCreateNewProject)
                        throw new InvalidOperationException(this.GetErrors(nameof(Name)).Cast<string>().FirstOrDefault()
                            ?? "Project name is invalid or already in use.");
                    this.NewProject = await creationService.CreateProjectAsync(this.Name);
                    activity?.SetTag("ProjectName", this.NewProject.Name);
                    activity?.SetTag("Namespace", this.NewProject.Namespace);
                    activity?.SetTag("ProjectId", this.NewProject.ProjectId);
                    await this.TryCloseAsync(true);
                }
                catch (Exception exception)
                {
                    logger.Error(exception, "Could not create automation project {ProjectName}", this.NewProject.Name);
                    activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
                    await this.TryCloseAsync(false);
                }
            }
        }

        public bool CanCreateNewProject => !HasErrors && !string.IsNullOrEmpty(Name);

        public void ValidateProjectName(string projectName)
        {
            ClearErrors(nameof(Name));
            ValidateRequiredProperty(nameof(Name), projectName);
            var error = creationService.ValidateProjectName(projectName);
            if (error != null) AddOrAppendErrors(nameof(Name), error);
        }

        public async void Cancel() => await this.TryCloseAsync(false);
    }
}
