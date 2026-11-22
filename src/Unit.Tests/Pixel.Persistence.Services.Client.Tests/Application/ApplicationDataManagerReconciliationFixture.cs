#nullable enable
using NSubstitute;
using Ninject;
using Ninject.Modules;
using NUnit.Framework;
using Pixel.Automation.Core;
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
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Client.Tests;

[DataContract]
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

    private ManagerSetup CreateManager(bool offline, ToggleWriteSerializer? serializer = null)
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
        typeProvider.GetKnownTypes().Returns(new List<Type> { typeof(ReconciliationApplication) });
        var fileSystem = new ApplicationFileSystem(settings);
        var manager = new ApplicationDataManager(serializer ?? new ToggleWriteSerializer(), typeProvider,
            repository, controls, settings, fileSystem, new ApplicationWriteCoordinator());
        return new ManagerSetup(manager, repository, settings);
    }

    private static ApplicationDescription CreateApplication(string name) => new(new ReconciliationApplication { ApplicationName = name })
    {
        ApplicationType = nameof(ReconciliationApplication),
        SupportedPlatforms = new[] { "WINDOWS" }
    };

    private static string ApplicationPath(ApplicationSettings settings, string id) =>
        Path.Combine(settings.ApplicationDirectory, id, $"{id}.app");

    private static void WriteApplicationFile(ApplicationSettings settings, string id, string contents)
    {
        var path = ApplicationPath(settings, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    private sealed record ManagerSetup(ApplicationDataManager Manager, IApplicationRepositoryClient Repository,
        ApplicationSettings Settings);

    private sealed class ToggleWriteSerializer : ISerializer
    {
        private readonly JsonSerializer inner = new();
        public bool FailWrites { get; set; }

        public void Serialize<T>(string path, T model, List<Type>? knownTypes = null)
        {
            if (FailWrites) throw new IOException("Synthetic local save failure.");
            inner.Serialize(path, model, knownTypes);
        }

        public string Serialize<T>(T model, List<Type>? knownTypes = null) => inner.Serialize(model, knownTypes);
        public T Deserialize<T>(string path, List<Type>? knownTypes = null) where T : new() => inner.Deserialize<T>(path, knownTypes);
        public T DeserializeContent<T>(string content, List<Type>? knownTypes = null) where T : new() => inner.DeserializeContent<T>(content, knownTypes);
    }
}
