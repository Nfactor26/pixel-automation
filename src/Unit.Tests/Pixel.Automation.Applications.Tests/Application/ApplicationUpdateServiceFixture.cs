#nullable enable
using Newtonsoft.Json;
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
using System.Linq;
using System.IO;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace Pixel.Automation.Applications.Tests;

[TestFixture]
public sealed class ApplicationUpdateServiceFixture
{
    [Test]
    public async Task TargetUriPatchPreservesOtherSettingsAndScreenMembership()
    {
        var setup = CreateServices(new WebApplication
        {
            ApplicationName = "Shop",
            TargetUri = new Uri("https://before.example"),
            PreferredBrowser = Pixel.Automation.Web.Common.Browsers.Chrome
        });
        var original = setup.Application;
        var revision = await setup.Service.GetRevisionAsync(original.ApplicationId);

        var result = await setup.Service.UpdateAsync(original.ApplicationId, revision,
            settingsPatch: ParseJson("""{"TargetUri":"https://after.example"}"""));

        var updated = (WebApplication)result.Application.ApplicationDetails;
        Assert.That(updated.TargetUri, Is.EqualTo(new Uri("https://after.example")));
        Assert.That(updated.PreferredBrowser, Is.EqualTo(Pixel.Automation.Web.Common.Browsers.Chrome));
        var readback = setup.Queries.GetApplication(result.ApplicationId);
        Assert.That(readback.Settings.GetProperty("TargetUri").GetString(), Is.EqualTo("https://after.example"));
        Assert.That(readback.Settings.GetProperty("PreferredBrowser").GetString(), Is.EqualTo("Chrome"));
        Assert.That(result.Application.ApplicationId, Is.EqualTo(original.ApplicationId));
        Assert.That(result.Application.Screens.Select(screen => screen.ScreenId), Is.EqualTo(original.Screens.Select(screen => screen.ScreenId)));
        Assert.That(result.Application.Screens.Single().AvailableControls, Is.EqualTo(new[] { "control-1" }));
        Assert.That(((WebApplication)original.ApplicationDetails).TargetUri, Is.EqualTo(new Uri("https://before.example")));
        Assert.That(result.Revision, Is.Not.EqualTo(revision));
    }

    [Test]
    public async Task WindowsSettingsCanBeUpdatedAndReadBack()
    {
        var setup = CreateServices(new WinApplication { ApplicationName = "Desktop", ExecutablePath = "C:\\old.exe" });
        var result = await setup.Service.UpdateAsync(setup.Application.ApplicationId,
            await setup.Service.GetRevisionAsync(setup.Application.ApplicationId),
            settingsPatch: ParseJson("""{"ExecutablePath":"C:\\new.exe"}"""));

        Assert.That(((WinApplication)result.Application.ApplicationDetails).ExecutablePath, Is.EqualTo("C:\\new.exe"));
        Assert.That(setup.Queries.GetApplication(result.ApplicationId).Settings.GetProperty("ExecutablePath").GetString(),
            Is.EqualTo("C:\\new.exe"));
    }

    [Test]
    public async Task InvalidPatchDoesNotPersistAnyFields()
    {
        var setup = CreateServices(new WebApplication { ApplicationName = "Shop" });

        var exception = await Assert.ThrowsAsync<ApplicationUpdateException>(async () =>
            await setup.Service.UpdateAsync(setup.Application.ApplicationId,
                await setup.Service.GetRevisionAsync(setup.Application.ApplicationId), "Changed",
                ParseJson("""{"TargetUri":"not a uri","Unknown":"value"}""")));

        Assert.That(exception!.Code, Is.EqualTo("InvalidApplicationPatch"));
        await setup.DataManager.DidNotReceive().UpdateApplicationAsync(Arg.Any<ApplicationDescription>());
        Assert.That(setup.Application.ApplicationName, Is.EqualTo("Shop"));
    }

    [Test]
    public async Task ConcurrentUpdatesUsingOneRevisionAllowOnlyOneSave()
    {
        var setup = CreateServices(new WebApplication { ApplicationName = "Shop" });
        var revision = await setup.Service.GetRevisionAsync(setup.Application.ApplicationId);

        var outcomes = await Task.WhenAll(
            CaptureAsync(() => setup.Service.UpdateAsync(setup.Application.ApplicationId, revision, "First")),
            CaptureAsync(() => setup.Service.UpdateAsync(setup.Application.ApplicationId, revision, "Second")));

        Assert.That(outcomes.Count(outcome => outcome.Result != null), Is.EqualTo(1));
        Assert.That(outcomes.Count(outcome => outcome.Exception?.Code == "ApplicationRevisionConflict"), Is.EqualTo(1));
        await setup.DataManager.Received(1).UpdateApplicationAsync(Arg.Any<ApplicationDescription>());
    }

    [Test]
    public async Task PersistenceFailureReportsTheAffectedApplicationId()
    {
        var setup = CreateServices(new WebApplication { ApplicationName = "Shop" });
        setup.DataManager.UpdateApplicationAsync(Arg.Any<ApplicationDescription>())
            .Returns<Task>(_ => throw new IOException("Synthetic persistence failure."));

        var failure = await Assert.ThrowsAsync<ApplicationUpdateException>(async () =>
            await setup.Service.UpdateAsync(setup.Application.ApplicationId,
                await setup.Service.GetRevisionAsync(setup.Application.ApplicationId), "Renamed"));

        Assert.That(failure!.Code, Is.EqualTo("ApplicationPersistenceFailed"));
        Assert.That(failure.TargetId, Is.EqualTo(setup.Application.ApplicationId));
    }

    [Test]
    public async Task DraftIsDetachedAndCapturesTheCurrentRevision()
    {
        var setup = CreateServices(new WebApplication { ApplicationName = "Shop", TargetUri = new Uri("https://saved.example") });
        var draft = await setup.Service.GetDraftAsync(setup.Application.ApplicationId);
        ((WebApplication)draft.Application.ApplicationDetails).TargetUri = new Uri("https://draft.example");

        Assert.That(draft.Application, Is.Not.SameAs(setup.Application));
        Assert.That(((WebApplication)setup.Application.ApplicationDetails).TargetUri, Is.EqualTo(new Uri("https://saved.example")));
        Assert.That(draft.Revision, Is.EqualTo(await setup.Service.GetRevisionAsync(setup.Application.ApplicationId)));
    }

    [Test]
    public async Task SavingDraftUsesTheSameRevisionCheckedSettingsUpdate()
    {
        var setup = CreateServices(new WebApplication
        {
            ApplicationName = "Shop",
            TargetUri = new Uri("https://before.example"),
            PreferredBrowser = Pixel.Automation.Web.Common.Browsers.Chrome
        });
        var draft = await setup.Service.GetDraftAsync(setup.Application.ApplicationId);
        ((WebApplication)draft.Application.ApplicationDetails).TargetUri = new Uri("https://grid.example");

        var result = await setup.Service.SaveDraftAsync(setup.Application.ApplicationId, draft.Revision, draft.Application);

        var saved = (WebApplication)result.Application.ApplicationDetails;
        Assert.That(saved.TargetUri, Is.EqualTo(new Uri("https://grid.example")));
        Assert.That(saved.PreferredBrowser, Is.EqualTo(Pixel.Automation.Web.Common.Browsers.Chrome));
        Assert.That(setup.SavedApplications.Single().ApplicationName, Is.EqualTo("Shop"));
        Assert.That(result.Settings.GetProperty("TargetUri").GetString(), Is.EqualTo("https://grid.example"));
    }

    [Test]
    public async Task DraftOpenedBeforeAnotherUpdateCannotOverwriteTheNewerCommit()
    {
        var setup = CreateServices(new WebApplication
        {
            ApplicationName = "Shop",
            TargetUri = new Uri("https://saved.example"),
            PreferredBrowser = Pixel.Automation.Web.Common.Browsers.Chrome
        });
        var draft = await setup.Service.GetDraftAsync(setup.Application.ApplicationId);
        ((WebApplication)draft.Application.ApplicationDetails).TargetUri = new Uri("https://grid.example");
        await setup.Service.UpdateAsync(setup.Application.ApplicationId, draft.Revision,
            settingsPatch: ParseJson("""{"TargetUri":"https://mcp.example"}"""));
        var stale = await Assert.ThrowsAsync<ApplicationUpdateException>(async () =>
            await setup.Service.SaveDraftAsync(setup.Application.ApplicationId, draft.Revision, draft.Application));

        Assert.That(stale!.Code, Is.EqualTo("ApplicationRevisionConflict"));
        Assert.That(setup.Queries.GetApplication(setup.Application.ApplicationId).Settings.GetProperty("TargetUri").GetString(),
            Is.EqualTo("https://mcp.example"));
    }

    [Test]
    public async Task SettingsUpdateAndDesignerMembershipWriteKeepBothChanges()
    {
        var setup = CreateServices(new WebApplication
        {
            ApplicationName = "Shop",
            TargetUri = new Uri("https://before.example")
        });
        var revision = await setup.Service.GetRevisionAsync(setup.Application.ApplicationId);
        var persistenceEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowPersistence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var membershipWriteEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.DataManager.UpdateApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(async call =>
        {
            persistenceEntered.SetResult();
            await allowPersistence.Task;
            setup.SavedApplications[0] = call.Arg<ApplicationDescription>();
        });

        var settingsUpdate = setup.Service.UpdateAsync(setup.Application.ApplicationId, revision,
            settingsPatch: ParseJson("""{"TargetUri":"https://after.example"}"""));
        await persistenceEntered.Task;

        setup.DataManager.UpdateApplicationDocumentAsync(setup.Application.ApplicationId,
            Arg.Any<Action<ApplicationDescription>>()).Returns(call =>
        {
            var applicationId = call.Arg<string>();
            var applyMembership = call.Arg<Action<ApplicationDescription>>();
            return setup.WriteCoordinator.ExecuteAsync(applicationId, () =>
            {
                membershipWriteEntered.SetResult();
                applyMembership(setup.SavedApplications.Single());
                return Task.CompletedTask;
            });
        });
        var membershipWrite = setup.DataManager.UpdateApplicationDocumentAsync(setup.Application.ApplicationId,
            current => current.Screens.Single().AvailableControls.Add("control-after-update"));
        Assert.That(membershipWriteEntered.Task.IsCompleted, Is.False,
            "The membership write must wait while the update holds the application coordinator.");

        allowPersistence.SetResult();
        await Task.WhenAll(settingsUpdate, membershipWrite);

        var committed = setup.SavedApplications.Single();
        Assert.That(((WebApplication)committed.ApplicationDetails).TargetUri, Is.EqualTo(new Uri("https://after.example")));
        Assert.That(committed.Screens.Single().AvailableControls, Does.Contain("control-after-update"));
    }

    [Test]
    public async Task DraftReadWaitsForSameApplicationWriteAndCapturesCommittedState()
    {
        var setup = CreateServices(new WebApplication
        {
            ApplicationName = "Shop",
            TargetUri = new Uri("https://before.example")
        });
        var initialRevision = await setup.Service.GetRevisionAsync(setup.Application.ApplicationId);
        var writeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowWriteToCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var heldWrite = setup.WriteCoordinator.ExecuteAsync(setup.Application.ApplicationId, async () =>
        {
            writeEntered.SetResult();
            await allowWriteToCommit.Task;
            await setup.Service.UpdateAsync(setup.Application.ApplicationId, initialRevision,
                settingsPatch: ParseJson("""{"TargetUri":"https://committed.example"}"""));
        });
        await writeEntered.Task;

        var draftRead = setup.Service.GetDraftAsync(setup.Application.ApplicationId);
        Assert.That(draftRead.IsCompleted, Is.False, "The edit read must wait for the active same-application write.");

        allowWriteToCommit.SetResult();
        await heldWrite;
        var draft = await draftRead;

        Assert.That(((WebApplication)draft.Application.ApplicationDetails).TargetUri,
            Is.EqualTo(new Uri("https://committed.example")));
        Assert.That(draft.Revision, Is.EqualTo(await setup.Service.GetRevisionAsync(setup.Application.ApplicationId)));
    }

    private static async Task<UpdateOutcome> CaptureAsync(Func<Task<ApplicationUpdateResult>> update)
    {
        try { return new UpdateOutcome(await update(), null); }
        catch (ApplicationUpdateException exception) { return new UpdateOutcome(null, exception); }
    }

    private static TestServices CreateServices(IApplication application)
    {
        var home = new ApplicationScreen("Home");
        home.AvailableControls.Add("control-1");
        var saved = new ApplicationDescription(application)
        {
            ApplicationType = application.GetType().Name,
            SupportedPlatforms = new[] { "WINDOWS", "LINUX", "OSX" }
        };
        saved.Screens.Add(home);
        var applications = new List<ApplicationDescription> { saved };
        var dataManager = Substitute.For<IApplicationDataManager>();
        dataManager.GetAllApplications().Returns(_ => applications.ToArray());
        dataManager.GetSavedApplication(Arg.Any<string>()).Returns(call => applications.FirstOrDefault(application =>
            !application.IsDeleted && string.Equals(application.ApplicationId, call.ArgAt<string>(0), StringComparison.Ordinal)));
        dataManager.UpdateApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            var updated = call.Arg<ApplicationDescription>();
            applications[0] = updated;
            return Task.CompletedTask;
        });
        var provider = Substitute.For<ITypeProvider>();
        provider.GetKnownTypes().Returns(new List<Type> { typeof(WebApplication), typeof(WinApplication) });
        var registry = new ApplicationTypeRegistry(provider);
        var coordinator = new ApplicationWriteCoordinator();
        var schema = new ApplicationSchemaService(registry);
        var query = new ApplicationRepositoryQueryService(dataManager, registry, schema);
        var service = new ApplicationUpdateService(dataManager, registry, schema, new FixtureSerializer(), coordinator);
        return new TestServices(service, query, schema, dataManager, saved, coordinator, applications);
    }

    private static JsonElement ParseJson(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    private sealed record UpdateOutcome(ApplicationUpdateResult? Result, ApplicationUpdateException? Exception);
    private sealed record TestServices(ApplicationUpdateService Service, ApplicationRepositoryQueryService Queries,
        ApplicationSchemaService Schema, IApplicationDataManager DataManager, ApplicationDescription Application,
        IApplicationWriteCoordinator WriteCoordinator, List<ApplicationDescription> SavedApplications);

    private sealed class FixtureSerializer : ISerializer
    {
        private readonly JsonSerializerSettings settings = new() { TypeNameHandling = TypeNameHandling.Auto };
        public string Serialize<T>(T model, List<Type>? knownTypes = null) => JsonConvert.SerializeObject(model, settings);
        public T DeserializeContent<T>(string content, List<Type>? knownTypes = null) where T : new() =>
            JsonConvert.DeserializeObject<T>(content, settings)!;
        public void Serialize<T>(string path, T model, List<Type>? knownTypes = null) => throw new NotSupportedException();
        public T Deserialize<T>(string path, List<Type>? knownTypes = null) where T : new() => throw new NotSupportedException();
    }
}
