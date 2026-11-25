#nullable enable
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.UIA.Components;
using Pixel.Automation.Web.Playwright.Components;
using Pixel.Persistence.Services.Client;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using System.Text.Json;

namespace Pixel.Automation.Applications.Tests;

public sealed class ProjectionFailureApplication : Pixel.Automation.Core.Application
{
    [DataMember]
    public string BrokenSetting
    {
        get => throw new InvalidOperationException("Synthetic settings projection failure.");
        set { }
    }
}

[TestFixture]
public sealed class ApplicationCreationServiceFixture
{
    [Test]
    public async Task CreatesPlaywrightAndWindowsApplicationsWithSettingsAndOneHomeScreen()
    {
        var setup = CreateServices();
        var playwrightKey = ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication));
        var playwright = await setup.Service.CreateAsync(playwrightKey, "Shop", ParseJson("""
            { "TargetUri": "https://example.com/shop", "PreferredBrowser": "Chrome" }
            """));
        var windowsKey = ApplicationTypeRegistry.GetTypeKey(typeof(WinApplication));
        var windows = await setup.Service.CreateAsync(windowsKey, "Desktop", ParseJson("""
            {
              "ExecutablePath": "C:\\Demo\\app.exe",
              "WorkingDirectory": "C:\\Demo",
              "WindowStyle": "Normal",
              "UseShellExecute": false,
              "LaunchArguments": "--safe"
            }
            """));

        Assert.That(playwright.Application.ApplicationId, Is.Not.EqualTo(windows.Application.ApplicationId));
        Assert.That(playwright.Application.ApplicationName, Is.EqualTo("Shop"));
        Assert.That(playwright.Application.SupportedPlatforms, Is.EquivalentTo(new[] { "WINDOWS", "LINUX", "OSX" }));
        Assert.That(playwright.Application.Screens.Select(screen => screen.ScreenName), Is.EqualTo(new[] { "Home" }));
        Assert.That(playwright.HomeScreenId, Is.EqualTo(playwright.Application.Screens.Single().ScreenId));
        Assert.That(playwright.Settings.GetProperty("TargetUri").GetString(), Is.EqualTo("https://example.com/shop"));
        Assert.That(playwright.Settings.GetProperty("PreferredBrowser").GetString(), Is.EqualTo("Chrome"));

        Assert.That(windows.Application.SupportedPlatforms, Is.EquivalentTo(new[] { "WINDOWS" }));
        Assert.That(windows.Application.Screens.Select(screen => screen.ScreenName), Is.EqualTo(new[] { "Home" }));
        Assert.That(windows.HomeScreenId, Is.EqualTo(windows.Application.Screens.Single().ScreenId));
        Assert.That(windows.Settings.GetProperty("ExecutablePath").GetString(), Is.EqualTo("C:\\Demo\\app.exe"));
        Assert.That(setup.SavedApplications.Select(application => application.ApplicationId),
            Is.EquivalentTo(new[] { playwright.Application.ApplicationId, windows.Application.ApplicationId }));
    }

    [Test]
    public async Task UnknownTypesAndInvalidSettingsDoNotPersistApplications()
    {
        var setup = CreateServices();
        var unknown = await Assert.ThrowsAsync<ApplicationCreationException>(async () =>
            await setup.Service.CreateAsync("missing:Application", "Unknown"));
        Assert.That(unknown!.Code, Is.EqualTo("UnknownApplicationType"));

        var invalidSettings = await Assert.ThrowsAsync<ApplicationCreationException>(async () =>
            await setup.Service.CreateAsync(ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication)), "Invalid",
                ParseJson("""{ "TargetUri": 17 }""")));
        Assert.That(invalidSettings!.Code, Is.EqualTo("InvalidApplicationSettings"));
        Assert.That(setup.SavedApplications, Is.Empty);
        await setup.DataManager.DidNotReceive().AddApplicationAsync(Arg.Any<ApplicationDescription>());
    }

    [TestCase("{\"TargetUri\":\"invalid\",\"TargetUri\":\"https://example.test\"}", "TargetUri")]
    [TestCase("{\"TargetUri\":{\"scheme\":\"https\",\"scheme\":\"http\"}}", "scheme")]
    public async Task DuplicateSettingsAreReportedAndDoNotPersistApplications(string json, string duplicateProperty)
    {
        var setup = CreateServices();

        var exception = await Assert.ThrowsAsync<ApplicationCreationException>(async () =>
            await setup.Service.CreateAsync(ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication)), "Duplicate",
                ParseJson(json)));

        Assert.That(exception!.Code, Is.EqualTo("InvalidApplicationSettings"));
        Assert.That(exception.Message, Does.Contain($"Duplicate JSON property '{duplicateProperty}'"));
        await setup.DataManager.DidNotReceive().AddApplicationAsync(Arg.Any<ApplicationDescription>());
        Assert.That(setup.SavedApplications, Is.Empty);
    }

    [Test]
    public async Task ReportsTheAssignedIdAndReconcilesAPartialPersistenceFailure()
    {
        var setup = CreateServices();
        setup.DataManager.AddApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            setup.SavedApplications.Add(call.Arg<ApplicationDescription>());
            return Task.FromException(new IOException("Local cache write failed after remote create."));
        });

        var exception = await Assert.ThrowsAsync<ApplicationCreationException>(async () =>
            await setup.Service.CreateAsync(ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication)), "Partial"));

        Assert.That(exception!.Code, Is.EqualTo("ApplicationPersistenceFailed"));
        Assert.That(exception.TargetId, Is.EqualTo(setup.SavedApplications.Single().ApplicationId));
        Assert.That(exception.Message, Does.Contain("reconciliation found it saved"));
        await setup.DataManager.Received(1).GetApplicationForReconciliationAsync(exception.TargetId!);
    }

    [Test]
    public async Task SettingsProjectionFailureHappensBeforePersistence()
    {
        var dataManager = Substitute.For<IApplicationDataManager>();
        var provider = Substitute.For<ITypeProvider>();
        provider.GetKnownTypes().Returns(new List<Type> { typeof(ProjectionFailureApplication) });
        var registry = new ApplicationTypeRegistry(provider);
        var service = new ApplicationCreationService(registry, new ApplicationSchemaService(registry), dataManager);

        var exception = await Assert.ThrowsAsync<ApplicationCreationException>(async () =>
            await service.CreateAsync(ApplicationTypeRegistry.GetTypeKey(typeof(ProjectionFailureApplication)), "Broken"));

        Assert.That(exception!.Code, Is.EqualTo("ApplicationCreationFailed"));
        await dataManager.DidNotReceive().AddApplicationAsync(Arg.Any<ApplicationDescription>());
    }

    private static TestServices CreateServices()
    {
        var savedApplications = new List<ApplicationDescription>();
        var dataManager = Substitute.For<IApplicationDataManager>();
        dataManager.GetAllApplications().Returns(_ => savedApplications.ToArray());
        dataManager.GetSavedApplication(Arg.Any<string>()).Returns(call => savedApplications.FirstOrDefault(application =>
            !application.IsDeleted && string.Equals(application.ApplicationId, call.ArgAt<string>(0), StringComparison.Ordinal)));
        dataManager.AddApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            savedApplications.Add(call.Arg<ApplicationDescription>());
            return Task.CompletedTask;
        });
        dataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
            Task.FromResult(savedApplications.SingleOrDefault(application => application.ApplicationId == call.Arg<string>())));

        var typeProvider = Substitute.For<ITypeProvider>();
        typeProvider.GetKnownTypes().Returns(new List<Type> { typeof(WebApplication), typeof(WinApplication) });
        var registry = new ApplicationTypeRegistry(typeProvider);
        var schemaService = new ApplicationSchemaService(registry);
        return new TestServices(new ApplicationCreationService(registry, schemaService, dataManager), dataManager, savedApplications);
    }

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed record TestServices(ApplicationCreationService Service, IApplicationDataManager DataManager,
        List<ApplicationDescription> SavedApplications);
}
