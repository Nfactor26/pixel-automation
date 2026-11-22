using Dawn;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Editor.Core;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Automation.AppExplorer.ViewModels.Application
{
    public class RenameScreenViewModel : SmartScreen
    {
        private readonly ApplicationDescriptionViewModel applicationDescriptionViewModel;
        private readonly string screenId;

      
        public string ScreenName { get; private set; }
        

        private string newScreenName;

        public string NewScreenName
        {
            get => newScreenName;
            set
            {
                newScreenName = value;
                ValidateScreenName(value);
                NotifyOfPropertyChange(() => NewScreenName);
                NotifyOfPropertyChange(() => CanRenameScreen);
            }
        }

        /// <summary>
        /// constructor
        /// </summary>
        /// <param name="applicationDescriptionViewModel"></param>
        /// <param name="screenName"></param>
        public RenameScreenViewModel(ApplicationDescriptionViewModel applicationDescriptionViewModel, string screenName)
            : this(applicationDescriptionViewModel, screenName, null)
        {
        }

        public RenameScreenViewModel(ApplicationDescriptionViewModel applicationDescriptionViewModel, ApplicationScreen screen)
            : this(applicationDescriptionViewModel, Guard.Argument(screen).NotNull().Value.ScreenName, screen.ScreenId)
        {
        }

        private RenameScreenViewModel(ApplicationDescriptionViewModel applicationDescriptionViewModel, string screenName, string screenId)
        {
            this.DisplayName = "Rename Screen";
            this.applicationDescriptionViewModel = Guard.Argument(applicationDescriptionViewModel).NotNull();
            this.ScreenName = Guard.Argument(screenName).NotNull().NotEmpty();
            this.screenId = screenId;
        }

        /// <summary>
        /// Rename screen to a new value
        /// </summary>
        /// <returns></returns>
        public async Task RenameScreen()
        {
            if (this.CanRenameScreen)
            {              
                await this.TryCloseAsync(true);
            }
        }

        /// <summary>
        /// Check if it is possible to rename screen
        /// </summary>
        public bool CanRenameScreen
        {
            get
            {
                return !this.HasErrors && ApplicationScreenNamePolicy.Validate(NewScreenName, ExistingScreenNames()) == null;
            }
        }

        /// <summary>
        /// Validate screen name
        /// </summary>
        /// <param name="newScreenName"></param>
        private void ValidateScreenName(string newScreenName)
        {
            ClearErrors(nameof(NewScreenName));
            var validationError = ApplicationScreenNamePolicy.Validate(newScreenName, ExistingScreenNames());
            if (validationError != null)
                AddOrAppendErrors(nameof(NewScreenName), validationError.Message);
        }

        /// <summary>
        /// Check if new screen name is available
        /// </summary>
        /// <param name="screenName"></param>
        /// <returns></returns>
        private IEnumerable<string> ExistingScreenNames() => applicationDescriptionViewModel.Screens
            .Where(screen => screenId != null
                ? screen.ScreenId != screenId
                : !string.Equals(screen.ScreenName, ScreenName, StringComparison.OrdinalIgnoreCase))
            .Select(screen => screen.ScreenName);

        /// <summary>
        /// Cancel rename screen operation
        /// </summary>
        public async void Cancel()
        {
            await this.TryCloseAsync(false);
        }
    }
}
