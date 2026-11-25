#nullable enable
using NSubstitute;
using Ninject;
using Ninject.Modules;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Attributes;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Persistence.Services.Client;
using Pixel.Automation.Test.Runner.Modules;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Client.Tests;

[DataContract]
[ControlIdentityType(typeof(ReconciliationControlIdentity))]
public sealed class ReconciliationApplication : Application
{
    [DataMember(Order = 10)]
    public string ExecutablePath { get; set; } = string.Empty;
}

[TestFixture]
public sealed class ApplicationDataManagerReconciliationFixture
{
    private string inventoryRoot = null!;

    [SetUp]
    public void SetUp() => inventoryRoot = Path.Combine(Path.GetTempPath(), "pixel-reconcile-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(inventoryRoot)) Directory.Delete(inventoryRoot, recursive: true);
    }

    [Test]
    public async Task EmptyDirectoryFromFailedSaveFallsBackToRemoteAndRepairsLocalCopy()
    {
        var setup = CreateManager(offline: false);
        var remote = CreateApplication("recover-empty");
        setup.Repository.GetApplication(remote.ApplicationId).Returns(Task.FromResult(remote));
        Directory.CreateDirectory(Path.Combine(setup.Settings.ApplicationDirectory, remote.ApplicationId));

        var result = await setup.Manager.GetApplicationForReconciliationAsync(remote.ApplicationId);

        Assert.That(result!.ApplicationId, Is.EqualTo(remote.ApplicationId));
        Assert.That(File.Exists(ApplicationPath(setup.Settings, remote.ApplicationId)), Is.True);
        await setup.Repository.Received(1).GetApplication(remote.ApplicationId);
    }

    [Test]
    public async Task DamagedRequestedFileFallsBackToRemote()
    {
        var setup = CreateManager(offline: false);
        var remote = CreateApplication("recover-damaged");
        setup.Repository.GetApplication(remote.ApplicationId).Returns(Task.FromResult(remote));
        WriteApplicationFile(setup.Settings, remote.ApplicationId, "{broken json");

        var result = await setup.Manager.GetApplicationForReconciliationAsync(remote.ApplicationId);

        Assert.That(result!.ApplicationId, Is.EqualTo(remote.ApplicationId));
        Assert.That(new JsonSerializer().Deserialize<ApplicationDescription>(ApplicationPath(setup.Settings, remote.ApplicationId),
            new List<Type> { typeof(ReconciliationApplication) }).ApplicationId, Is.EqualTo(remote.ApplicationId));
    }

    [Test]
    public async Task UnrelatedDamagedApplicationDoesNotBlockRemoteReconciliation()
    {
        var setup = CreateManager(offline: false);
        var remote = CreateApplication("requested-app");
        setup.Repository.GetApplication(remote.ApplicationId).Returns(Task.FromResult(remote));
        WriteApplicationFile(setup.Settings, "unrelated-damaged", string.Empty);

        var result = await setup.Manager.GetApplicationForReconciliationAsync(remote.ApplicationId);

        Assert.That(result!.ApplicationId, Is.EqualTo(remote.ApplicationId));
        await setup.Repository.Received(1).GetApplication(remote.ApplicationId);
    }

    [Test]
    public async Task RemoteCreateBeforeLocalWriteFailureCanBeReconciledWithOriginalId()
    {
        var serializer = new ToggleWriteSerializer();
        var setup = CreateManager(offline: false, serializer);
        var remoteApplications = new Dictionary<string, ApplicationDescription>();
        setup.Repository.AddApplication(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            var application = call.Arg<ApplicationDescription>();
            remoteApplications.Add(application.ApplicationId, application);
            return Task.CompletedTask;
        });
        setup.Repository.GetApplication(Arg.Any<string>()).Returns(call =>
        {
            remoteApplications.TryGetValue(call.Arg<string>(), out var application);
            return Task.FromResult(application!);
        });
        var applicationToSave = CreateApplication("remote-first");
        serializer.FailWrites = true;
        Assert.Throws<IOException>(() => setup.Manager.AddApplicationAsync(applicationToSave).GetAwaiter().GetResult());
        serializer.FailWrites = false;

        var result = await setup.Manager.GetApplicationForReconciliationAsync(applicationToSave.ApplicationId);

        Assert.That(result!.ApplicationId, Is.EqualTo(applicationToSave.ApplicationId));
        Assert.That(File.Exists(ApplicationPath(setup.Settings, applicationToSave.ApplicationId)), Is.True);
        await setup.Repository.Received(1).AddApplication(applicationToSave);
        await setup.Repository.Received(1).GetApplication(applicationToSave.ApplicationId);
    }

    [Test]
    public async Task RemoteLookupFailureIsReported()
    {
        var setup = CreateManager(offline: false);
        WriteApplicationFile(setup.Settings, "lookup-fails", "not-json");
        setup.Repository.GetApplication("lookup-fails").Returns<Task<ApplicationDescription>>(_ =>
            Task.FromException<ApplicationDescription>(new IOException("Remote unavailable.")));

        var exception = await Assert.ThrowsAsync<IOException>(async () =>
            await setup.Manager.GetApplicationForReconciliationAsync("lookup-fails"));

        Assert.That(exception!.Message, Is.EqualTo("Remote unavailable."));
    }

    [Test]
    public async Task OfflineReconciliationUsesOnlyTheRequestedFile()
    {
        var setup = CreateManager(offline: true);
        WriteApplicationFile(setup.Settings, "unrelated-damaged", "not-json");
        var missing = await setup.Manager.GetApplicationForReconciliationAsync("not-present");
        Assert.That(missing, Is.Null);
        await setup.Repository.DidNotReceive().GetApplication(Arg.Any<string>());

        WriteApplicationFile(setup.Settings, "offline-damaged", string.Empty);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await setup.Manager.GetApplicationForReconciliationAsync("offline-damaged"));
        await setup.Repository.DidNotReceive().GetApplication(Arg.Any<string>());
    }

    [Test]
    public async Task MismatchedLocalIdFallsBackToRemoteAndRepairsTheRequestedFile()
    {
        var setup = CreateManager(offline: false);
        var requested = CreateApplication("requested");
        requested.ApplicationDetails.ApplicationId = "requested-id";
        var mismatchedLocal = CreateApplication("wrong local record");
        mismatchedLocal.ApplicationDetails.ApplicationId = "wrong-local-id";
        setup.Repository.GetApplication("requested-id").Returns(Task.FromResult(requested));
        WriteApplicationFile(setup.Settings, "requested-id", new JsonSerializer().Serialize(mismatchedLocal,
            new List<Type> { typeof(ReconciliationApplication) }));

        var result = await setup.Manager.GetApplicationForReconciliationAsync("requested-id");

        Assert.That(result!.ApplicationId, Is.EqualTo("requested-id"));
        var repairedFile = new JsonSerializer().Deserialize<ApplicationDescription>(ApplicationPath(setup.Settings, "requested-id"),
            new List<Type> { typeof(ReconciliationApplication) });
        Assert.That(repairedFile.ApplicationId, Is.EqualTo("requested-id"));
        Assert.That(repairedFile.ApplicationName, Is.EqualTo("requested"));
        await setup.Repository.Received(1).GetApplication("requested-id");
        await setup.Repository.DidNotReceive().AddApplication(Arg.Any<ApplicationDescription>());
    }

    [Test]
    public async Task MismatchedLocalIdFailsExplicitlyWhenOffline()
    {
        var setup = CreateManager(offline: true);
        var mismatchedLocal = CreateApplication("wrong local record");
        mismatchedLocal.ApplicationDetails.ApplicationId = "wrong-local-id";
        WriteApplicationFile(setup.Settings, "requested-id", new JsonSerializer().Serialize(mismatchedLocal,
            new List<Type> { typeof(ReconciliationApplication) }));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await setup.Manager.GetApplicationForReconciliationAsync("requested-id"));

        Assert.That(exception!.Message, Does.Contain("could not be reconciled while offline"));
        await setup.Repository.DidNotReceive().GetApplication(Arg.Any<string>());
        await setup.Repository.DidNotReceive().AddApplication(Arg.Any<ApplicationDescription>());
    }

    [Test]
    public async Task MismatchedRemoteIdIsRejected()
    {
        var setup = CreateManager(offline: false);
        var mismatchedRemote = CreateApplication("wrong remote record");
        mismatchedRemote.ApplicationDetails.ApplicationId = "wrong-remote-id";
        setup.Repository.GetApplication("requested-id").Returns(Task.FromResult(mismatchedRemote));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await setup.Manager.GetApplicationForReconciliationAsync("requested-id"));

        Assert.That(exception!.Message, Does.Contain("returned application 'wrong-remote-id'"));
        Assert.That(File.Exists(ApplicationPath(setup.Settings, "requested-id")), Is.False);
        await setup.Repository.DidNotReceive().AddApplication(Arg.Any<ApplicationDescription>());
    }

    [Test]
    public async Task ListingSkipsAnApplicationDirectoryLeftByAFailedSave()
    {
        var serializer = new ToggleWriteSerializer();
        var setup = CreateManager(offline: true, serializer);
        var healthyApplication = CreateApplication("healthy");
        await setup.Manager.AddApplicationAsync(healthyApplication);

        var failedApplication = CreateApplication("save failed");
        serializer.FailWrites = true;
        await Assert.ThrowsAsync<IOException>(async () => await setup.Manager.AddApplicationAsync(failedApplication));
        serializer.FailWrites = false;

        var applications = setup.Manager.GetAllApplications().ToArray();

        Assert.That(applications.Select(application => application.ApplicationId), Is.EqualTo(new[] { healthyApplication.ApplicationId }));
        Assert.That(Directory.Exists(Path.Combine(setup.Settings.ApplicationDirectory, failedApplication.ApplicationId)), Is.True);
        Assert.That(File.Exists(ApplicationPath(setup.Settings, failedApplication.ApplicationId)), Is.False);
    }

    [Test]
    public async Task FailedApplicationReplacementPreservesThePreviousDocument()
    {
        using var serializer = new PartialWriteSerializer();
        var setup = CreateManager(offline: true, serializer);
        var application = CreateApplication("committed application");
        await setup.Manager.AddApplicationAsync(application);
        var applicationFile = ApplicationPath(setup.Settings, application.ApplicationId);
        var originalBytes = File.ReadAllBytes(applicationFile);

        application.ApplicationName = "replacement application";
        serializer.FailNextWrite = true;
        Assert.Throws<IOException>(() => setup.Manager.SaveApplicationToDisk(application));

        Assert.That(File.ReadAllBytes(applicationFile), Is.EqualTo(originalBytes));
        Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(applicationFile)!, "*.tmp"), Is.Empty);
        var savedApplication = setup.Manager.GetAllApplications().Single();
        Assert.That(savedApplication.ApplicationName, Is.EqualTo("committed application"));
    }

    [Test]
    public async Task FailedControlReplacementPreservesThePreviousRevision()
    {
        using var serializer = new PartialWriteSerializer();
        var setup = CreateManager(offline: true, serializer);
        var application = CreateApplication("control replacement");
        var control = CreateControl(application.ApplicationId, "committed control");
        await setup.Manager.UpdateControlAsync(control);
        var controlFile = ControlPath(setup.Settings, control);
        var originalBytes = File.ReadAllBytes(controlFile);

        control.ControlName = "replacement control";
        serializer.FailNextWrite = true;
        Assert.ThrowsAsync<IOException>(async () => await setup.Manager.UpdateControlAsync(control));

        Assert.That(File.ReadAllBytes(controlFile), Is.EqualTo(originalBytes));
        Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(controlFile)!, "*.tmp"), Is.Empty);
        var savedControl = setup.Manager.GetAllVersionsOfControl(application.ApplicationId, control.ControlId).Single();
        Assert.That(savedControl.ControlName, Is.EqualTo("committed control"));

        await setup.Manager.UpdateControlAsync(control);
        var replacementControl = setup.Manager.GetAllVersionsOfControl(application.ApplicationId, control.ControlId).Single();
        Assert.That(replacementControl.ControlName, Is.EqualTo("replacement control"));
    }

    [Test]
    public async Task FailedFirstApplicationSaveLeavesNoDiscoverableDocument()
    {
        using var serializer = new PartialWriteSerializer { FailNextWrite = true };
        var setup = CreateManager(offline: true, serializer);
        var application = CreateApplication("first application save");
        var applicationDirectory = Path.Combine(setup.Settings.ApplicationDirectory, application.ApplicationId);

        Assert.ThrowsAsync<IOException>(async () => await setup.Manager.AddApplicationAsync(application));

        Assert.That(File.Exists(ApplicationPath(setup.Settings, application.ApplicationId)), Is.False);
        Assert.That(Directory.EnumerateFiles(applicationDirectory, "*.tmp", SearchOption.AllDirectories), Is.Empty);
        Assert.That(setup.Manager.GetAllApplications(), Is.Empty);
    }

    [Test]
    public async Task FailedFirstControlSaveLeavesNoDiscoverableRevision()
    {
        using var serializer = new PartialWriteSerializer { FailNextWrite = true };
        var setup = CreateManager(offline: true, serializer);
        var application = CreateApplication("first control save");
        var control = CreateControl(application.ApplicationId, "first control");
        var controlDirectory = Path.Combine(setup.Settings.ApplicationDirectory, application.ApplicationId,
            Constants.ControlsDirectory, control.ControlId);

        Assert.ThrowsAsync<IOException>(async () => await setup.Manager.UpdateControlAsync(control));

        Assert.That(File.Exists(ControlPath(setup.Settings, control)), Is.False);
        Assert.That(Directory.EnumerateFiles(controlDirectory, "*.tmp", SearchOption.AllDirectories), Is.Empty);
        Assert.That(setup.Manager.GetAllVersionsOfControl(application.ApplicationId, control.ControlId), Is.Empty);
    }

    [Test]
    public async Task ReaderSeesCommittedApplicationDuringReplacementSerialization()
    {
        using var serializer = new PartialWriteSerializer();
        var setup = CreateManager(offline: true, serializer);
        var application = CreateApplication("committed before pause");
        await setup.Manager.AddApplicationAsync(application);

        application.ApplicationName = "published after pause";
        serializer.PauseNextWrite = true;
        var saveTask = Task.Run(() => setup.Manager.SaveApplicationToDisk(application));
        ApplicationDescription? visibleDuringSerialization = null;
        Exception? readFailure = null;
        try
        {
            Assert.That(serializer.SerializationPaused.Wait(TimeSpan.FromSeconds(5)), Is.True,
                "Replacement serialization should reach its deterministic pause point.");
            try
            {
                visibleDuringSerialization = setup.Manager.GetAllApplications().Single();
            }
            catch (Exception exception)
            {
                readFailure = exception;
            }
        }
        finally
        {
            serializer.ResumeSerialization.Set();
            await saveTask;
        }

        Assert.That(readFailure, Is.Null, "The reader should continue to read the old committed document while serialization is paused.");
        Assert.That(visibleDuringSerialization!.ApplicationName, Is.EqualTo("committed before pause"));
        var savedApplication = setup.Manager.GetAllApplications().Single();
        Assert.That(savedApplication.ApplicationName, Is.EqualTo("published after pause"));
    }

    [Test]
    public async Task OpenReaderKeepsOriginalApplicationReadableDuringAtomicReplacement()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("The open-handle atomic replacement regression is Windows-specific.");

        var setup = CreateManager(offline: true);
        var application = CreateApplication("committed before replacement");
        await setup.Manager.AddApplicationAsync(application);
        var applicationFile = ApplicationPath(setup.Settings, application.ApplicationId);

        using var fileStream = new FileStream(applicationFile, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete);
        using var streamReader = new StreamReader(fileStream, System.Text.Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);

        application.ApplicationName = "published replacement";
        setup.Manager.SaveApplicationToDisk(application);

        fileStream.Position = 0;
        var originalJson = streamReader.ReadToEnd();
        var originalDocument = new JsonSerializer().DeserializeContent<ApplicationDescription>(originalJson,
            new List<Type> { typeof(ReconciliationApplication) });
        var replacementDocument = new JsonSerializer().Deserialize<ApplicationDescription>(applicationFile,
            new List<Type> { typeof(ReconciliationApplication) });

        Assert.That(originalDocument.ApplicationName, Is.EqualTo("committed before replacement"));
        Assert.That(replacementDocument.ApplicationName, Is.EqualTo("published replacement"));
    }

    [Test]
    public async Task CreatedScreenSurvivesReloadThroughTheConfiguredDataManager()
    {
        var setup = CreateManager(offline: true);
        var application = CreateApplication("screen-reload");
        application.Screens.Add(new ApplicationScreen("Home"));
        await setup.Manager.AddApplicationAsync(application);
        var screenService = new ApplicationScreenCreationService(setup.Manager, setup.WriteCoordinator);

        var result = await screenService.CreateAsync(application.ApplicationId, "Checkout");
        var reloadedApplication = setup.Manager.GetAllApplications().Single(saved => saved.ApplicationId == application.ApplicationId);

        Assert.That(result.ApplicationId, Is.EqualTo(application.ApplicationId));
        Assert.That(reloadedApplication.Screens.Count(screen => screen.ScreenId == result.ScreenId), Is.EqualTo(1));
        Assert.That(reloadedApplication.Screens.Single(screen => screen.ScreenId == result.ScreenId).ScreenName, Is.EqualTo("Checkout"));
    }

    [Test]
    public async Task PartialControlRegistrationRepairsMembershipUsingTheOriginalControlId()
    {
        var serializer = new ToggleWriteSerializer();
        var setup = CreateManager(offline: true, serializer);
        var application = CreateApplication("control-partial-save");
        var home = new ApplicationScreen("Home");
        application.Screens.Add(home);
        await setup.Manager.AddApplicationAsync(application);
        serializer.FailNextApplicationWrite = true;
        var identity = new ReconciliationControlIdentity { Name = "SaveButton" };
        var child = new ReconciliationControlIdentity { Name = "SubmitButton" };
        identity.Next = child;
        var control = new ControlDescription(identity)
        {
            ControlName = "Save",
            Version = new Version(1, 0)
        };
        var service = new ApplicationControlRegistrationService(setup.Manager, setup.WriteCoordinator);

        var result = await service.RegisterAsync(application.ApplicationId, home.ScreenId, control);

        var savedApplication = await setup.Manager.GetApplicationForReconciliationAsync(application.ApplicationId);
        var controlsOnHome = setup.Manager.GetControlsForScreen(savedApplication!, "Home").ToArray();
        var savedControl = controlsOnHome.Single(item => item.ControlId == result.ControlId);
        Assert.That(result.ControlId, Is.EqualTo(control.ControlId));
        Assert.That(result.ScreenId, Is.EqualTo(home.ScreenId));
        Assert.That(result.Version, Is.EqualTo(new Version(1, 0)));
        Assert.That(savedApplication!.Screens.Single(screen => screen.ScreenId == home.ScreenId).AvailableControls,
            Does.Contain(result.ControlId));
        Assert.That(savedControl.ControlName, Is.EqualTo("Save"));
        Assert.That(savedControl.ControlDetails.ApplicationId, Is.EqualTo(application.ApplicationId));
        Assert.That(savedControl.ControlDetails.Next.ApplicationId, Is.EqualTo(application.ApplicationId));
        Assert.That(savedControl.ControlDetails.GetControlName(), Is.EqualTo("SaveButton"));
    }

    [Test]
    public async Task RegisteredControlCanBeReadByItsOriginalIdAfterReopeningInventory()
    {
        var setup = CreateManager(offline: true);
        var application = CreateApplication("control-reload");
        var home = new ApplicationScreen("Home");
        application.Screens.Add(home);
        await setup.Manager.AddApplicationAsync(application);

        var control = new ControlDescription(new ReconciliationControlIdentity { Name = "ReloadedButton" })
        {
            ControlName = "Reloaded control",
            Version = new Version(1, 0)
        };
        var registration = new ApplicationControlRegistrationService(setup.Manager, setup.WriteCoordinator);
        var saved = await registration.RegisterAsync(application.ApplicationId, home.ScreenId, control);

        var reopened = CreateManager(offline: true);
        var reloadedApplication = await reopened.Manager.GetApplicationForReconciliationAsync(application.ApplicationId);
        var reloadedControl = reopened.Manager.GetAllVersionsOfControl(application.ApplicationId, saved.ControlId)
            .Single(version => version.Version == new Version(1, 0));

        Assert.That(reloadedApplication!.Screens.Single(screen => screen.ScreenId == home.ScreenId)
            .AvailableControls, Does.Contain(saved.ControlId));
        Assert.That(reloadedControl.ControlId, Is.EqualTo(control.ControlId));
        Assert.That(reloadedControl.ControlName, Is.EqualTo("Reloaded control"));
        Assert.That(((ReconciliationControlIdentity)reloadedControl.ControlDetails).Name, Is.EqualTo("ReloadedButton"));
    }

    [Test]
    public async Task ConfirmedRemoteControlSaveWithFailedLocalRepairKeepsAssignedIdsAndReportsUnreadableLocalCopy()
    {
        var serializer = new ToggleWriteSerializer();
        var setup = CreateManager(offline: false, serializer);
        var application = CreateApplication("remote-control-repair-failure");
        var home = new ApplicationScreen("Home");
        application.Screens.Add(home);
        await setup.Manager.AddApplicationAsync(application);

        var remoteApplication = CreateApplication("remote-control-repair-failure");
        remoteApplication.ApplicationDetails.ApplicationId = application.ApplicationId;
        remoteApplication.Screens.Add(new ApplicationScreen("Home") { ScreenId = home.ScreenId });
        var remoteControls = new List<ControlDescription>();
        setup.Repository.GetApplication(application.ApplicationId).Returns(_ => Task.FromResult(remoteApplication));
        setup.Controls.GetControls(application.ApplicationId, Arg.Any<DateTime>())
            .Returns(_ => Task.FromResult<IEnumerable<ControlDescription>>(remoteControls));
        setup.Controls.AddControlToScreen(Arg.Any<ControlDescription>(), home.ScreenId).Returns(call =>
        {
            var savedControl = call.Arg<ControlDescription>();
            remoteApplication.Screens.Single(screen => screen.ScreenId == home.ScreenId)
                .AvailableControls.Add(savedControl.ControlId);
            remoteControls.Add(savedControl);
            return Task.CompletedTask;
        });

        var control = new ControlDescription(new ReconciliationControlIdentity { Name = "Submit" })
        {
            ControlName = "Submit",
            Version = new Version(1, 0)
        };
        serializer.FailWrites = true;
        var service = new ApplicationControlRegistrationService(setup.Manager, setup.WriteCoordinator);

        var result = await service.RegisterAsync(application.ApplicationId, home.ScreenId, control);

        Assert.That(result.PersistenceOutcome, Is.EqualTo(nameof(ApplicationControlRegistrationOutcome.ConfirmedSaved)));
        Assert.That(result.ControlId, Is.EqualTo(control.ControlId));
        Assert.That(result.ScreenId, Is.EqualTo(home.ScreenId));
        Assert.That(result.Version, Is.EqualTo(new Version(1, 0)));
        Assert.That(result.SavedControl, Is.Null);
        Assert.That(result.Warning, Does.Contain("local copy could not be repaired"));
        Assert.That(result.Warning, Does.Contain("expected screen membership"));
        var savedApplication = await setup.Manager.GetApplicationForReconciliationAsync(application.ApplicationId);
        Assert.That(savedApplication!.Screens.Single(screen => screen.ScreenId == home.ScreenId).AvailableControls,
            Does.Not.Contain(control.ControlId));
        await setup.Controls.Received(1).AddControlToScreen(control, home.ScreenId);
        await setup.Repository.Received(1).GetApplication(application.ApplicationId);
    }

    [Test]
    public async Task RemoteScreenAddIsReconciledAfterLocalSaveFailsWithoutRepeatingTheAdd()
    {
        var serializer = new ToggleWriteSerializer();
        var setup = CreateManager(offline: false, serializer);
        var application = CreateApplication("remote-screen-recovery");
        application.Screens.Add(new ApplicationScreen("Home"));
        await setup.Manager.AddApplicationAsync(application);
        var remoteApplication = CreateApplication("remote-screen-recovery");
        remoteApplication.ApplicationDetails.ApplicationId = application.ApplicationId;
        remoteApplication.Screens.Add(new ApplicationScreen("Home") { ScreenId = application.Screens.Single().ScreenId });
        setup.Repository.GetApplication(application.ApplicationId).Returns(_ => Task.FromResult(remoteApplication));
        setup.Repository.AddApplicationScreen(application.ApplicationId, Arg.Any<ApplicationScreen>()).Returns(call =>
        {
            remoteApplication.Screens.Add(call.Arg<ApplicationScreen>());
            return Task.CompletedTask;
        });
        serializer.FailNextWrite = true;
        var service = new ApplicationScreenCreationService(setup.Manager, setup.WriteCoordinator);

        var result = await service.CreateAsync(application.ApplicationId, "Checkout");
        var reloaded = setup.Manager.GetAllApplications().Single(saved => saved.ApplicationId == application.ApplicationId);

        Assert.That(result.PersistenceOutcome, Is.EqualTo(nameof(ApplicationScreenSaveOutcome.ConfirmedSaved)));
        Assert.That(result.Warning, Does.Contain("repository confirmed"));
        Assert.That(remoteApplication.Screens.Count(screen => screen.ScreenId == result.ScreenId), Is.EqualTo(1));
        Assert.That(reloaded.Screens.Count(screen => screen.ScreenId == result.ScreenId), Is.EqualTo(1));
        await setup.Repository.Received(1).AddApplicationScreen(application.ApplicationId,
            Arg.Is<ApplicationScreen>(screen => screen.ScreenId == result.ScreenId));
        await setup.Repository.Received(1).GetApplication(application.ApplicationId);
    }

    [Test]
    public async Task UnavailableRemoteScreenLookupReturnsUnknownOutcomeAndAssignedIds()
    {
        var serializer = new ToggleWriteSerializer();
        var setup = CreateManager(offline: false, serializer);
        var application = CreateApplication("remote-screen-unknown");
        application.Screens.Add(new ApplicationScreen("Home"));
        await setup.Manager.AddApplicationAsync(application);
        setup.Repository.GetApplication(application.ApplicationId).Returns<Task<ApplicationDescription>>(_ =>
            Task.FromException<ApplicationDescription>(new IOException("Remote lookup unavailable.")));
        serializer.FailNextWrite = true;
        var service = new ApplicationScreenCreationService(setup.Manager, setup.WriteCoordinator);

        var exception = await Assert.ThrowsAsync<ApplicationScreenCreationException>(async () =>
            await service.CreateAsync(application.ApplicationId, "Checkout"));

        Assert.That(exception!.TargetId, Is.EqualTo(application.ApplicationId));
        Assert.That(exception.ScreenId, Is.Not.Empty);
        Assert.That(exception.PersistenceOutcome, Is.EqualTo(nameof(ApplicationScreenSaveOutcome.Unknown)));
        Assert.That(exception.Message, Does.Contain("outcome: Unknown"));
        await setup.Repository.Received(1).AddApplicationScreen(application.ApplicationId, Arg.Any<ApplicationScreen>());
        await setup.Repository.Received(1).GetApplication(application.ApplicationId);
    }

    [Test]
    public async Task RemoteLookupCanConfirmScreenAddWasAbsentAndPreserveAssignedIds()
    {
        var serializer = new ToggleWriteSerializer();
        var setup = CreateManager(offline: false, serializer);
        var application = CreateApplication("remote-screen-absent");
        application.Screens.Add(new ApplicationScreen("Home"));
        await setup.Manager.AddApplicationAsync(application);
        var remoteApplication = CreateApplication("remote-screen-absent");
        remoteApplication.ApplicationDetails.ApplicationId = application.ApplicationId;
        remoteApplication.Screens.Add(new ApplicationScreen("Home") { ScreenId = application.Screens.Single().ScreenId });
        setup.Repository.GetApplication(application.ApplicationId).Returns(Task.FromResult(remoteApplication));
        setup.Repository.AddApplicationScreen(application.ApplicationId, Arg.Any<ApplicationScreen>())
            .Returns(Task.FromException(new IOException("Remote add failed before saving.")));
        var service = new ApplicationScreenCreationService(setup.Manager, setup.WriteCoordinator);

        var exception = await Assert.ThrowsAsync<ApplicationScreenCreationException>(async () =>
            await service.CreateAsync(application.ApplicationId, "Checkout"));

        Assert.That(exception!.TargetId, Is.EqualTo(application.ApplicationId));
        Assert.That(exception.ScreenId, Is.Not.Empty);
        Assert.That(exception.PersistenceOutcome, Is.EqualTo(nameof(ApplicationScreenSaveOutcome.ConfirmedAbsent)));
        Assert.That(exception.Message, Does.Contain("ConfirmedAbsent"));
        await setup.Repository.Received(1).AddApplicationScreen(application.ApplicationId,
            Arg.Is<ApplicationScreen>(screen => screen.ScreenId == exception.ScreenId));
        await setup.Repository.Received(1).GetApplication(application.ApplicationId);
        var repaired = setup.Manager.GetAllApplications().Single(saved => saved.ApplicationId == application.ApplicationId);
        Assert.That(repaired.Screens.Any(screen => screen.ScreenId == exception.ScreenId), Is.False);
    }

    [Test]
    public async Task ScreenWriteReloadsCommittedSettingsInsteadOfSavingItsStaleApplicationSnapshot()
    {
        var setup = CreateManager(offline: true);
        var original = CreateApplication("coordinated-screen-write");
        original.Screens.Add(new ApplicationScreen("Home"));
        setup.Manager.SaveApplicationToDisk(original);

        var serializer = new JsonSerializer();
        var savedPath = ApplicationPath(setup.Settings, original.ApplicationId);
        var staleExplorerCopy = serializer.Deserialize<ApplicationDescription>(savedPath,
            new List<Type> { typeof(ReconciliationApplication) });
        var settingsUpdate = serializer.Deserialize<ApplicationDescription>(savedPath,
            new List<Type> { typeof(ReconciliationApplication) });
        ((ReconciliationApplication)settingsUpdate.ApplicationDetails).ExecutablePath = "C:\\updated.exe";
        await setup.Manager.UpdateApplicationAsync(settingsUpdate);

        await setup.Manager.AddApplicationScreen(staleExplorerCopy, new ApplicationScreen("Settings"));

        var committed = setup.Manager.GetAllApplications().Single(application => application.ApplicationId == original.ApplicationId);
        Assert.That(((ReconciliationApplication)committed.ApplicationDetails).ExecutablePath, Is.EqualTo("C:\\updated.exe"));
        Assert.That(committed.Screens.Select(screen => screen.ScreenName), Is.EqualTo(new[] { "Home", "Settings" }));
    }

    [Test]
    public void TestRunnerPersistenceModuleResolvesTheRealDataManagerAndCoordinator()
    {
        var runnerInventory = Path.Combine(inventoryRoot, "runner-di");
        var settings = new ApplicationSettings
        {
            ApplicationDirectory = Path.Combine(runnerInventory, "Applications"),
            AutomationDirectory = Path.Combine(runnerInventory, "Automations"),
            IsOfflineMode = true
        };
        using var kernel = new StandardKernel(new RunnerDataManagerDependencies(settings), new PersistenceModules());

        var manager = kernel.Get<IApplicationDataManager>();
        var firstCoordinator = kernel.Get<IApplicationWriteCoordinator>();
        var secondCoordinator = kernel.Get<IApplicationWriteCoordinator>();

        Assert.That(manager, Is.TypeOf<ApplicationDataManager>());
        Assert.That(firstCoordinator, Is.TypeOf<ApplicationWriteCoordinator>());
        Assert.That(secondCoordinator, Is.SameAs(firstCoordinator), "Runner writes must share one coordinator instance.");
    }

    private sealed class RunnerDataManagerDependencies(ApplicationSettings settings) : NinjectModule
    {
        public override void Load()
        {
            Kernel.Bind<ISerializer>().To<Pixel.Automation.RunTime.Serialization.JsonSerializer>().InSingletonScope();
            Kernel.Bind<ITypeProvider>().To<Pixel.Automation.RunTime.KnownTypeProvider>().InSingletonScope();
            Kernel.Bind<ApplicationSettings>().ToConstant(settings);
            Kernel.Bind<IApplicationFileSystem>().To<Pixel.Automation.Core.ApplicationFileSystem>().InSingletonScope();
        }
    }

    private ManagerSetup CreateManager(bool offline, ISerializer? serializer = null)
    {
        var settings = new ApplicationSettings
        {
            ApplicationDirectory = Path.Combine(inventoryRoot, "Applications"),
            AutomationDirectory = Path.Combine(inventoryRoot, "Automations"),
            IsOfflineMode = offline
        };
        if (!offline) settings.PersistenceServiceUri = "http://repository.invalid";
        var repository = Substitute.For<IApplicationRepositoryClient>();
        var controls = Substitute.For<IControlRepositoryClient>();
        var typeProvider = Substitute.For<ITypeProvider>();
        typeProvider.GetKnownTypes().Returns(new List<Type> { typeof(ReconciliationApplication), typeof(ReconciliationControlIdentity) });
        var fileSystem = new ApplicationFileSystem(settings);
        var coordinator = new ApplicationWriteCoordinator();
        var manager = new ApplicationDataManager(serializer ?? new ToggleWriteSerializer(), typeProvider,
            repository, controls, settings, fileSystem, coordinator);
        return new ManagerSetup(manager, repository, settings, coordinator, controls);
    }

    private static ApplicationDescription CreateApplication(string name) => new(new ReconciliationApplication { ApplicationName = name })
    {
        ApplicationType = nameof(ReconciliationApplication),
        SupportedPlatforms = new[] { "WINDOWS" }
    };

    private static string ApplicationPath(ApplicationSettings settings, string id) =>
        Path.Combine(settings.ApplicationDirectory, id, $"{id}.app");

    private static ControlDescription CreateControl(string applicationId, string controlName)
    {
        var identity = new ReconciliationControlIdentity { ApplicationId = applicationId, Name = "SaveButton" };
        return new ControlDescription(identity)
        {
            ApplicationId = applicationId,
            ControlName = controlName,
            Version = new Version(1, 0)
        };
    }

    private static string ControlPath(ApplicationSettings settings, ControlDescription control) =>
        Path.Combine(settings.ApplicationDirectory, control.ApplicationId, Constants.ControlsDirectory, control.ControlId,
            control.Version.ToString(), $"{control.ControlId}.dat");

    private static void WriteApplicationFile(ApplicationSettings settings, string id, string contents)
    {
        var path = ApplicationPath(settings, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    private sealed record ManagerSetup(ApplicationDataManager Manager, IApplicationRepositoryClient Repository,
        ApplicationSettings Settings, IApplicationWriteCoordinator WriteCoordinator, IControlRepositoryClient Controls);

    private sealed class ToggleWriteSerializer : ISerializer
    {
        private readonly JsonSerializer inner = new();
        public bool FailWrites { get; set; }
        public bool FailNextWrite { get; set; }
        public bool FailNextApplicationWrite { get; set; }

        public void Serialize<T>(string path, T model, List<Type>? knownTypes = null)
        {
            if (FailNextApplicationWrite && model is ApplicationDescription)
            {
                FailNextApplicationWrite = false;
                throw new IOException("Synthetic application membership save failure.");
            }
            if (FailNextWrite)
            {
                FailNextWrite = false;
                throw new IOException("Synthetic one-time local save failure.");
            }
            if (FailWrites) throw new IOException("Synthetic local save failure.");
            inner.Serialize(path, model, knownTypes);
        }

        public string Serialize<T>(T model, List<Type>? knownTypes = null) => inner.Serialize(model, knownTypes);
        public T Deserialize<T>(string path, List<Type>? knownTypes = null) where T : new() => inner.Deserialize<T>(path, knownTypes);
        public T DeserializeContent<T>(string content, List<Type>? knownTypes = null) where T : new() => inner.DeserializeContent<T>(content, knownTypes);
    }

    private sealed class PartialWriteSerializer : ISerializer, IDisposable
    {
        private readonly JsonSerializer inner = new();

        public bool FailNextWrite { get; set; }
        public bool PauseNextWrite { get; set; }
        public ManualResetEventSlim SerializationPaused { get; } = new(false);
        public ManualResetEventSlim ResumeSerialization { get; } = new(false);

        public void Serialize<T>(string path, T model, List<Type>? knownTypes = null)
        {
            var serialized = inner.Serialize(model, knownTypes);
            var partialLength = Math.Max(1, serialized.Length / 2);
            if (FailNextWrite)
            {
                FailNextWrite = false;
                File.WriteAllText(path, serialized[..partialLength]);
                throw new IOException("Synthetic failure after partial serialization output.");
            }

            if (PauseNextWrite)
            {
                PauseNextWrite = false;
                File.WriteAllText(path, serialized[..partialLength]);
                SerializationPaused.Set();
                if (!ResumeSerialization.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Timed out waiting to resume replacement serialization.");
                File.AppendAllText(path, serialized[partialLength..]);
                return;
            }

            inner.Serialize(path, model, knownTypes);
        }

        public string Serialize<T>(T model, List<Type>? knownTypes = null) => inner.Serialize(model, knownTypes);

        public T Deserialize<T>(string path, List<Type>? knownTypes = null) where T : new() => inner.Deserialize<T>(path, knownTypes);

        public T DeserializeContent<T>(string content, List<Type>? knownTypes = null) where T : new() => inner.DeserializeContent<T>(content, knownTypes);

        public void Dispose()
        {
            SerializationPaused.Dispose();
            ResumeSerialization.Dispose();
        }
    }
}

[DataContract]
public sealed class ReconciliationControlIdentity : ControlIdentity
{
    public override object Clone() => new ReconciliationControlIdentity { ApplicationId = ApplicationId, Name = Name };
}
