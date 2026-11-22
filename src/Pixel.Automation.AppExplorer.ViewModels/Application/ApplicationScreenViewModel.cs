using Dawn;
using Pixel.Automation.Applications;
using Pixel.Automation.Editor.Core;

namespace Pixel.Automation.AppExplorer.ViewModels.Application
{
    public class ApplicationScreenViewModel : SmartScreen
    {
        private readonly ApplicationDescriptionViewModel applicationDescriptionViewModel;

        private string screenName;

        public string ScreenName
        {
            get => screenName;
            set
            {
                screenName = value;
                ValidateScreenName(value);
                NotifyOfPropertyChange(() => ScreenName);
                NotifyOfPropertyChange(() => CanCreateScreen);
            }
        }

        public ApplicationScreenViewModel(ApplicationDescriptionViewModel applicationDescriptionViewModel)
        {
            this.DisplayName = "Create New Application Screen";
            this.applicationDescriptionViewModel = Guard.Argument(applicationDescriptionViewModel).NotNull();
        }

        public async Task CreateNewScreen()
        {
            if(this.CanCreateScreen)
            {              
                await this.TryCloseAsync(true);               
            }           
        }

        public bool CanCreateScreen
        {
            get
            {
                return !this.HasErrors && ApplicationScreenNamePolicy.Validate(ScreenName, ExistingScreenNames()) == null;
            }         
        }

        private void ValidateScreenName(string screenName)
        {
            ClearErrors(nameof(ScreenName));
            var validationError = ApplicationScreenNamePolicy.Validate(screenName, ExistingScreenNames());
            if (validationError != null)
                AddOrAppendErrors(nameof(ScreenName), validationError.Message);

        }

        private IEnumerable<string> ExistingScreenNames() =>
            applicationDescriptionViewModel.Screens.Select(screen => screen.ScreenName);

        public async void Cancel()
        {
            await this.TryCloseAsync(false);
        }

    }
}
