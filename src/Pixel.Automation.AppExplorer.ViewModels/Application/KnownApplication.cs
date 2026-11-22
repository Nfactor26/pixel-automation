using System;

namespace Pixel.Automation.AppExplorer.ViewModels.Application
{
    public class KnownApplication
    {
        /// <summary>
        /// DisplayName of the Known Application. This is used as a menuitem header for add application menu
        /// </summary>
        public string DisplayName { get; set; }

        /// <summary>
        /// Any information associated with this application that should be shown as a tooltip
        /// </summary>
        public string Description { get; set; }

        /// <summary>Stable key of the installed application type selected in the add menu.</summary>
        public string TypeKey { get; set; }

        /// <summary>
        /// Supported platforms by the application
        /// </summary>
        public List<string> SupportedPlatforms { get; set; }

        /// <summary>
        /// constructor
        /// </summary>
        public KnownApplication()
        {

        }

        public KnownApplication(string displayName, string description, string typeKey, List<string> supportedPlatforms)
        {
            this.DisplayName = displayName;
            this.Description = description;
            this.TypeKey = typeKey;
            this.SupportedPlatforms = supportedPlatforms;
        }
    }
}
