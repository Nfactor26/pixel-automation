using Caliburn.Micro;
using Notifications.Wpf.Core;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.AppExplorer.ViewModels.Contracts;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Editor.Core;
using Pixel.Automation.Editor.Notifications;
using Pixel.Persistence.Services.Client;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests
{

    [TestFixture]
    public class ApplicationExplorerViewModelFixture
    {
        private IEventAggregator eventAggregator;
        private IApplicationTypeRegistry applicationTypeRegistry;
        private IApplicationCreationService applicationCreationService;
        private IApplicationScreenCreationService screenCreationService;
        private IApplicationUpdateService applicationUpdateService;
        private IPlatformProvider platformProvider;
        private IApplicationDataManager applicationDataManager;
        private IApplicationWriteCoordinator writeCoordinator;
        private IApplicationAware childScreen;
        private IWindowManager windowManager;
        private INotificationManager notificationManager;

        [OneTimeSetUp]
        public void OneTimeSetup()
        {
            eventAggregator = Substitute.For<IEventAggregator>();
            applicationTypeRegistry = Substitute.For<IApplicationTypeRegistry>();
            applicationDataManager = Substitute.For<IApplicationDataManager>();
            writeCoordinator = new ApplicationWriteCoordinator();
            childScreen = Substitute.For<IApplicationAware>();
            windowManager = Substitute.For<IWindowManager>();
            notificationManager = Substitute.For<INotificationManager>();

            var application = CreateApplicationDescription();
            applicationDataManager.GetAllApplications().Returns(new[] { application });
            var typeKey = "MockApplication.Plugin:Pixel.Automation.AppExplorer.ViewModels.Tests.MockApplication";
            applicationTypeRegistry.Resolve(Arg.Any<string>()).Returns(call =>
                new ApplicationTypeInfo(call.Arg<string>(), typeof(MockApplication), "Mock Application", "Mock application description", new[] { "WINDOWS" }));
            applicationTypeRegistry.Applications.Returns(new[]
            {
                new ApplicationTypeInfo(typeKey, typeof(MockApplication), "Mock Application", "Mock application description", new[] { "WINDOWS" })
            });
            applicationCreationService = Substitute.For<IApplicationCreationService>();
            screenCreationService = Substitute.For<IApplicationScreenCreationService>();
            applicationUpdateService = Substitute.For<IApplicationUpdateService>();
            platformProvider = CreateImmediatePlatformProvider();
            applicationUpdateService.GetRevisionAsync(Arg.Any<string>()).Returns(Task.FromResult("revision"));
            var editModel = CreateCreationResult().Application;
            applicationUpdateService.GetDraftAsync(Arg.Any<string>()).Returns(Task.FromResult(new ApplicationUpdateDraft(editModel, "revision")));
            applicationUpdateService.SaveDraftAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ApplicationDescription>())
                .Returns(call => Task.FromResult(new ApplicationUpdateResult(call.Arg<string>(), "Created", "revision-2",
                    System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(), editModel)));
            applicationCreationService.CreateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<System.Text.Json.JsonElement?>())
                .Returns(_ => Task.FromResult(CreateCreationResult()));
            screenCreationService.CreateAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
            {
                var applicationId = call.ArgAt<string>(0);
                var screenName = call.ArgAt<string>(1);
                return Task.FromResult(new ApplicationScreenCreationResult(applicationId, "created-screen-id", screenName));
            });
            applicationUpdateService.ClearReceivedCalls();

            eventAggregator.HandlerExistsFor(Arg.Is<Type>(typeof(RepositoryApplicationOpenedEventArgs))).Returns(true);
        }

        [TearDown]
        public void TearDown()
        {
            platformProvider = CreateImmediatePlatformProvider();
            eventAggregator.ClearReceivedCalls();
            applicationDataManager.ClearReceivedCalls();
            applicationDataManager.GetAllApplications().Returns(new[] { CreateApplicationDescription() });
            applicationDataManager.AddApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(_ => Task.CompletedTask);
            applicationDataManager.GetApplicationForReconciliationAsync(Arg.Any<string>())
                .Returns(Task.FromResult<ApplicationDescription>(null));
            applicationTypeRegistry.ClearReceivedCalls();
            applicationCreationService.ClearReceivedCalls();
            screenCreationService.ClearReceivedCalls();
            applicationCreationService.CreateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<System.Text.Json.JsonElement?>())
                .Returns(_ => Task.FromResult(CreateCreationResult()));
            screenCreationService.CreateAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
                Task.FromResult(new ApplicationScreenCreationResult(call.ArgAt<string>(0), "created-screen-id", call.ArgAt<string>(1))));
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
        public async Task PropertyGridEditsUseDetachedDraftAndItsCapturedRevision()
        {
            var explorer = CreateViewModel();
            var selected = explorer.Applications.Single();
            explorer.SelectedApplication = selected;
            var draftApplication = CreateApplicationDescription();
            ((MockApplication)draftApplication.ApplicationDetails).ExecutablePath = "C:\\draft.exe";
            applicationUpdateService.GetDraftAsync(selected.ApplicationId).Returns(Task.FromResult(new ApplicationUpdateDraft(draftApplication, "captured-revision")));
            applicationUpdateService.SaveDraftAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ApplicationDescription>())
                .Returns(call => Task.FromResult(new ApplicationUpdateResult(selected.ApplicationId, "NotePad", "saved-revision",
                    System.Text.Json.JsonDocument.Parse("{\"ExecutablePath\":\"C:\\\\edited.exe\"}").RootElement.Clone(), selected.Model)));

            await explorer.EditApplicationAsync(selected);
            var saveRequest = eventAggregator.ReceivedCalls().Select(call => call.GetArguments().FirstOrDefault())
                .OfType<Pixel.Automation.Editor.Notifications.PropertyGridObjectEventArgs>().Last();
            Assert.That(saveRequest.ObjectToDisplay, Is.Not.SameAs(selected.ApplicationDetails));
            ((MockApplication)saveRequest.ObjectToDisplay).ExecutablePath = "C:\\edited.exe";
            await saveRequest.SaveCommand();

            await applicationUpdateService.Received(1).SaveDraftAsync(selected.ApplicationId, "captured-revision",
                Arg.Is<ApplicationDescription>(draft => ((MockApplication)draft.ApplicationDetails).ExecutablePath == "C:\\edited.exe"));
            Assert.That(explorer.SelectedApplication, Is.SameAs(selected));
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

        [Test]
        public async Task McpApplicationCreationWaitsForUiDispatchAndPreservesSelection()
        {
            var controlledProvider = new ControlledPlatformProvider();
            platformProvider = controlledProvider.PlatformProvider;
            var explorer = CreateViewModel();
            var selectedApplication = explorer.Applications.Single();
            explorer.SelectedApplication = selectedApplication;
            var newApplication = new MockApplication { ApplicationName = "Created through MCP" };
            var description = new ApplicationDescription(newApplication)
            {
                ApplicationType = typeof(MockApplication).Name,
                SupportedPlatforms = new[] { "WINDOWS" }
            };
            description.Screens.Add(new ApplicationScreen("Home"));
            controlledProvider.QueueOperations();

            var addApplication = explorer.AddCreatedApplicationAsync(description, selectApplication: false);

            Assert.That(addApplication.IsCompleted, Is.False,
                "The MCP callback must wait until the queued UI collection update completes.");
            Assert.That(explorer.Applications.Count, Is.EqualTo(1),
                "The application collection must remain unchanged until the UI callback runs.");
            await controlledProvider.OperationQueued;
            await controlledProvider.ExecutePendingAsync();
            await addApplication;

            Assert.That(explorer.Applications.Count, Is.EqualTo(2));
            Assert.That(explorer.Applications.Single(item => item.ApplicationId == description.ApplicationId), Is.Not.Null);
            Assert.That(explorer.SelectedApplication, Is.SameAs(selectedApplication));
        }

        [Test]
        public async Task RefreshingAnUpdatedApplicationPublishesNotificationAndKeepsSelection()
        {
            var explorer = CreateViewModel();
            var selectedApplication = explorer.Applications.Single();
            explorer.SelectedApplication = selectedApplication;
            var updatedDetails = new MockApplication { ApplicationId = selectedApplication.ApplicationId, ApplicationName = "Updated" };
            var savedApplication = new ApplicationDescription(updatedDetails)
            {
                ApplicationType = typeof(MockApplication).Name,
                SupportedPlatforms = new[] { "WINDOWS" }
            };
            savedApplication.Screens.Add(new ApplicationScreen("Home"));
            applicationDataManager.GetApplicationForReconciliationAsync(savedApplication.ApplicationId)
                .Returns(Task.FromResult<ApplicationDescription>(savedApplication));
            applicationUpdateService.GetRevisionAsync(savedApplication.ApplicationId).Returns(Task.FromResult("committed-revision"));
            eventAggregator.ClearReceivedCalls();

            await explorer.RefreshUpdatedApplicationAsync(savedApplication, "committed-revision");

            Assert.That(selectedApplication.ApplicationName, Is.EqualTo("Updated"));
            Assert.That(explorer.SelectedApplication, Is.SameAs(selectedApplication));
            var notification = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<ApplicationUpdatedEventArgs>().Single();
            Assert.That(notification.ApplicationId, Is.EqualTo(savedApplication.ApplicationId));
        }

        [Test]
        [Apartment(ApartmentState.STA)]
        public async Task BackgroundUpdateRefreshUsesSelectionPresentWhenDispatcherRuns()
        {
            var controlledProvider = new ControlledPlatformProvider();
            platformProvider = controlledProvider.PlatformProvider;
            var explorer = CreateViewModel();
            var updatedItem = explorer.Applications.Single();
            var otherApplication = new MockApplication { ApplicationName = "Other" };
            var otherDescription = new ApplicationDescription(otherApplication)
            {
                ApplicationType = typeof(MockApplication).Name,
                SupportedPlatforms = new[] { "WINDOWS" }
            };
            otherDescription.Screens.Add(new ApplicationScreen("Home"));
            await explorer.AddCreatedApplicationAsync(otherDescription, selectApplication: false);
            var otherItem = explorer.Applications.Single(item => item.ApplicationId == otherDescription.ApplicationId);
            explorer.SelectedApplication = updatedItem;
            controlledProvider.QueueOperations();

            var updatedDetails = new MockApplication
            {
                ApplicationId = updatedItem.ApplicationId,
                ApplicationName = "Updated from MCP"
            };
            var savedApplication = new ApplicationDescription(updatedDetails)
            {
                ApplicationType = typeof(MockApplication).Name,
                SupportedPlatforms = new[] { "WINDOWS" }
            };
            savedApplication.Screens.Add(new ApplicationScreen("Home"));
            applicationDataManager.GetApplicationForReconciliationAsync(savedApplication.ApplicationId)
                .Returns(Task.FromResult<ApplicationDescription>(savedApplication));
            eventAggregator.ClearReceivedCalls();

            var backgroundRefresh = Task.Run(() =>
                explorer.RefreshUpdatedApplicationAsync(savedApplication, "committed-revision"));
            await controlledProvider.OperationQueued;
            explorer.SelectedApplication = otherItem;
            await controlledProvider.ExecutePendingAsync();
            await backgroundRefresh;

            Assert.That(updatedItem.ApplicationName, Is.EqualTo("Updated from MCP"));
            Assert.That(explorer.SelectedApplication, Is.SameAs(otherItem));
            var notification = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<ApplicationUpdatedEventArgs>().Single();
            Assert.That(notification.ApplicationId, Is.EqualTo(updatedItem.ApplicationId));
        }

        [Test]
        public async Task UpdatingAnotherApplicationPreservesSelectedApplicationEditAndPendingInput()
        {
            var selectedDescription = CreateApplicationDescription();
            var otherDescription = CreateApplicationDescription("Other application", "other-application-id");
            ApplicationDescription[] committedApplications = { selectedDescription, otherDescription };
            applicationDataManager.GetAllApplications().Returns(_ => committedApplications);
            applicationDataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
                Task.FromResult(committedApplications.SingleOrDefault(candidate => candidate.ApplicationId == call.Arg<string>())));
            var explorer = CreateViewModel();
            var selectedItem = explorer.Applications.Single(item => item.ApplicationId == selectedDescription.ApplicationId);
            explorer.SelectedApplication = selectedItem;
            await explorer.ToggleRename(selectedItem);
            selectedItem.PendingApplicationName = "unsaved rename";

            await explorer.EditApplicationAsync(selectedItem);
            var editableGridRequest = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<Pixel.Automation.Editor.Notifications.PropertyGridObjectEventArgs>()
                .Single(request => !request.IsReadOnly);
            var activeGridObject = (MockApplication)editableGridRequest.ObjectToDisplay;
            activeGridObject.ExecutablePath = "C:\\unsaved-grid-input.exe";
            var propertyGridNotificationsBeforeOtherUpdate = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<Pixel.Automation.Editor.Notifications.PropertyGridObjectEventArgs>().Count();

            var staleCallbackPayload = CreateApplicationDescription("Callback snapshot", otherDescription.ApplicationId);
            var committedOtherApplication = CreateApplicationDescription("Committed other application", otherDescription.ApplicationId);
            ((MockApplication)committedOtherApplication.ApplicationDetails).ExecutablePath = "C:\\committed.exe";
            committedApplications = new[] { selectedDescription, committedOtherApplication };

            await explorer.RefreshUpdatedApplicationAsync(staleCallbackPayload, "other-revision");

            Assert.That(explorer.SelectedApplication, Is.SameAs(selectedItem));
            Assert.That(explorer.CanEdit, Is.True);
            Assert.That(selectedItem.PendingApplicationName, Is.EqualTo("unsaved rename"));
            Assert.That(editableGridRequest.ObjectToDisplay, Is.SameAs(activeGridObject));
            Assert.That(activeGridObject.ExecutablePath, Is.EqualTo("C:\\unsaved-grid-input.exe"));
            var propertyGridNotificationsAfterOtherUpdate = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<Pixel.Automation.Editor.Notifications.PropertyGridObjectEventArgs>().Count();
            Assert.That(propertyGridNotificationsAfterOtherUpdate, Is.EqualTo(propertyGridNotificationsBeforeOtherUpdate));
        }

        [Test]
        public async Task ReverseOrderedCallbacksKeepTheNewestCommittedApplicationSnapshot()
        {
            var initialApplication = CreateApplicationDescription("Initial", "ordered-application-id");
            ApplicationDescription[] committedApplications = { initialApplication };
            applicationDataManager.GetAllApplications().Returns(_ => committedApplications);
            applicationDataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
                Task.FromResult(committedApplications.SingleOrDefault(candidate => candidate.ApplicationId == call.Arg<string>())));
            var explorer = CreateViewModel();

            var olderCallbackPayload = CreateApplicationDescription("Older callback", initialApplication.ApplicationId);
            ((MockApplication)olderCallbackPayload.ApplicationDetails).ExecutablePath = "C:\\older.exe";
            var newestCommittedApplication = CreateApplicationDescription("Newest committed", initialApplication.ApplicationId);
            ((MockApplication)newestCommittedApplication.ApplicationDetails).ExecutablePath = "C:\\newest.exe";
            committedApplications = new[] { newestCommittedApplication };

            await explorer.RefreshUpdatedApplicationAsync(newestCommittedApplication, "opaque-newer-revision");
            await explorer.RefreshUpdatedApplicationAsync(olderCallbackPayload, "opaque-older-revision");

            var visibleApplication = explorer.Applications.Single();
            Assert.That(visibleApplication.ApplicationName, Is.EqualTo("Newest committed"));
            Assert.That(((MockApplication)visibleApplication.ApplicationDetails).ExecutablePath, Is.EqualTo("C:\\newest.exe"));
            var notifications = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<ApplicationUpdatedEventArgs>().ToArray();
            Assert.That(notifications.Select(notification => notification.ApplicationId),
                Is.EqualTo(new[] { initialApplication.ApplicationId, initialApplication.ApplicationId }));
        }

        [Test]
        [Apartment(ApartmentState.STA)]
        public async Task RefreshWaitsForSameApplicationWriteAndAppliesCommittedState()
        {
            var controlledProvider = new ControlledPlatformProvider();
            platformProvider = controlledProvider.PlatformProvider;
            var initialApplication = CreateApplicationDescription("Initial");
            var explorer = CreateViewModel();
            controlledProvider.QueueOperations();
            var staleCallbackPayload = CreateApplicationDescription("Stale callback", initialApplication.ApplicationId);
            var committedApplication = CreateApplicationDescription("Committed while refreshing", initialApplication.ApplicationId);
            ((MockApplication)committedApplication.ApplicationDetails).ExecutablePath = "C:\\committed-during-refresh.exe";
            applicationDataManager.GetApplicationForReconciliationAsync(initialApplication.ApplicationId)
                .Returns(_ => Task.FromResult<ApplicationDescription>(committedApplication));

            var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowWriteToCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var heldWrite = writeCoordinator.ExecuteAsync(initialApplication.ApplicationId, async () =>
            {
                writeStarted.SetResult();
                await allowWriteToCommit.Task;
            });
            await writeStarted.Task;

            var refresh = explorer.RefreshUpdatedApplicationAsync(staleCallbackPayload, "committed-revision");
            Assert.That(refresh.IsCompleted, Is.False, "Refresh must wait for the same-application write to finish.");

            allowWriteToCommit.SetResult();
            await heldWrite;
            await controlledProvider.OperationQueued;
            await controlledProvider.ExecutePendingAsync();
            await refresh;

            var visibleApplication = explorer.Applications.Single();
            Assert.That(visibleApplication.ApplicationName, Is.EqualTo("Committed while refreshing"));
            Assert.That(((MockApplication)visibleApplication.ApplicationDetails).ExecutablePath,
                Is.EqualTo("C:\\committed-during-refresh.exe"));
            applicationDataManager.Received(1).GetAllApplications();
            await applicationDataManager.Received(1).GetApplicationForReconciliationAsync(initialApplication.ApplicationId);
        }

        [Test]
        [Apartment(ApartmentState.STA)]
        public async Task RefreshReadsRepositoryOffUiThreadAndAppliesModelOnUiThread()
        {
            var uiThreadId = Environment.CurrentManagedThreadId;
            var inventoryPath = Path.Combine(Path.GetTempPath(), "pixel-refresh-thread-" + Guid.NewGuid().ToString("N"));
            var settings = new ApplicationSettings
            {
                ApplicationDirectory = Path.Combine(inventoryPath, "Applications"),
                AutomationDirectory = Path.Combine(inventoryPath, "Automations"),
                IsOfflineMode = true
            };
            var serializer = new ThreadTrackingSerializer();
            var typeProvider = Substitute.For<ITypeProvider>();
            typeProvider.GetKnownTypes().Returns(new List<Type> { typeof(MockApplication) });
            var coordinator = new ApplicationWriteCoordinator();
            var realDataManager = new ApplicationDataManager(serializer, typeProvider,
                Substitute.For<IApplicationRepositoryClient>(), Substitute.For<IControlRepositoryClient>(), settings,
                new ApplicationFileSystem(settings), coordinator);
            var savedApplication = CreateApplicationDescription("Committed from disk");
            ((MockApplication)savedApplication.ApplicationDetails).ExecutablePath = "C:\\committed-from-disk.exe";
            realDataManager.SaveApplicationToDisk(savedApplication);

            var originalDataManager = applicationDataManager;
            var originalCoordinator = writeCoordinator;
            var controlledProvider = new ControlledPlatformProvider();
            applicationDataManager = realDataManager;
            writeCoordinator = coordinator;
            platformProvider = controlledProvider.PlatformProvider;
            controlledProvider.QueueOperations();
            try
            {
                var explorer = CreateViewModel();
                var staleCallbackPayload = CreateApplicationDescription("Callback payload");
                var refresh = explorer.RefreshUpdatedApplicationAsync(staleCallbackPayload, "saved-revision");

                await controlledProvider.OperationQueued;
                Assert.That(serializer.DeserializeThreadIds.Last(), Is.Not.EqualTo(uiThreadId),
                    "The targeted application file must be deserialized away from the UI thread.");
                await controlledProvider.ExecutePendingAsync();
                await refresh;

                Assert.That(controlledProvider.OperationThreadId, Is.EqualTo(uiThreadId),
                    "The explorer model operation must run on the UI thread.");
                var visibleApplication = explorer.Applications.Single();
                Assert.That(visibleApplication.ApplicationName, Is.EqualTo("Committed from disk"));
                Assert.That(((MockApplication)visibleApplication.ApplicationDetails).ExecutablePath,
                    Is.EqualTo("C:\\committed-from-disk.exe"));
            }
            finally
            {
                applicationDataManager = originalDataManager;
                writeCoordinator = originalCoordinator;
                if (Directory.Exists(inventoryPath))
                    Directory.Delete(inventoryPath, recursive: true);
            }
        }

        [Test]
        public void ScreenDialogUsesTheSharedNameAndDuplicateRules()
        {
            var application = CreateApplicationDescription();
            application.Screens.Add(new ApplicationScreen("Home"));
            var screenDialog = new ApplicationScreenViewModel(new ApplicationDescriptionViewModel(application));

            screenDialog.ScreenName = "Home";
            Assert.That(screenDialog.CanCreateScreen, Is.False);
            screenDialog.ScreenName = "ab";
            Assert.That(screenDialog.CanCreateScreen, Is.False);
            screenDialog.ScreenName = "Checkout";
            Assert.That(screenDialog.CanCreateScreen, Is.True);
        }

        [Test]
        public void RenameScreenDialogUsesFullStringRuleAndExcludesItsOwnScreen()
        {
            var application = CreateApplicationDescription();
            var home = new ApplicationScreen("Home");
            application.Screens.Add(home);
            application.Screens.Add(new ApplicationScreen("Checkout"));
            var renameDialog = new RenameScreenViewModel(new ApplicationDescriptionViewModel(application), home);

            renameDialog.NewScreenName = "Home\n";
            Assert.That(renameDialog.CanRenameScreen, Is.False);
            renameDialog.NewScreenName = "CHECKOUT";
            Assert.That(renameDialog.CanRenameScreen, Is.False);
            renameDialog.NewScreenName = "HOME";
            Assert.That(renameDialog.CanRenameScreen, Is.True);
        }

        [Test]
        public async Task DesignerScreenDialogUsesSharedCreationServiceAndSelectsCreatedScreen()
        {
            var savedApplication = CreateApplicationDescription();
            var homeScreen = new ApplicationScreen("Home");
            var createdScreen = new ApplicationScreen("Checkout") { ScreenId = "created-checkout-id" };
            savedApplication.Screens.Add(homeScreen);
            savedApplication.Screens.Add(createdScreen);
            applicationDataManager.GetAllApplications().Returns(new[] { CreateApplicationDescription() });
            applicationDataManager.GetApplicationForReconciliationAsync(savedApplication.ApplicationId)
                .Returns(Task.FromResult<ApplicationDescription>(savedApplication));
            screenCreationService.CreateAsync(savedApplication.ApplicationId, "Checkout")
                .Returns(Task.FromResult(new ApplicationScreenCreationResult(savedApplication.ApplicationId,
                    createdScreen.ScreenId, createdScreen.ScreenName)));
            windowManager.ShowDialogAsync(Arg.Any<ApplicationScreenViewModel>()).Returns(call =>
            {
                call.Arg<ApplicationScreenViewModel>().ScreenName = "Checkout";
                return Task.FromResult<bool?>(true);
            });
            var explorer = CreateViewModel();
            var applicationViewModel = explorer.Applications.Single();

            await explorer.CreateScreen(applicationViewModel);

            await screenCreationService.Received(1).CreateAsync(savedApplication.ApplicationId, "Checkout");
            Assert.That(applicationViewModel.ScreenCollection.SelectedScreen.ScreenId, Is.EqualTo(createdScreen.ScreenId));
        }

        [Test]
        public async Task RefreshingScreenOnUnselectedApplicationPreservesSelectionScreenAndEdit()
        {
            var selectedDescription = CreateApplicationDescription("Selected", "selected-app");
            selectedDescription.Screens.Add(new ApplicationScreen("Home"));
            selectedDescription.Screens.Add(new ApplicationScreen("Details"));
            var targetDescription = CreateApplicationDescription("Target", "target-app");
            targetDescription.Screens.Add(new ApplicationScreen("Home"));
            ApplicationDescription[] committedApplications = { selectedDescription, targetDescription };
            applicationDataManager.GetAllApplications().Returns(_ => committedApplications);
            applicationDataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
                Task.FromResult(committedApplications.SingleOrDefault(candidate => candidate.ApplicationId == call.Arg<string>())));
            var explorer = CreateViewModel();
            var selectedItem = explorer.Applications.Single(item => item.ApplicationId == selectedDescription.ApplicationId);
            var targetItem = explorer.Applications.Single(item => item.ApplicationId == targetDescription.ApplicationId);
            selectedItem.ScreenCollection.SetActiveScreen("Details");
            var selectedScreenId = selectedItem.ScreenCollection.SelectedScreen.ScreenId;
            var targetScreenId = targetItem.ScreenCollection.SelectedScreen.ScreenId;
            explorer.SelectedApplication = selectedItem;
            await explorer.ToggleRename(selectedItem);
            selectedItem.PendingApplicationName = "pending rename";
            await explorer.EditApplicationAsync(selectedItem);
            var propertyGridRequest = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<Pixel.Automation.Editor.Notifications.PropertyGridObjectEventArgs>()
                .Single(request => !request.IsReadOnly);
            var propertyGridObject = (MockApplication)propertyGridRequest.ObjectToDisplay;
            propertyGridObject.ExecutablePath = "C:\\pending-edit.exe";
            var notificationsBefore = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<Pixel.Automation.Editor.Notifications.PropertyGridObjectEventArgs>().Count();

            var committedTarget = CreateApplicationDescription("Target", targetDescription.ApplicationId);
            committedTarget.Screens.AddRange(targetDescription.Screens);
            var addedScreen = new ApplicationScreen("Checkout");
            committedTarget.Screens.Add(addedScreen);
            committedApplications = new[] { selectedDescription, committedTarget };

            await explorer.RefreshAddedScreenAsync(targetDescription.ApplicationId, addedScreen.ScreenId);

            Assert.That(explorer.SelectedApplication, Is.SameAs(selectedItem));
            Assert.That(selectedItem.ScreenCollection.SelectedScreen.ScreenId, Is.EqualTo(selectedScreenId));
            Assert.That(targetItem.ScreenCollection.SelectedScreen.ScreenId, Is.EqualTo(targetScreenId));
            Assert.That(targetItem.ScreenCollection.Screens.Select(screen => screen.ScreenName), Does.Contain("Checkout"));
            Assert.That(explorer.CanEdit, Is.True);
            Assert.That(selectedItem.PendingApplicationName, Is.EqualTo("pending rename"));
            Assert.That(propertyGridRequest.ObjectToDisplay, Is.SameAs(propertyGridObject));
            Assert.That(propertyGridObject.ExecutablePath, Is.EqualTo("C:\\pending-edit.exe"));
            Assert.That(eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<Pixel.Automation.Editor.Notifications.PropertyGridObjectEventArgs>().Count(), Is.EqualTo(notificationsBefore));
        }

        [Test]
        public async Task RefreshingControlOnDifferentScreenPreservesActiveEditAndSelection()
        {
            var application = CreateApplicationDescription("Selected", "edited-control-app");
            var homeScreen = new ApplicationScreen("Home");
            var targetScreen = new ApplicationScreen("Details");
            application.Screens.Add(homeScreen);
            application.Screens.Add(targetScreen);
            ApplicationDescription[] committedApplications = { application };
            applicationDataManager.GetAllApplications().Returns(_ => committedApplications);
            applicationDataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
                Task.FromResult(committedApplications.SingleOrDefault(candidate => candidate.ApplicationId == call.Arg<string>())));
            var savedControl = new ControlDescription(new MockControlIdentity { Name = "Submit" })
            {
                ApplicationId = application.ApplicationId,
                ControlId = "registered-submit",
                ControlName = "Submit",
                Version = new Version(1, 0)
            };
            applicationDataManager.GetAllVersionsOfControl(application.ApplicationId, savedControl.ControlId)
                .Returns(new[] { savedControl });

            var explorer = CreateViewModel();
            var applicationItem = explorer.Applications.Single(item => item.ApplicationId == application.ApplicationId);
            applicationItem.ScreenCollection.SetActiveScreen(homeScreen.ScreenName);
            explorer.SelectedApplication = applicationItem;
            await explorer.ToggleRename(applicationItem);
            applicationItem.PendingApplicationName = "pending rename";
            await explorer.EditApplicationAsync(applicationItem);
            var propertyGridRequest = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<PropertyGridObjectEventArgs>().Single(request => !request.IsReadOnly);
            var propertyGridObject = (MockApplication)propertyGridRequest.ObjectToDisplay;
            propertyGridObject.ExecutablePath = "C:\\pending-edit.exe";
            var notificationsBefore = eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<PropertyGridObjectEventArgs>().Count();
            var committedApplication = CreateApplicationDescription("Selected", application.ApplicationId);
            committedApplication.Screens.Add(new ApplicationScreen("Home") { ScreenId = homeScreen.ScreenId });
            var committedTargetScreen = new ApplicationScreen("Details") { ScreenId = targetScreen.ScreenId };
            committedTargetScreen.AvailableControls.Add(savedControl.ControlId);
            committedApplication.Screens.Add(committedTargetScreen);
            committedApplications = new[] { committedApplication };

            var refreshed = await explorer.RefreshAddedControlAsync(application.ApplicationId, targetScreen.ScreenId,
                savedControl.ControlId, savedControl.Version);

            Assert.That(refreshed, Is.True);
            Assert.That(explorer.SelectedApplication, Is.SameAs(applicationItem));
            Assert.That(applicationItem.ScreenCollection.SelectedScreen.ScreenId, Is.EqualTo(homeScreen.ScreenId));
            Assert.That(applicationItem["Details"].AvailableControls, Does.Contain(savedControl.ControlId));
            Assert.That(applicationItem.ControlsCollection.Select(control => control.ControlId), Does.Contain(savedControl.ControlId));
            Assert.That(explorer.CanEdit, Is.True);
            Assert.That(applicationItem.PendingApplicationName, Is.EqualTo("pending rename"));
            Assert.That(propertyGridRequest.ObjectToDisplay, Is.SameAs(propertyGridObject));
            Assert.That(propertyGridObject.ExecutablePath, Is.EqualTo("C:\\pending-edit.exe"));
            Assert.That(eventAggregator.ReceivedCalls()
                .Select(call => call.GetArguments().FirstOrDefault())
                .OfType<PropertyGridObjectEventArgs>().Count(), Is.EqualTo(notificationsBefore));
        }

        [Test]
        public async Task MissingScreenIdInCommittedSnapshotDoesNotReplaceExplorerModel()
        {
            var displayedApplication = CreateApplicationDescription("Displayed", "screen-refresh-app");
            displayedApplication.Screens.Add(new ApplicationScreen("Home"));
            var committedApplication = CreateApplicationDescription("Committed but missing screen", "screen-refresh-app");
            committedApplication.Screens.Add(new ApplicationScreen("Home"));
            applicationDataManager.GetAllApplications().Returns(new[] { displayedApplication });
            applicationDataManager.GetApplicationForReconciliationAsync(displayedApplication.ApplicationId)
                .Returns(Task.FromResult<ApplicationDescription>(committedApplication));
            var explorer = CreateViewModel();
            var applicationViewModel = explorer.Applications.Single();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await explorer.RefreshAddedScreenAsync(displayedApplication.ApplicationId, "confirmed-screen-id"));

            Assert.That(exception!.Message, Does.Contain("confirmed-screen-id"));
            Assert.That(applicationViewModel.ApplicationName, Is.EqualTo("Displayed"));
            Assert.That(applicationViewModel.ScreenCollection.Screens.Select(screen => screen.ScreenName),
                Is.EqualTo(new[] { "Home" }));
        }

        /// <summary>
        /// Double clicking the name of an application on view toggles the CanEdit state so that there is an editable text box visible to rename the application
        /// </summary>
        [Test]
        public async Task ValidateThatCanToggleRename()
        {
            var applicationExplorerViewModel = CreateViewModel();
            var applicationDescription = applicationExplorerViewModel.Applications.First();

            applicationExplorerViewModel.SelectedApplication = applicationDescription;
            await applicationExplorerViewModel.ToggleRename(applicationDescription);

            Assert.That(applicationExplorerViewModel.CanEdit);
        }
       

        ApplicationDescription CreateApplicationDescription(string name = "NotePad", string applicationId = "application-id")
        {
            IApplication applicationDetails = new MockApplication { ApplicationName = name, ApplicationId = applicationId };
            return new ApplicationDescription(applicationDetails)
            {
                ApplicationName = name,
                ApplicationDetails = applicationDetails
            };
        }

        ApplicationExplorerViewModel CreateViewModel()
        {
            return new ApplicationExplorerViewModel(eventAggregator, applicationDataManager, applicationTypeRegistry, applicationCreationService,
                screenCreationService, applicationUpdateService, platformProvider, writeCoordinator, new[] { childScreen }, windowManager, notificationManager);
        }

        private static IPlatformProvider CreateImmediatePlatformProvider()
        {
            var provider = Substitute.For<IPlatformProvider>();
            provider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
            return provider;
        }

        private sealed class ControlledPlatformProvider
        {
            private readonly TaskCompletionSource<bool> operationQueued = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource<bool> operationCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private Func<Task> pendingOperation;
            private bool queueOperations;
            public int OperationThreadId { get; private set; }
            public IPlatformProvider PlatformProvider { get; } = Substitute.For<IPlatformProvider>();

            public ControlledPlatformProvider()
            {
                PlatformProvider.OnUIThreadAsync(Arg.Any<Func<Task>>()).Returns(call =>
                {
                    var operation = call.Arg<Func<Task>>();
                    if (!queueOperations)
                        return operation();

                    pendingOperation = operation;
                    operationQueued.TrySetResult(true);
                    return operationCompleted.Task;
                });
            }

            public Task OperationQueued => operationQueued.Task;

            public void QueueOperations() => queueOperations = true;

            public async Task ExecutePendingAsync()
            {
                OperationThreadId = Environment.CurrentManagedThreadId;
                await pendingOperation();
                operationCompleted.TrySetResult(true);
            }
        }

        private sealed class ThreadTrackingSerializer : ISerializer
        {
            private readonly Pixel.Automation.RunTime.Serialization.JsonSerializer inner = new();
            public ConcurrentQueue<int> DeserializeThreadIds { get; } = new();

            public void Serialize<T>(string path, T model, List<Type> knownTypes = null) => inner.Serialize(path, model, knownTypes);
            public string Serialize<T>(T model, List<Type> knownTypes = null) => inner.Serialize(model, knownTypes);

            public T Deserialize<T>(string path, List<Type> knownTypes = null) where T : new()
            {
                DeserializeThreadIds.Enqueue(Environment.CurrentManagedThreadId);
                return inner.Deserialize<T>(path, knownTypes);
            }

            public T DeserializeContent<T>(string content, List<Type> knownTypes = null) where T : new() =>
                inner.DeserializeContent<T>(content, knownTypes);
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
