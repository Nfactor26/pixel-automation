using Caliburn.Micro;
using Notifications.Wpf.Core;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.AppExplorer.ViewModels.Contracts;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Editor.Core;
using Pixel.Automation.Editor.Notifications;
using Pixel.Persistence.Services.Client;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests
{

    [TestFixture]
    public class ApplicationExplorerViewModelFixture
    {
        private IEventAggregator eventAggregator;
        private IApplicationTypeRegistry applicationTypeRegistry;
        private IApplicationCreationService applicationCreationService;
        private IApplicationDataManager applicationDataManager;
        private IApplicationAware childScreen;
        private IWindowManager windowManager;
        private INotificationManager notificationManager;

        [OneTimeSetUp]
        public void OneTimeSetup()
        {
            eventAggregator = Substitute.For<IEventAggregator>();
            applicationTypeRegistry = Substitute.For<IApplicationTypeRegistry>();
            applicationDataManager = Substitute.For<IApplicationDataManager>();
            childScreen = Substitute.For<IApplicationAware>();
            windowManager = Substitute.For<IWindowManager>();
            notificationManager = Substitute.For<INotificationManager>();

            var application = CreateApplicationDescription();
            applicationDataManager.GetAllApplications().Returns(new[] { application });
            var typeKey = "MockApplication.Plugin:Pixel.Automation.AppExplorer.ViewModels.Tests.MockApplication";
            applicationTypeRegistry.Applications.Returns(new[]
            {
                new ApplicationTypeInfo(typeKey, typeof(MockApplication), "Mock Application", "Mock application description", new[] { "WINDOWS" })
            });
            applicationCreationService = Substitute.For<IApplicationCreationService>();
            applicationCreationService.CreateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<System.Text.Json.JsonElement?>())
                .Returns(_ => Task.FromResult(CreateCreationResult()));

            eventAggregator.HandlerExistsFor(Arg.Is<Type>(typeof(RepositoryApplicationOpenedEventArgs))).Returns(true);
        }

        [TearDown]
        public void TearDown()
        {
            eventAggregator.ClearReceivedCalls();
            applicationDataManager.ClearReceivedCalls();
            applicationDataManager.AddApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(_ => Task.CompletedTask);
            applicationDataManager.GetApplicationForReconciliationAsync(Arg.Any<string>())
                .Returns(Task.FromResult<ApplicationDescription>(null));
            applicationTypeRegistry.ClearReceivedCalls();
            applicationCreationService.ClearReceivedCalls();
            applicationCreationService.CreateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<System.Text.Json.JsonElement?>())
                .Returns(_ => Task.FromResult(CreateCreationResult()));
            childScreen.ClearReceivedCalls();
            notificationManager.ClearReceivedCalls();
        }

        [Test]
        public void ValidateThatApplicationExplorerViewModelCanBeCorrectlyInitialized()
        {
            var applicationExplorerViewModel = CreateViewModel();

            Assert.That(applicationExplorerViewModel.Applications.Count, Is.EqualTo(1));
            Assert.That(applicationExplorerViewModel.KnownApplications.Count, Is.EqualTo(1));
            Assert.That(applicationExplorerViewModel.ChildViews.Count, Is.EqualTo(1));
            Assert.That(applicationExplorerViewModel.PreferredLocation, Is.EqualTo(PaneLocation.Bottom));
            Assert.That(applicationExplorerViewModel.PreferredHeight, Is.EqualTo(280));

            applicationDataManager.Received(1).GetAllApplications();
        }

        /// <summary>
        /// Double clicking an application on the application explorer view should show the child view e.g. control explorer
        /// </summary>
        [Test]
        public void ValidateThatCanOpenChildView()
        {
            var applicationExplorerViewModel = CreateViewModel();
            var applicationDescription = applicationExplorerViewModel.Applications.First();
            applicationExplorerViewModel.OpenApplication(applicationDescription);

            Assert.That(applicationExplorerViewModel.IsApplicationOpen);
            childScreen.Received(1).SetActiveApplication(Arg.Any<ApplicationDescriptionViewModel>());
            eventAggregator.Received(1).HandlerExistsFor(Arg.Is<Type>(typeof(RepositoryApplicationOpenedEventArgs)));
            eventAggregator.Received(1).PublishOnUIThreadAsync(Arg.Any<object>());
        }

        /// <summary>
        /// Clicking on back button on screen should activate the application explorer view up from child view
        /// </summary>
        [Test]
        public void ValidateThatCanGoBackToParentView()
        {
            var applicationExplorerViewModel = CreateViewModel();
            var applicationDescription = applicationExplorerViewModel.Applications.First();
            
            applicationExplorerViewModel.OpenApplication(applicationDescription);
            Assert.That(applicationExplorerViewModel.IsApplicationOpen);
          
            applicationExplorerViewModel.GoBack();
            Assert.That(applicationExplorerViewModel.IsApplicationOpen == false);
            childScreen.Received(1).SetActiveApplication(Arg.Is(default(ApplicationDescriptionViewModel)));
            eventAggregator.Received(2).HandlerExistsFor(Arg.Is<Type>(typeof(RepositoryApplicationOpenedEventArgs)));
            eventAggregator.Received(2).PublishOnUIThreadAsync(Arg.Any<object>());
        }

        [Test]
        public async Task ValidateThatNewApplicationCanBeAdded()
        {
            var applicationExplorerViewModel = CreateViewModel();
            var knownApplication = applicationExplorerViewModel.KnownApplications.First();

            await applicationExplorerViewModel.AddApplication(knownApplication);
            Assert.That(applicationExplorerViewModel.Applications.Count, Is.EqualTo(2));
            Assert.That(knownApplication.DisplayName, Is.EqualTo("Mock Application"));
            Assert.That(knownApplication.SupportedPlatforms, Is.EqualTo(new[] { "WINDOWS" }));
            Assert.That(applicationExplorerViewModel.SelectedApplication.ApplicationType, Is.EqualTo(typeof(MockApplication).Name));
            Assert.That(applicationExplorerViewModel.SelectedApplication.Screens.Select(screen => screen.ScreenName), Is.EqualTo(new[] { "Home" }));
            await applicationCreationService.Received(1).CreateAsync(knownApplication.TypeKey, null, null);
            await eventAggregator.Received(2).PublishOnUIThreadAsync(Arg.Any<object>());
        }

        [Test]
        public async Task FailedPersistenceDoesNotAddApplicationToExplorer()
        {
            applicationCreationService.CreateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<System.Text.Json.JsonElement?>())
                .Returns(_ => Task.FromException<ApplicationCreationResult>(new InvalidOperationException("Persistence failed.")));
            var explorer = CreateViewModel();

            await explorer.AddApplication(explorer.KnownApplications.Single());

            Assert.That(explorer.Applications.Count, Is.EqualTo(1));
            await applicationCreationService.Received(1).CreateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<System.Text.Json.JsonElement?>());
        }

        [Test]
        public async Task RefreshingFromMcpPreservesTheExplorerSelection()
        {
            var explorer = CreateViewModel();
            var selectedApplication = explorer.Applications.Single();
            explorer.SelectedApplication = selectedApplication;
            var newApplication = new MockApplication { ApplicationName = "From MCP" };
            var description = new ApplicationDescription(newApplication)
            {
                ApplicationType = typeof(MockApplication).Name,
                SupportedPlatforms = new[] { "WINDOWS" }
            };
            description.Screens.Add(new ApplicationScreen("Home"));

            await explorer.AddCreatedApplicationAsync(description, selectApplication: false);

            Assert.That(explorer.Applications.Count, Is.EqualTo(2));
            Assert.That(explorer.SelectedApplication, Is.SameAs(selectedApplication));
        }

        /// <summary>
        /// Double clicking the name of an application on view toggles the CanEdit state so that there is an editable text box visible to rename the application
        /// </summary>
        [Test]
        public void ValidateThatCanToggleRename()
        {
            var applicationExplorerViewModel = CreateViewModel();
            var applicationDescription = applicationExplorerViewModel.Applications.First();

            applicationExplorerViewModel.SelectedApplication = applicationDescription;
            applicationExplorerViewModel.ToggleRename(applicationDescription);

            Assert.That(applicationExplorerViewModel.CanEdit);
        }
       

        ApplicationDescription CreateApplicationDescription()
        {
            IApplication applicationDetails = Substitute.For<IApplication>();
            applicationDetails.ApplicationName.Returns("NotePad");
            applicationDetails.ApplicationId.Returns("application-id");
            return new ApplicationDescription(applicationDetails)
            {
                ApplicationName = "NotePad",
                ApplicationDetails = applicationDetails
            };
        }

        ApplicationExplorerViewModel CreateViewModel()
        {
            return new ApplicationExplorerViewModel(eventAggregator, applicationDataManager, applicationTypeRegistry, applicationCreationService,
                new[] { childScreen }, windowManager, notificationManager);
        }

        private static ApplicationCreationResult CreateCreationResult()
        {
            var application = new MockApplication { ApplicationName = "Created" };
            var description = new ApplicationDescription(application)
            {
                ApplicationType = application.GetType().Name,
                SupportedPlatforms = new[] { "WINDOWS" }
            };
            var homeScreen = new ApplicationScreen("Home");
            description.Screens.Add(homeScreen);
            using var settings = System.Text.Json.JsonDocument.Parse("{}");
            return new ApplicationCreationResult(description, homeScreen.ScreenId, settings.RootElement.Clone());
        }
    }
}
