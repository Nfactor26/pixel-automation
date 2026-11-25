#nullable enable
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.UIA.Components;
using Pixel.Automation.Web.Playwright.Components;
using Pixel.Persistence.Services.Client;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Pixel.Automation.Core;
using System.Text.Json;

namespace Pixel.Automation.Applications.Tests;

[TestFixture]
public sealed class ApplicationRepositoryQueryServiceFixture
{
    [Test]
    public void ListsApplicationsAndControlsAcrossScreensAndKeepsKnownEmptyScreensEmpty()
    {
        var repository = CreateRepository();
        var first = CreateApplication("First");
        var home = AddScreen(first, "Home");
        var checkout = AddScreen(first, "Checkout");
        var empty = AddScreen(first, "Empty");
        var second = CreateApplication("Second");
        var secondHome = AddScreen(second, "Home");
        repository.Applications.AddRange(new[] { first, second });

        AddControl(repository, first, home, "Save", "[data-testid=save]", new Version(1, 0));
        AddControl(repository, first, checkout, "Submit", "[data-testid=submit]", new Version(1, 0));
        AddControl(repository, second, secondHome, "Cancel", "[data-testid=cancel]", new Version(1, 0));

        var appPage = repository.Service.ListApplications();
        Assert.That(appPage.Items.Select(item => item.Name), Is.EqualTo(new[] { "First", "Second" }));
        var allFirstControls = repository.Service.ListControls(first.ApplicationId);
        Assert.That(allFirstControls.Items.Select(item => item.Name), Is.EqualTo(new[] { "Save", "Submit" }));
        Assert.That(allFirstControls.Items.All(item => item.ApplicationId == first.ApplicationId), Is.True);

        var checkoutControls = repository.Service.ListControls(first.ApplicationId, checkout.ScreenId);
        Assert.That(checkoutControls.Items.Select(item => item.Name), Is.EqualTo(new[] { "Submit" }));
        Assert.That(checkoutControls.Items[0].ScreenId, Is.EqualTo(checkout.ScreenId));
        Assert.That(checkoutControls.Items[0].ScreenName, Is.EqualTo("Checkout"));
        var homeControl = allFirstControls.Items.Single(item => item.Name == "Save");
        Assert.That(homeControl.ScreenId, Is.EqualTo(home.ScreenId));
        Assert.That(homeControl.ScreenName, Is.EqualTo("Home"));
        var homeDetail = repository.Service.GetControl(first.ApplicationId, homeControl.ControlId);
        Assert.That(homeDetail.Control.ScreenId, Is.EqualTo(homeControl.ScreenId));
        Assert.That(homeDetail.Control.ScreenName, Is.EqualTo(homeControl.ScreenName));
        var emptyControls = repository.Service.ListControls(first.ApplicationId, empty.ScreenId);
        Assert.That(emptyControls.Items, Is.Empty);
        Assert.That(emptyControls.TotalCount, Is.Zero);

        var appDetails = repository.Service.GetApplication(first.ApplicationId);
        Assert.That(appDetails.Screens.Select(screen => screen.Name), Is.EqualTo(new[] { "Home", "Checkout", "Empty" }));
        Assert.That(appDetails.Settings.GetProperty("TargetUri").GetString(), Is.EqualTo("https://www.bing.com"));
        Assert.That(appDetails.Settings.TryGetProperty("ApplicationName", out _), Is.False, "ApplicationName is a first-class summary field.");
    }

    [Test]
    public void OmitsDeletedApplicationsAndControls()
    {
        var repository = CreateRepository();
        var live = CreateApplication("Live");
        var liveScreen = AddScreen(live, "Home");
        var deletedApplication = CreateApplication("Deleted");
        AddScreen(deletedApplication, "Home");
        deletedApplication.IsDeleted = true;
        repository.Applications.AddRange(new[] { live, deletedApplication });
        AddControl(repository, live, liveScreen, "Removed", "#removed", new Version(1, 0), controlId: "deleted-control");
        AddControl(repository, live, liveScreen, "Removed", "#removed", new Version(1, 1), isDeleted: true, controlId: "deleted-control");

        Assert.That(repository.Service.ListApplications().Items.Select(app => app.Name), Is.EqualTo(new[] { "Live" }));
        Assert.That(repository.Service.ListControls(live.ApplicationId).Items, Is.Empty);
        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.GetApplication(deletedApplication.ApplicationId))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.UnknownApplication));
        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.GetControl(live.ApplicationId, "removed"))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.UnknownControl));
    }

    [Test]
    public void ExactReadsIgnoreUnrelatedUnreadableApplicationsAndValidateRequestedFile()
    {
        var inventory = Path.Combine(Path.GetTempPath(), $"application-query-{Guid.NewGuid():N}");
        var settings = new ApplicationSettings
        {
            ApplicationDirectory = Path.Combine(inventory, "Applications"),
            AutomationDirectory = Path.Combine(inventory, "Automations"),
            IsOfflineMode = true
        };
        var typeProvider = Substitute.For<ITypeProvider>();
        typeProvider.GetKnownTypes().Returns(new List<Type> { typeof(WebApplication), typeof(WebControlIdentity) });
        var serializer = new TestJsonSerializer();
        var manager = new ApplicationDataManager(serializer, typeProvider,
            Substitute.For<IApplicationRepositoryClient>(), Substitute.For<IControlRepositoryClient>(), settings,
            new ApplicationFileSystem(settings), new ApplicationWriteCoordinator());
        var registry = new ApplicationTypeRegistry(typeProvider);
        var schemaService = new ApplicationSchemaService(registry);
        var service = new ApplicationRepositoryQueryService(manager, registry, schemaService);

        try
        {
            var application = CreateApplication("Readable");
            var screen = AddScreen(application, "Home");
            var identity = new WebControlIdentity { ApplicationId = application.ApplicationId, Identifier = "#save" };
            var control = new ControlDescription(identity)
            {
                ApplicationId = application.ApplicationId,
                ControlId = "save-control",
                ControlName = "Save",
                GroupName = "Default",
                Version = new Version(1, 0)
            };
            screen.AvailableControls.Add(control.ControlId);
            var legacyApplicationFile = Path.Combine(settings.ApplicationDirectory, application.ApplicationId, "legacy.app");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyApplicationFile)!);
            serializer.Serialize(legacyApplicationFile, application, typeProvider.GetKnownTypes());
            var controlPath = Path.Combine(settings.ApplicationDirectory, application.ApplicationId, Constants.ControlsDirectory,
                control.ControlId, control.Version.ToString(), $"{control.ControlId}.dat");
            Directory.CreateDirectory(Path.GetDirectoryName(controlPath)!);
            serializer.Serialize(controlPath, control, typeProvider.GetKnownTypes());

            var unrelatedDirectory = Path.Combine(settings.ApplicationDirectory, "unrelated");
            Directory.CreateDirectory(unrelatedDirectory);
            File.WriteAllText(Path.Combine(unrelatedDirectory, "unrelated.app"), "not valid JSON");

            Assert.That(service.GetApplication(application.ApplicationId).Application.Name, Is.EqualTo("Readable"));
            Assert.That(service.GetControl(application.ApplicationId, control.ControlId).Control.Name, Is.EqualTo("Save"));

            serializer.DeserializeException = new FileNotFoundException("Synthetic serializer read failure.");
            Assert.Throws<FileNotFoundException>(() => service.GetApplication(application.ApplicationId));
            serializer.DeserializeException = null;
            Assert.That(Assert.Throws<RepositoryQueryException>(() => service.GetApplication("missing"))!.Code,
                Is.EqualTo(RepositoryQueryErrorCode.UnknownApplication));
            Assert.That(Assert.Throws<RepositoryQueryException>(() => service.GetControl("missing", control.ControlId))!.Code,
                Is.EqualTo(RepositoryQueryErrorCode.UnknownApplication));

            var deleted = CreateApplication("Deleted");
            deleted.IsDeleted = true;
            manager.SaveApplicationToDisk(deleted);
            Assert.That(Assert.Throws<RepositoryQueryException>(() => service.GetApplication(deleted.ApplicationId))!.Code,
                Is.EqualTo(RepositoryQueryErrorCode.UnknownApplication));

            var malformedId = "malformed-target";
            var malformedDirectory = Path.Combine(settings.ApplicationDirectory, malformedId);
            Directory.CreateDirectory(malformedDirectory);
            File.WriteAllText(Path.Combine(malformedDirectory, $"{malformedId}.app"), "not valid JSON");
            Assert.Throws<Newtonsoft.Json.JsonReaderException>(() => service.GetApplication(malformedId));

            var outsideInventoryPath = Path.Combine(inventory, "outside.app");
            File.WriteAllText(outsideInventoryPath, "not valid JSON");
            Assert.That(Assert.Throws<RepositoryQueryException>(() => service.GetApplication("..\\outside"))!.Code,
                Is.EqualTo(RepositoryQueryErrorCode.UnknownApplication));

            var ambiguousId = "ambiguous-target";
            var ambiguousDirectory = Path.Combine(settings.ApplicationDirectory, ambiguousId);
            Directory.CreateDirectory(ambiguousDirectory);
            serializer.Serialize(Path.Combine(ambiguousDirectory, "first.app"), CreateApplication("First"), typeProvider.GetKnownTypes());
            serializer.Serialize(Path.Combine(ambiguousDirectory, "second.app"), CreateApplication("Second"), typeProvider.GetKnownTypes());
            Assert.Throws<InvalidDataException>(() => manager.GetSavedApplication(ambiguousId));

            var mismatchedId = "mismatched-legacy";
            var mismatchedDirectory = Path.Combine(settings.ApplicationDirectory, mismatchedId);
            Directory.CreateDirectory(mismatchedDirectory);
            serializer.Serialize(Path.Combine(mismatchedDirectory, "legacy.app"), CreateApplication("Wrong ID"), typeProvider.GetKnownTypes());
            Assert.Throws<InvalidDataException>(() => manager.GetSavedApplication(mismatchedId));
        }
        finally
        {
            if (Directory.Exists(inventory)) Directory.Delete(inventory, recursive: true);
        }
    }

    [Test]
    public void FiltersAndPagesDeterministicallyAndRejectsInvalidPageInputs()
    {
        var repository = CreateRepository();
        repository.Applications.AddRange(new[] { CreateApplication("Gamma"), CreateApplication("Alpha"), CreateApplication("Beta"), CreateApplication("Zed") });

        var filtered = repository.Service.ListApplications("a", pageSize: 1);
        Assert.That(filtered.TotalCount, Is.EqualTo(3));
        Assert.That(filtered.Items.Single().Name, Is.EqualTo("Alpha"));
        Assert.That(filtered.HasMore, Is.True);
        var secondPage = repository.Service.ListApplications("a", page: 1, pageSize: 1);
        Assert.That(secondPage.Items.Single().Name, Is.EqualTo("Beta"));
        Assert.That(secondPage.HasMore, Is.True);
        Assert.That(repository.Service.ListApplications("a", page: 1, pageSize: 1).Items.Single().ApplicationId,
            Is.EqualTo(secondPage.Items.Single().ApplicationId));
        Assert.That(repository.Service.ListApplications("a", page: 2, pageSize: 1).Items.Single().Name, Is.EqualTo("Gamma"));

        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.ListApplications(page: -1))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.InvalidPage));
        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.ListApplications(pageSize: 0))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.InvalidPageSize));
        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.ListApplications(pageSize: 101))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.InvalidPageSize));
    }

    [Test]
    public void ChoosesLatestNumericallyReadsExactVersionAndKeepsCapturedIdentityReadable()
    {
        var repository = CreateRepository();
        var application = CreateApplication("Browser");
        var screen = AddScreen(application, "Home");
        repository.Applications.Add(application);
        AddControl(repository, application, screen, "Submit", "#v19", new Version(1, 9), controlId: "versioned-control");
        AddControl(repository, application, screen, "Submit", "#v110", new Version(1, 10), controlId: "versioned-control");

        var listed = repository.Service.ListControls(application.ApplicationId).Items.Single();
        Assert.That(listed.Version, Is.EqualTo("1.10"));
        var latest = repository.Service.GetControl(application.ApplicationId, listed.ControlId);
        Assert.That(latest.Control.Version, Is.EqualTo("1.10"));
        Assert.That(latest.Identity.GetProperty("Identifier").GetString(), Is.EqualTo("#v110"));
        Assert.That(latest.Identity.TryGetProperty("ApplicationId", out _), Is.False);
        var exact = repository.Service.GetControl(application.ApplicationId, listed.ControlId, new Version(1, 9));
        Assert.That(exact.Control.Version, Is.EqualTo("1.9"));
        Assert.That(exact.Identity.GetProperty("Identifier").GetString(), Is.EqualTo("#v19"));

        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.GetControl(
            application.ApplicationId, listed.ControlId, new Version(1, 8)))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.VersionNotFound));
    }

    [Test]
    public void ReadsAndConvertsCompletePlaywrightIdentityChain()
    {
        var repository = CreateRepository();
        var application = CreateApplication("Browser");
        var screen = AddScreen(application, "Home");
        repository.Applications.Add(application);
        var root = new WebControlIdentity { Identifier = "#root", ApplicationId = application.ApplicationId };
        root.Next = new WebControlIdentity { Identifier = "#child", ApplicationId = application.ApplicationId };
        var control = AddIdentityControl(repository, application, screen, "Chained", root, new Version(1, 0));

        var result = repository.Service.GetControl(application.ApplicationId, control.ControlId);

        Assert.That(result.Identity.GetProperty("Identifier").GetString(), Is.EqualTo("#root"));
        Assert.That(result.Identity.GetProperty("identityType").GetString(), Is.EqualTo(ApplicationTypeRegistry.GetTypeKey(typeof(WebControlIdentity))));
        Assert.That(result.Identity.TryGetProperty("ApplicationId", out _), Is.False);
        Assert.That(result.Identity.GetProperty("Next").GetProperty("Identifier").GetString(), Is.EqualTo("#child"));
        Assert.That(result.Identity.GetProperty("Next").GetProperty("identityType").GetString(), Is.EqualTo(ApplicationTypeRegistry.GetTypeKey(typeof(WebControlIdentity))));
        Assert.That(result.Identity.GetProperty("Next").TryGetProperty("ApplicationId", out _), Is.False);

        var converted = repository.SchemaService.CreateControlIdentity(ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication)), result.Identity);
        Assert.That(converted, Is.TypeOf<WebControlIdentity>());
        Assert.That(((WebControlIdentity)converted).Identifier, Is.EqualTo("#root"));
        Assert.That(((WebControlIdentity)converted).Next, Is.TypeOf<WebControlIdentity>());
        Assert.That(((WebControlIdentity)((WebControlIdentity)converted).Next).Identifier, Is.EqualTo("#child"));
    }

    [Test]
    public void ReadsAndConvertsMixedRegisteredIdentityChain()
    {
        var repository = CreateRepository();
        var application = CreateSyntheticApplication("Mixed");
        var screen = AddScreen(application, "Home");
        repository.Applications.Add(application);
        var root = new ApplicationSchemaServiceFixture.FirstIdentity { FirstSelector = "root-selector" };
        root.Next = new ApplicationSchemaServiceFixture.SecondIdentity { SecondIndex = 17 };
        var control = AddIdentityControl(repository, application, screen, "Mixed chain", root, new Version(1, 0));

        var result = repository.Service.GetControl(application.ApplicationId, control.ControlId);

        Assert.That(result.Identity.GetProperty("FirstSelector").GetString(), Is.EqualTo("root-selector"));
        Assert.That(result.Identity.GetProperty("identityType").GetString(), Is.EqualTo(ApplicationTypeRegistry.GetTypeKey(typeof(ApplicationSchemaServiceFixture.FirstIdentity))));
        Assert.That(result.Identity.GetProperty("Next").GetProperty("SecondIndex").GetInt32(), Is.EqualTo(17));
        Assert.That(result.Identity.GetProperty("Next").GetProperty("identityType").GetString(), Is.EqualTo(ApplicationTypeRegistry.GetTypeKey(typeof(ApplicationSchemaServiceFixture.SecondIdentity))));
        var converted = repository.SchemaService.CreateControlIdentity(ApplicationTypeRegistry.GetTypeKey(typeof(ApplicationSchemaServiceFixture.SyntheticApplication)), result.Identity);
        Assert.That(converted, Is.TypeOf<ApplicationSchemaServiceFixture.FirstIdentity>());
        Assert.That(((ApplicationSchemaServiceFixture.FirstIdentity)converted).Next, Is.TypeOf<ApplicationSchemaServiceFixture.SecondIdentity>());
        Assert.That(((ApplicationSchemaServiceFixture.SecondIdentity)((ApplicationSchemaServiceFixture.FirstIdentity)converted).Next).SecondIndex, Is.EqualTo(17));
    }

    [Test]
    public void RejectsUnregisteredIdentityInPersistedChain()
    {
        var repository = CreateRepository();
        var application = CreateSyntheticApplication("Mixed");
        var screen = AddScreen(application, "Home");
        repository.Applications.Add(application);
        var root = new ApplicationSchemaServiceFixture.FirstIdentity { FirstSelector = "root" };
        root.Next = new ApplicationSchemaServiceFixture.ForeignIdentity { ForeignValue = "foreign" };
        var control = AddIdentityControl(repository, application, screen, "Invalid", root, new Version(1, 0));

        var error = Assert.Throws<JsonSerializationException>(() => repository.Service.GetControl(application.ApplicationId, control.ControlId));
        Assert.That(error!.Message, Does.Contain("not registered"));
    }

    [Test]
    public void RejectsCyclicPersistedIdentityGraph()
    {
        var repository = CreateRepository();
        var application = CreateApplication("Browser");
        var screen = AddScreen(application, "Home");
        repository.Applications.Add(application);
        var identity = new WebControlIdentity { Identifier = "#cycle" };
        identity.Next = identity;
        var control = AddIdentityControl(repository, application, screen, "Cyclic", identity, new Version(1, 0));

        var error = Assert.Throws<JsonSerializationException>(() => repository.Service.GetControl(application.ApplicationId, control.ControlId));
        Assert.That(error!.Message, Does.Contain("cycle"));
    }

    [Test]
    public void ScreenCountsMatchActiveControlsAndReadEachMembershipOnce()
    {
        var repository = CreateRepository();
        var application = CreateApplication("Counts");
        var screen = AddScreen(application, "Home");
        repository.Applications.Add(application);
        var active = AddControl(repository, application, screen, "Active", "#v19", new Version(1, 9), controlId: "active");
        AddControl(repository, application, screen, "Active", "#v110", new Version(1, 10), controlId: "active");
        AddControl(repository, application, screen, "Deleted", "#deleted", new Version(1, 0), controlId: "deleted");
        AddControl(repository, application, screen, "Deleted", "#deleted", new Version(1, 1), isDeleted: true, controlId: "deleted");
        screen.AvailableControls.Add("missing");
        screen.AvailableControls.Add(active.ControlId); // Duplicate memberships count once.

        repository.DataManager.ClearReceivedCalls();
        var applicationDetails = repository.Service.GetApplication(application.ApplicationId);
        Assert.That(applicationDetails.Screens.Single().ControlCount, Is.EqualTo(1));

        repository.DataManager.ClearReceivedCalls();
        var listed = repository.Service.ListControls(application.ApplicationId);
        Assert.That(listed.Items.Select(item => item.ControlId), Is.EqualTo(new[] { "active" }));
        Assert.That(listed.TotalCount, Is.EqualTo(applicationDetails.Screens.Single().ControlCount));
        Assert.That(repository.DataManager.Received(1).GetAllVersionsOfControl(application.ApplicationId, "active"), Is.Not.Null);
        Assert.That(repository.DataManager.Received(1).GetAllVersionsOfControl(application.ApplicationId, "deleted"), Is.Not.Null);
        Assert.That(repository.DataManager.Received(1).GetAllVersionsOfControl(application.ApplicationId, "missing"), Is.Not.Null);
    }

    [Test]
    public void RejectsControlMembershipAcrossDifferentScreens()
    {
        var repository = CreateRepository();
        var application = CreateApplication("Conflicting ownership");
        var firstScreen = AddScreen(application, "First");
        var secondScreen = AddScreen(application, "Second");
        repository.Applications.Add(application);
        var control = AddControl(repository, application, firstScreen, "Submit", "#submit", new Version(1, 0), controlId: "shared-control");
        secondScreen.AvailableControls.Add(control.ControlId);

        var listError = Assert.Throws<RepositoryQueryException>(() => repository.Service.ListControls(application.ApplicationId));
        Assert.That(listError!.Code, Is.EqualTo(RepositoryQueryErrorCode.InconsistentControlMembership));
        Assert.That(listError.Message, Does.Contain(application.ApplicationId));
        Assert.That(listError.Message, Does.Contain(control.ControlId));
        Assert.That(listError.Message, Does.Contain(firstScreen.ScreenId));
        Assert.That(listError.Message, Does.Contain(secondScreen.ScreenId));

        var detailError = Assert.Throws<RepositoryQueryException>(() => repository.Service.GetControl(application.ApplicationId, control.ControlId));
        Assert.That(detailError!.Code, Is.EqualTo(RepositoryQueryErrorCode.InconsistentControlMembership));
    }

    [Test]
    public void ReportsDestinationAfterSavedControlMove()
    {
        var repository = CreateRepository();
        var application = CreateApplication("Move control");
        var source = AddScreen(application, "Source");
        var destination = AddScreen(application, "Destination");
        repository.Applications.Add(application);
        var control = AddControl(repository, application, source, "Submit", "#submit", new Version(1, 0));

        Assert.That(repository.Service.ListControls(application.ApplicationId, source.ScreenId).Items.Single().ScreenName, Is.EqualTo("Source"));

        // Replace the committed application snapshot with the membership written by MoveControlToScreen.
        var savedApplication = new ApplicationDescription(application.ApplicationDetails)
        {
            ApplicationType = application.ApplicationType,
            SupportedPlatforms = application.SupportedPlatforms.ToArray()
        };
        foreach (var currentScreen in application.Screens)
        {
            var savedScreen = new ApplicationScreen { ScreenId = currentScreen.ScreenId, ScreenName = currentScreen.ScreenName };
            savedScreen.AvailableControls.AddRange(currentScreen.AvailableControls);
            if (currentScreen.ScreenId == source.ScreenId)
                savedScreen.AvailableControls.RemoveAll(id => id == control.ControlId);
            if (currentScreen.ScreenId == destination.ScreenId)
                savedScreen.AvailableControls.Add(control.ControlId);
            savedApplication.Screens.Add(savedScreen);
        }
        repository.Applications[0] = savedApplication;

        Assert.That(repository.Service.ListControls(application.ApplicationId, source.ScreenId).Items, Is.Empty);
        var moved = repository.Service.ListControls(application.ApplicationId, destination.ScreenId).Items.Single();
        Assert.That(moved.ScreenId, Is.EqualTo(destination.ScreenId));
        Assert.That(moved.ScreenName, Is.EqualTo("Destination"));
        var detail = repository.Service.GetControl(application.ApplicationId, control.ControlId);
        Assert.That(detail.Control.ScreenId, Is.EqualTo(destination.ScreenId));
        Assert.That(detail.Control.ScreenName, Is.EqualTo("Destination"));
    }

    [Test]
    public void ReportsUnknownTargetsAndRejectsCrossApplicationScreenIds()
    {
        var repository = CreateRepository();
        var first = CreateApplication("First");
        AddScreen(first, "Home");
        var second = CreateApplication("Second");
        var secondScreen = AddScreen(second, "Home");
        repository.Applications.AddRange(new[] { first, second });

        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.ListControls("missing"))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.UnknownApplication));
        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.ListControls(first.ApplicationId, "missing-screen"))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.UnknownScreen));
        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.ListControls(first.ApplicationId, secondScreen.ScreenId))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.ScreenBelongsToAnotherApplication));
        Assert.That(Assert.Throws<RepositoryQueryException>(() => repository.Service.GetControl(first.ApplicationId, "missing-control"))!.Code,
            Is.EqualTo(RepositoryQueryErrorCode.UnknownControl));
    }

    [Test]
    public void ReadsSavedChangesOnTheNextQueryWithoutAnInventoryCache()
    {
        var repository = CreateRepository();
        var application = CreateApplication("Before");
        AddScreen(application, "Home");
        repository.Applications.Add(application);
        Assert.That(repository.Service.GetApplication(application.ApplicationId).Application.Name, Is.EqualTo("Before"));

        var changedApplication = new WebApplication
        {
            ApplicationId = application.ApplicationId,
            ApplicationName = "After",
            TargetUri = new Uri("https://saved.example/updated")
        };
        var savedDescription = new ApplicationDescription(changedApplication)
        {
            ApplicationType = application.ApplicationType,
            SupportedPlatforms = application.SupportedPlatforms.ToArray()
        };
        foreach (var screen in application.Screens)
        {
            var savedScreen = new ApplicationScreen { ScreenId = screen.ScreenId, ScreenName = screen.ScreenName };
            savedScreen.AvailableControls.AddRange(screen.AvailableControls);
            savedDescription.Screens.Add(savedScreen);
        }
        repository.Applications[0] = savedDescription;
        var nextRead = repository.Service.GetApplication(application.ApplicationId);
        Assert.That(nextRead.Application.Name, Is.EqualTo("After"));
        Assert.That(nextRead.Settings.GetProperty("TargetUri").GetString(), Is.EqualTo("https://saved.example/updated"));
    }

    private static TestRepository CreateRepository()
    {
        var dataManager = Substitute.For<IApplicationDataManager>();
        var applications = new List<ApplicationDescription>();
        var versions = new Dictionary<(string ApplicationId, string ControlId), List<ControlDescription>>();
        dataManager.GetAllApplications().Returns(_ => applications.ToArray());
        dataManager.GetSavedApplication(Arg.Any<string>()).Returns(call => applications.FirstOrDefault(application =>
            !application.IsDeleted && string.Equals(application.ApplicationId, call.ArgAt<string>(0), StringComparison.Ordinal)));
        dataManager.GetAllVersionsOfControl(Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
        {
            var key = (call.ArgAt<string>(0), call.ArgAt<string>(1));
            return versions.TryGetValue(key, out var found) ? found.ToArray() : Array.Empty<ControlDescription>();
        });

        var typeProvider = Substitute.For<ITypeProvider>();
        typeProvider.GetKnownTypes().Returns(new List<Type>
        {
            typeof(WebApplication),
            typeof(Pixel.Automation.Web.Selenium.Components.WebApplication),
            typeof(WinApplication),
            typeof(ApplicationSchemaServiceFixture.SyntheticApplication)
        });
        var registry = new ApplicationTypeRegistry(typeProvider);
        var schemaService = new ApplicationSchemaService(registry);
        var service = new ApplicationRepositoryQueryService(dataManager, registry, schemaService);
        return new TestRepository(service, applications, versions, dataManager, schemaService);
    }

    private sealed class TestJsonSerializer : ISerializer
    {
        private static readonly JsonSerializerSettings Settings = new() { TypeNameHandling = TypeNameHandling.Auto };
        public Exception? DeserializeException { get; set; }

        public void Serialize<T>(string path, T model, List<Type>? knownTypes = null) =>
            File.WriteAllText(path, JsonConvert.SerializeObject(model, Formatting.Indented, Settings));

        public string Serialize<T>(T model, List<Type>? knownTypes = null) =>
            JsonConvert.SerializeObject(model, Formatting.Indented, Settings);

        public T Deserialize<T>(string path, List<Type>? knownTypes = null) where T : new()
        {
            if (DeserializeException != null) throw DeserializeException;
            return JsonConvert.DeserializeObject<T>(File.ReadAllText(path), Settings)!;
        }

        public T DeserializeContent<T>(string content, List<Type>? knownTypes = null) where T : new() =>
            JsonConvert.DeserializeObject<T>(content, Settings)!;
    }

    private static ApplicationDescription CreateApplication(string name)
    {
        var application = new WebApplication { ApplicationName = name };
        return new ApplicationDescription(application)
        {
            ApplicationType = application.GetType().Name,
            SupportedPlatforms = new[] { "WINDOWS", "LINUX", "OSX" }
        };
    }

    private static ApplicationScreen AddScreen(ApplicationDescription application, string name)
    {
        var screen = new ApplicationScreen(name);
        application.Screens.Add(screen);
        return screen;
    }

    private static ControlDescription AddControl(TestRepository repository, ApplicationDescription application,
        ApplicationScreen screen, string name, string identifier, Version version, bool isDeleted = false, string? controlId = null)
    {
        var identity = new WebControlIdentity { ApplicationId = application.ApplicationId, Identifier = identifier };
        var control = new ControlDescription(identity)
        {
            ApplicationId = application.ApplicationId,
            ControlId = controlId ?? Guid.NewGuid().ToString(),
            ControlName = name,
            GroupName = "Default",
            Version = version,
            IsDeleted = isDeleted
        };
        if (!screen.AvailableControls.Contains(control.ControlId, StringComparer.Ordinal))
            screen.AvailableControls.Add(control.ControlId);
        var key = (application.ApplicationId, control.ControlId);
        if (!repository.Versions.TryGetValue(key, out var revisions))
            repository.Versions[key] = revisions = new List<ControlDescription>();
        revisions.Add(control);
        return control;
    }

    private static ApplicationDescription CreateSyntheticApplication(string name)
    {
        var application = new ApplicationSchemaServiceFixture.SyntheticApplication { ApplicationName = name };
        return new ApplicationDescription(application)
        {
            ApplicationType = application.GetType().Name,
            SupportedPlatforms = new[] { "WINDOWS" }
        };
    }

    private static ControlDescription AddIdentityControl(TestRepository repository, ApplicationDescription application,
        ApplicationScreen screen, string name, IControlIdentity identity, Version version)
    {
        identity.ApplicationId = application.ApplicationId;
        var control = new ControlDescription(identity)
        {
            ApplicationId = application.ApplicationId,
            ControlId = Guid.NewGuid().ToString(),
            ControlName = name,
            GroupName = "Default",
            Version = version
        };
        screen.AvailableControls.Add(control.ControlId);
        repository.Versions[(application.ApplicationId, control.ControlId)] = new List<ControlDescription> { control };
        return control;
    }

    private sealed record TestRepository(ApplicationRepositoryQueryService Service,
        List<ApplicationDescription> Applications, Dictionary<(string ApplicationId, string ControlId), List<ControlDescription>> Versions,
        IApplicationDataManager DataManager, ApplicationSchemaService SchemaService);
}
