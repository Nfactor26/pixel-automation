using Caliburn.Micro;
using Notifications.Wpf.Core;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.AppExplorer.ViewModels.Control;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Editor.Core.Interfaces;
using Pixel.Persistence.Services.Client;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests
{
    /// <summary>
    /// Test Fixture for <see cref="ControlExplorerViewModel"/>
    /// </summary>
    [TestFixture]
    public class ControlExplorerViewModelFixture
    {
        private IControlEditorFactory controlEditorFactory;
        private IControlEditor controlEditor;
        private IEventAggregator eventAggregator;
        private IWindowManager windowManager;
        private INotificationManager notificationManager;
        private IApplicationDataManager applicationDataManager;
        private IApplicationControlRegistrationService controlRegistrationService;
        private IApplicationExplorerDispatcher applicationDispatcher;
        
        [OneTimeSetUp]
        public void SetUp()
        {
            controlEditorFactory = Substitute.For<IControlEditorFactory>();
            controlEditor = Substitute.For<IControlEditor>();
            eventAggregator = Substitute.For<IEventAggregator>();
            windowManager = Substitute.For<IWindowManager>();
            notificationManager = Substitute.For<INotificationManager>();
            applicationDataManager = Substitute.For<IApplicationDataManager>();
            controlRegistrationService = Substitute.For<IApplicationControlRegistrationService>();
            applicationDispatcher = Substitute.For<IApplicationExplorerDispatcher>();
            applicationDispatcher.InvokeAsync(Arg.Any<System.Func<Task>>()).Returns(call => call.Arg<System.Func<Task>>()());
            controlRegistrationService.RegisterAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ControlDescription>(), Arg.Any<Stream>())
                .Returns(call => Task.FromResult(new ApplicationControlRegistrationResult(
                    call.ArgAt<string>(0), call.Arg<ControlDescription>().ControlId, call.ArgAt<string>(1),
                    call.Arg<ControlDescription>().Version ?? new System.Version(1, 0), SavedControl: call.Arg<ControlDescription>())));
            controlEditorFactory.CreateControlEditor(Arg.Any<IControlIdentity>()).Returns(controlEditor);
                      
            var controlDescription = CreateControl("SaveButton");
            applicationDataManager.GetControlsForScreen(Arg.Any<ApplicationDescription>(), Arg.Any<string>()).Returns(new [] { controlDescription });
            this.applicationDataManager.AddOrUpdateControlImageAsync(Arg.Any<ControlDescription>(), Arg.Any<Stream>()).Returns(Path.GetRandomFileName());
        }

        [TearDown]
        public void TearDown()
        {
            controlEditor.ClearReceivedCalls();
            eventAggregator.ClearReceivedCalls();
            windowManager.ClearReceivedCalls();
            applicationDataManager.ClearReceivedCalls();           
            controlRegistrationService.ClearReceivedCalls();
        }

        /// <summary>
        /// Validate that ControlExplorerViewModel has correct initial state when intialized
        /// </summary>
        [Test]
        public void ValidateThatControlExplorerViewModelCanBeInitializedCorrectly()
        {
            var controlExplorer = CreateControlExplorer();

            Assert.That(controlExplorer.Controls.Count, Is.EqualTo(0));
            Assert.That(controlExplorer.SelectedControl is null);
        }

        /// <summary>
        /// Double clicking the name of an control on view should toggle the CanEdit state so that there is an editable text box visible to rename the control
        /// </summary>
        [Test]
        public void ValidateThatCanToggleRename()
        {
            var controlExplorer = CreateControlExplorer();
            var applicationDescription = CreateApplicationDescription();
            controlExplorer.SetActiveApplication(CreateApplicationDescriptionViewModel(applicationDescription));
            var controlToRename = controlExplorer.Controls.First();

            controlExplorer.SelectedControl = controlToRename;
            controlExplorer.ToggleRename(controlToRename);

            Assert.That(controlExplorer.CanEdit);
        }


        /// <summary>
        /// Validate that when active application is changed, control explorer loads the details of available controls
        /// for this application from local store
        /// </summary>
        [Test]
        public void ValidateThatControlsAreLoadedWhenApplicationIsActivated()
        {
            var controlExplorer = CreateControlExplorer();
            var applicationDescription = CreateApplicationDescription();           
            controlExplorer.SetActiveApplication(CreateApplicationDescriptionViewModel(applicationDescription));

            Assert.That(controlExplorer.Controls.Count, Is.EqualTo(1));
            Assert.That(applicationDescription.Screens.Count, Is.EqualTo(1));
            Assert.That(applicationDescription.Screens[0].AvailableControls.Count, Is.EqualTo(1));

            controlExplorer.SetActiveApplication(null);
            Assert.That(controlExplorer.Controls.Count, Is.EqualTo(0));
            Assert.That(applicationDescription.Screens.Count, Is.EqualTo(1));
            Assert.That(applicationDescription.Screens[0].AvailableControls.Count, Is.EqualTo(1));
        }

        /// <summary>
        /// Validate that when the user selects to configure a control , Control Editor screen should open.
        /// Clicking save on screen should save any edits while clicking cancel should discard changes.
        /// </summary>
        /// <param name="wasSaved"></param>
        /// <returns></returns>
        [TestCase(true)]
        [TestCase(false)]
        public async Task ValidateThatControlEditorCanBeOpenedToEditControlConfigurationWhenConfigureOptionIsSelected(bool wasSaved)
        {         
            windowManager.ShowDialogAsync(Arg.Any<IControlEditor>()).Returns(wasSaved);

            var controlExplorer = CreateControlExplorer();
            var applicationDescription = CreateApplicationDescription();
            controlExplorer.SetActiveApplication(CreateApplicationDescriptionViewModel(applicationDescription));
            var controlToConfigure = controlExplorer.Controls.First();

            await controlExplorer.ConfigureControlAsync(controlToConfigure);           

            int expected = wasSaved ? 1 : 0;
            controlEditor.Received(1).Initialize(Arg.Any<ControlDescription>());
            await windowManager.Received(1).ShowDialogAsync(Arg.Any<IControlEditor>());
            await applicationDataManager.Received(expected).UpdateControlAsync(Arg.Any<ControlDescription>());
            applicationDataManager.Received(0).SaveApplicationToDisk(Arg.Any<ApplicationDescription>());

        }

        /// <summary>
        /// Validate that when the user selects to edit control the details of control are shown in property grid for editing.
        /// The EditControlAsync raises a notification that is handled by PropertyGrid.
        /// </summary>
        /// <returns></returns>
        [Test]
        public async Task ValidateThatPropertyGridDisplayControlDetailsToBeEditedWhenEditOptionIsSelected()
        {
            var controlExplorer = CreateControlExplorer();
            var applicationDescription = CreateApplicationDescription();           
            controlExplorer.SetActiveApplication(CreateApplicationDescriptionViewModel(applicationDescription));
            var controlToEdit = controlExplorer.Controls.First();
      
            await controlExplorer.EditControlAsync(controlToEdit);

            await eventAggregator.Received(1).PublishOnUIThreadAsync(Arg.Any<object>());
        }

        /// <summary>
        /// Validate that it is possible to clone an existing control 
        /// </summary>
        /// <returns></returns>
        [Test]
        public async Task ValidateThatExistingControlCanBeCloned()
        {
            var controlExplorer = CreateControlExplorer();
            var applicationDescription = CreateApplicationDescription();
            controlExplorer.SetActiveApplication(CreateApplicationDescriptionViewModel(applicationDescription));
            var controlToEdit = controlExplorer.Controls.First();
            var originalControlId = controlToEdit.ControlId;
            var originalVersion = controlToEdit.Version;

            await controlExplorer.CloneControl(controlToEdit);
            Assert.That(controlExplorer.Controls.Count, Is.EqualTo(2));

            var registration = controlRegistrationService.ReceivedCalls()
                .Single(call => call.GetMethodInfo().Name == nameof(IApplicationControlRegistrationService.RegisterAsync));
            var clonedDescription = (ControlDescription)registration.GetArguments()[2];
            Assert.That(clonedDescription.ControlId, Is.Not.EqualTo(originalControlId));
            Assert.That(clonedDescription.Version, Is.EqualTo(originalVersion));
            Assert.That(clonedDescription.ControlName, Is.Not.EqualTo(controlToEdit.ControlName));
            await controlRegistrationService.Received(1).RegisterAsync(Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<ControlDescription>(), Arg.Any<Stream>());
            applicationDataManager.Received(0).SaveApplicationToDisk(Arg.Any<ApplicationDescription>());
        }

        /// <summary>
        /// Validate that control explorer can receive the ScrapedControl collection and process them in to ControlDescription 
        /// and save them
        /// </summary>
        /// <returns></returns>
        [Test]
        public async Task ValidateThatControlExplorerCanProcessScrapedControls()
        {
            var controlExplorer = CreateControlExplorer();
            var applicationDescription = CreateApplicationDescription();
            controlExplorer.SetActiveApplication(CreateApplicationDescriptionViewModel(applicationDescription));

            using (var bitMap = Bitmap.FromFile("Resources\\Image.Png"))
            {
                using(var ms = new MemoryStream())
                {
                    bitMap.Save(ms, ImageFormat.Png);
                    ScrapedControl scrapedControl = new ScrapedControl()
                    {
                        ControlImage = ms.ToArray(),
                        ControlData = new MockControlIdentity()
                        {
                            ApplicationId = "application-id",
                            Name = "Captured parent",
                            ControlImage = "image.Png",
                            Next = new MockControlIdentity { Name = "Captured child" }
                        }
                    };
                    await controlExplorer.HandleAsync(new[] { scrapedControl }, CancellationToken.None);
                }               
            }

            var captureFailure = notificationManager.ReceivedCalls()
                .SelectMany(call => call.GetArguments())
                .OfType<System.Exception>()
                .FirstOrDefault();
            Assert.That(captureFailure, Is.Null, captureFailure?.ToString());
            Assert.That(controlExplorer.Controls.Count, Is.EqualTo(2));
            var registration = controlRegistrationService.ReceivedCalls()
                .Single(call => call.GetMethodInfo().Name == nameof(IApplicationControlRegistrationService.RegisterAsync));
            var registeredControl = (ControlDescription)registration.GetArguments()[2];
            Assert.That(registeredControl.Version, Is.EqualTo(new System.Version(1, 0)));
            Assert.That(registeredControl.ControlDetails.Name, Is.EqualTo("Captured parent"));
            Assert.That(registeredControl.ControlDetails.Next.Name, Is.EqualTo("Captured child"));
            Assert.That(registration.GetArguments()[3], Is.TypeOf<MemoryStream>());
            applicationDataManager.Received(0).SaveApplicationToDisk(Arg.Any<ApplicationDescription>());
        }

        [Test]
        public void CaptureBatchKeepsOriginalBuilderAndScreenAfterApplicationSelectionChanges()
        {
            var controlExplorer = CreateControlExplorer();
            var firstApplication = CreateBuilderApplicationViewModel(new FirstCaptureBuilderApplication
            {
                ApplicationName = "First application"
            });
            var secondApplication = CreateBuilderApplicationViewModel(new SecondCaptureBuilderApplication
            {
                ApplicationName = "Second application"
            });
            controlExplorer.SetActiveApplication(firstApplication);
            var originalScreen = firstApplication.ScreenCollection.SelectedScreen;
            var originalControlIds = originalScreen.AvailableControls.ToArray();
            var firstGeneratedControlNumber = originalControlIds.Length + 1;
            var registrationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishFirstRegistration = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var registeredControls = new System.Collections.Generic.List<ControlDescription>();
            controlRegistrationService.RegisterAsync(
                    firstApplication.ApplicationId,
                    originalScreen.ScreenId,
                    Arg.Any<ControlDescription>(),
                    Arg.Is<Stream>(stream => stream == null))
                .Returns(async call =>
                {
                    var control = call.ArgAt<ControlDescription>(2);
                    registeredControls.Add(control);
                    control.ApplicationId = firstApplication.ApplicationId;
                    control.ControlDetails.ApplicationId = firstApplication.ApplicationId;
                    if (registeredControls.Count == 1)
                    {
                        registrationStarted.SetResult();
                        await finishFirstRegistration.Task;
                    }

                    return new ApplicationControlRegistrationResult(firstApplication.ApplicationId, control.ControlId,
                        originalScreen.ScreenId, control.Version, SavedControl: control);
                });

            var captureBatch = new[]
            {
                new ScrapedControl { ControlData = "first" },
                new ScrapedControl { ControlData = "second" }
            };
            var capture = controlExplorer.HandleAsync(captureBatch, CancellationToken.None);

            registrationStarted.Task.GetAwaiter().GetResult();
            controlExplorer.SetActiveApplication(secondApplication);
            var secondApplicationSelection = controlExplorer.Controls.Select(control => control.ControlId).ToArray();
            finishFirstRegistration.SetResult();
            capture.GetAwaiter().GetResult();

            Assert.That(registeredControls.Select(control => control.ControlDetails.Name),
                Is.EqualTo(new[] { "First:first", "First:second" }));
            Assert.That(registeredControls.Select(control => control.ControlName),
                Is.EqualTo(new[] { firstGeneratedControlNumber.ToString(), (firstGeneratedControlNumber + 1).ToString() }));
            Assert.That(firstApplication.Screens.Single(screen => screen.ScreenId == originalScreen.ScreenId)
                .AvailableControls, Is.EquivalentTo(originalControlIds.Concat(registeredControls.Select(control => control.ControlId))));
            Assert.That(controlRegistrationService.ReceivedCalls().Count(call =>
                call.GetMethodInfo().Name == nameof(IApplicationControlRegistrationService.RegisterAsync)), Is.EqualTo(2));
            Assert.That(controlExplorer.ActiveApplication.ApplicationId, Is.EqualTo(secondApplication.ApplicationId));
            Assert.That(controlExplorer.Controls.Select(control => control.ControlId), Is.EqualTo(secondApplicationSelection));

            controlExplorer.SetActiveApplication(firstApplication);
            Assert.That(controlExplorer.Controls.Select(control => control.ControlId),
                Is.EquivalentTo(originalControlIds.Concat(registeredControls.Select(control => control.ControlId))));
        }

        /// <summary>
        /// Validate that control details can be saved
        /// </summary>
        /// <returns></returns>
        [Test]
        public async Task ValidateThatCanSaveControlDetails()
        {
            var controlExplorer = CreateControlExplorer();
            var applicationDescription = CreateApplicationDescription();
            controlExplorer.SetActiveApplication(CreateApplicationDescriptionViewModel(applicationDescription));
            var controlToEdit = controlExplorer.Controls.First();

            await controlExplorer.UpdateControlDetails(controlToEdit);
            Assert.That(controlExplorer.Controls.Count, Is.EqualTo(1));

            await applicationDataManager.Received(1).UpdateControlAsync(Arg.Any<ControlDescription>());
            await applicationDataManager.Received(0).UpdateApplicationAsync(Arg.Any<ApplicationDescription>());
            await applicationDataManager.Received(0).AddOrUpdateControlImageAsync(Arg.Any<ControlDescription>(), Arg.Any<Stream>());
        }

        [Test]
        public async Task RegisteringOnBackgroundScreenPreservesSelectionAndVisibleControls()
        {
            var controlExplorer = CreateControlExplorer();
            var applicationDescription = CreateApplicationDescription();
            var applicationViewModel = CreateApplicationDescriptionViewModel(applicationDescription);
            var homeScreen = applicationViewModel.ScreenCollection.SelectedScreen;
            var backgroundScreen = new ApplicationScreen("Settings");
            applicationViewModel.AddScreen(backgroundScreen);
            controlExplorer.SetActiveApplication(applicationViewModel);
            var newControl = new ControlDescription(new MockControlIdentity { Name = "Settings toggle" })
            {
                ControlName = "Settings toggle",
                Version = new System.Version(1, 0)
            };
            var newControlViewModel = new ControlDescriptionViewModel(newControl);

            await controlExplorer.AddControlDetails(applicationDescription.ApplicationId, backgroundScreen.ScreenId,
                newControlViewModel);

            Assert.That(applicationViewModel.ScreenCollection.SelectedScreen.ScreenId, Is.EqualTo(homeScreen.ScreenId));
            Assert.That(backgroundScreen.AvailableControls, Does.Contain(newControl.ControlId));
            Assert.That(controlExplorer.Controls.Any(control => control.ControlId == newControl.ControlId), Is.False);
            await controlRegistrationService.Received(1).RegisterAsync(
                Arg.Is<string>(id => id == applicationDescription.ApplicationId),
                Arg.Is<string>(id => id == backgroundScreen.ScreenId), newControl, null);
        }

        [Test]
        public async Task CreatingRevisionReplacesCachedVersionAndDoesNotRestoreTheOldVersionOnScreenSwitch()
        {
            var controlExplorer = CreateControlExplorer();
            var applicationViewModel = CreateApplicationDescriptionViewModel(CreateApplicationDescription());
            var secondScreen = new ApplicationScreen("Settings");
            applicationViewModel.AddScreen(secondScreen);
            applicationDataManager.GetControlsForScreen(applicationViewModel.Model, "Settings")
                .Returns(Array.Empty<ControlDescription>());
            controlExplorer.SetActiveApplication(applicationViewModel);
            var original = controlExplorer.Controls.Single();
            var originalVersion = original.Version;

            await controlExplorer.CreateRevision(original);

            var revised = controlExplorer.Controls.Single(item => item.ControlId == original.ControlId);
            Assert.That(controlExplorer.Controls.Count(item => item.ControlId == original.ControlId), Is.EqualTo(1));
            Assert.That(revised.Version, Is.EqualTo(new Version(originalVersion.Major + 1, 0)));
            Assert.That(applicationViewModel.ControlsCollection.Count(item => item.ControlId == original.ControlId), Is.EqualTo(1));

            applicationViewModel.ScreenCollection.SetActiveScreen("Settings");
            applicationViewModel.ScreenCollection.SetActiveScreen("Home");

            var reloadedRevision = controlExplorer.Controls.Single(item => item.ControlId == original.ControlId);
            Assert.That(reloadedRevision.Version, Is.EqualTo(revised.Version));
        }

        [Test]
        public void CompletingRegistrationAfterSwitchingApplicationsUpdatesOwnerCacheWithoutChangingCurrentView()
        {
            var controlExplorer = CreateControlExplorer();
            var firstApplication = CreateApplicationDescriptionViewModel(CreateApplicationDescription("application-a"));
            var secondApplication = CreateApplicationDescriptionViewModel(CreateApplicationDescription("application-b"));
            controlExplorer.SetActiveApplication(firstApplication);
            var firstScreen = firstApplication.ScreenCollection.SelectedScreen;
            var registeredControl = new ControlDescription(new MockControlIdentity { Name = "Captured while switching" })
            {
                ControlName = "Captured while switching",
                Version = new Version(1, 0)
            };
            var registeredViewModel = new ControlDescriptionViewModel(registeredControl);
            var registrationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowRegistrationToFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            controlRegistrationService.RegisterAsync(firstApplication.ApplicationId, firstScreen.ScreenId, registeredControl, null)
                .Returns(async _ =>
                {
                    registrationStarted.SetResult();
                    await allowRegistrationToFinish.Task;
                    return new ApplicationControlRegistrationResult(firstApplication.ApplicationId, registeredControl.ControlId,
                        firstScreen.ScreenId, registeredControl.Version, SavedControl: registeredControl);
                });

            var pendingRegistration = controlExplorer.AddControlDetails(firstApplication.ApplicationId, firstScreen.ScreenId,
                registeredViewModel);
            registrationStarted.Task.GetAwaiter().GetResult();
            controlExplorer.SetActiveApplication(secondApplication);
            var selectedApplicationId = controlExplorer.ActiveApplication.ApplicationId;
            var selectedControlIds = controlExplorer.Controls.Select(control => control.ControlId).ToArray();
            allowRegistrationToFinish.SetResult();
            pendingRegistration.GetAwaiter().GetResult();

            Assert.That(controlExplorer.ActiveApplication.ApplicationId, Is.EqualTo(selectedApplicationId));
            Assert.That(controlExplorer.Controls.Select(control => control.ControlId), Is.EqualTo(selectedControlIds));
            Assert.That(firstApplication.ControlsCollection.Any(control => control.ControlId == registeredControl.ControlId), Is.True);

            controlExplorer.SetActiveApplication(firstApplication);
            Assert.That(controlExplorer.Controls.Any(control => control.ControlId == registeredControl.ControlId), Is.True);
        }

        [Test]
        public async Task ConfirmedSaveWithoutReadableLocalControlWarnsAndLeavesExplorerProjectionUnchanged()
        {
            var controlExplorer = CreateControlExplorer();
            var applicationViewModel = CreateApplicationDescriptionViewModel(CreateApplicationDescription());
            controlExplorer.SetActiveApplication(applicationViewModel);
            var controlCount = controlExplorer.Controls.Count;
            var control = new ControlDescription(new MockControlIdentity { Name = "Remote control" })
            {
                ControlName = "Remote control",
                Version = new Version(1, 0)
            };
            var applicationId = applicationViewModel.ApplicationId;
            var screenId = applicationViewModel.ScreenCollection.SelectedScreen.ScreenId;
            var confirmedResult = new ApplicationControlRegistrationResult(applicationId,
                control.ControlId, screenId, control.Version, "ConfirmedSaved",
                "The repository confirmed the save, but local repair failed.");
            controlRegistrationService.RegisterAsync(applicationId, screenId, control, null)
                .Returns(Task.FromResult(confirmedResult));

            var result = await controlExplorer.AddControlDetails(applicationId,
                screenId, new ControlDescriptionViewModel(control));

            Assert.That(result.ControlId, Is.EqualTo(control.ControlId));
            Assert.That(result.Version, Is.EqualTo(new Version(1, 0)));
            Assert.That(result.PersistenceOutcome, Is.EqualTo("ConfirmedSaved"));
            Assert.That(controlExplorer.Controls.Count, Is.EqualTo(controlCount));
            Assert.That(controlExplorer.Controls.Any(item => item.ControlId == control.ControlId), Is.False);
            Assert.That(applicationViewModel.ControlsCollection.Any(item => item.ControlId == control.ControlId), Is.False);
            Assert.That(applicationViewModel.Screens.SelectMany(screen => screen.AvailableControls)
                .Any(controlId => controlId == control.ControlId), Is.False);
            var warning = notificationManager.ReceivedCalls().SelectMany(call => call.GetArguments())
                .OfType<NotificationContent>().Single();
            Assert.That(warning.Message, Does.Contain(control.ControlId));
            Assert.That(warning.Message, Does.Contain("1.0"));
            Assert.That(warning.Message, Does.Contain("local repair failed"));
        }

        private ControlExplorerViewModel CreateControlExplorer() => new(windowManager, notificationManager,
            eventAggregator, controlEditorFactory, applicationDataManager, controlRegistrationService, applicationDispatcher);

        ControlDescription CreateControl(string name)
        {
            var controlIdentity = new MockControlIdentity()
            {
                ApplicationId = "application-id",
                ControlImage = "image.Png",
            };
            var controlDescription = new ControlDescription(controlIdentity)
            {
                ControlName = name,
                GroupName = "Default",
                ControlImage = "Resources\\Image.Png",
                Version = new Version(1, 0)
            };
            return controlDescription;
        }

        ApplicationDescriptionViewModel CreateApplicationDescriptionViewModel(ApplicationDescription applicationDescription)
        {
            var viewModel = new ApplicationDescriptionViewModel(applicationDescription);
            viewModel.AddScreen(new ApplicationScreen("Home"));
            viewModel.ScreenCollection.SetActiveScreen("Home");
            return viewModel;
        }

        ApplicationDescriptionViewModel CreateBuilderApplicationViewModel(IApplication application)
        {
            var applicationDescription = new ApplicationDescription(application)
            {
                ApplicationName = application.ApplicationName,
                ApplicationDetails = application
            };
            return CreateApplicationDescriptionViewModel(applicationDescription);
        }

        ApplicationDescription CreateApplicationDescription(string applicationId = "application-id")
        {
            IApplication applicationDetails = Substitute.For<IApplication>();
            applicationDetails.ApplicationName.Returns("NotePad");
            applicationDetails.ApplicationId.Returns(applicationId);
            var applicationDescription = new ApplicationDescription(applicationDetails)
            {
                ApplicationName = "NotePad",
                ApplicationDetails = applicationDetails
            };           
            return applicationDescription;
        }        
    }

[Pixel.Automation.Core.Attributes.Builder(typeof(FirstCaptureBuilder))]
public sealed class FirstCaptureBuilderApplication : Pixel.Automation.Core.Application
{
}

[Pixel.Automation.Core.Attributes.Builder(typeof(SecondCaptureBuilder))]
public sealed class SecondCaptureBuilderApplication : Pixel.Automation.Core.Application
{
}

public sealed class FirstCaptureBuilder : IControlIdentityBuilder
{
    public IControlIdentity CreateFromData<T>(T controlData) =>
        new MockControlIdentity { Name = $"First:{controlData}" };
}

public sealed class SecondCaptureBuilder : IControlIdentityBuilder
{
    public IControlIdentity CreateFromData<T>(T controlData) =>
        new MockControlIdentity { Name = $"Second:{controlData}" };
}
}
