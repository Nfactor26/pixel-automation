#nullable enable
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Models;
using Pixel.Persistence.Services.Client;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Automation.Applications.Tests;

[TestFixture]
public sealed class ApplicationScreenCreationServiceFixture
{
    [TestCase("ab")]
    [TestCase("Checkout 1")]
    [TestCase("écran")]
    [TestCase("Checkout\n")]
    [TestCase("Checkout\r")]
    public async Task InvalidScreenNamesAreRejectedBeforePersistence(string screenName)
    {
        var setup = CreateServices();

        var exception = await Assert.ThrowsAsync<ApplicationScreenCreationException>(async () =>
            await setup.Service.CreateAsync(setup.Application.ApplicationId, screenName));

        Assert.That(exception!.Code, Is.EqualTo("InvalidScreenName"));
        await setup.DataManager.DidNotReceive().AddApplicationScreen(Arg.Any<ApplicationDescription>(), Arg.Any<ApplicationScreen>());
    }

    [Test]
    public async Task DuplicateScreenNamesAreRejectedWithoutCaseSensitivity()
    {
        var setup = CreateServices();

        var exception = await Assert.ThrowsAsync<ApplicationScreenCreationException>(async () =>
            await setup.Service.CreateAsync(setup.Application.ApplicationId, "home"));

        Assert.That(exception!.Code, Is.EqualTo("DuplicateScreenName"));
        await setup.DataManager.DidNotReceive().AddApplicationScreen(Arg.Any<ApplicationDescription>(), Arg.Any<ApplicationScreen>());
    }

    [Test]
    public async Task UnknownApplicationIsReportedExplicitly()
    {
        var setup = CreateServices();

        var exception = await Assert.ThrowsAsync<ApplicationScreenCreationException>(async () =>
            await setup.Service.CreateAsync("missing-application", "Checkout"));

        Assert.That(exception!.Code, Is.EqualTo("UnknownApplication"));
    }

    [Test]
    public async Task ConcurrentDuplicateRequestsPersistOnlyOneScreenMembership()
    {
        var setup = CreateServices();

        var results = await Task.WhenAll(
            CaptureAsync(() => setup.Service.CreateAsync(setup.Application.ApplicationId, "Checkout")),
            CaptureAsync(() => setup.Service.CreateAsync(setup.Application.ApplicationId, "Checkout")));

        Assert.That(results.Count(result => result.Result != null), Is.EqualTo(1));
        Assert.That(results.Count(result => result.Error?.Code == "DuplicateScreenName"), Is.EqualTo(1));
        Assert.That(setup.Application.Screens.Count(screen => screen.ScreenName == "Checkout"), Is.EqualTo(1));
        await setup.DataManager.Received(1).AddApplicationScreen(Arg.Any<ApplicationDescription>(),
            Arg.Is<ApplicationScreen>(screen => screen.ScreenName == "Checkout"));
    }

    [Test]
    public async Task RenameRejectsAnotherScreenNameButAllowsCaseOnlyRename()
    {
        var setup = CreateServices();
        var checkout = new ApplicationScreen("Checkout");
        setup.Application.Screens.Add(checkout);

        var duplicate = await Assert.ThrowsAsync<ApplicationScreenOperationException>(async () =>
            await setup.Service.RenameAsync(setup.Application.ApplicationId, setup.Application.Screens[0].ScreenId, "checkout"));

        Assert.That(duplicate!.Code, Is.EqualTo("DuplicateScreenName"));
        var renamed = await setup.Service.RenameAsync(setup.Application.ApplicationId, checkout.ScreenId, "CHECKOUT");
        Assert.That(renamed.ScreenName, Is.EqualTo("CHECKOUT"));
        Assert.That(checkout.ScreenName, Is.EqualTo("CHECKOUT"));
    }

    [Test]
    public async Task RenameRacingWithAddPersistsOnlyOneMatchingName()
    {
        var setup = CreateServices();
        var home = setup.Application.Screens.Single();
        var results = await Task.WhenAll(
            CaptureRenameAsync(() => setup.Service.RenameAsync(setup.Application.ApplicationId, home.ScreenId, "Checkout")),
            CaptureCreateForRaceAsync(() => setup.Service.CreateAsync(setup.Application.ApplicationId, "Checkout")));

        Assert.That(results.Count(result => result.Succeeded), Is.EqualTo(1));
        Assert.That(results.Count(result => result.Error?.Code == "DuplicateScreenName"), Is.EqualTo(1));
        Assert.That(setup.Application.Screens.Count(screen => screen.ScreenName == "Checkout"), Is.EqualTo(1));
    }

    private static async Task<CapturedResult> CaptureAsync(Func<Task<ApplicationScreenCreationResult>> operation)
    {
        try { return new CapturedResult(await operation(), null); }
        catch (ApplicationScreenCreationException exception) { return new CapturedResult(null, exception); }
    }

    private static async Task<OperationResult> CaptureRenameAsync(Func<Task<ApplicationScreenRenameResult>> operation)
    {
        try { await operation(); return new OperationResult(true, null); }
        catch (ApplicationScreenOperationException exception) { return new OperationResult(false, exception); }
    }

    private static async Task<OperationResult> CaptureCreateForRaceAsync(Func<Task<ApplicationScreenCreationResult>> operation)
    {
        try { await operation(); return new OperationResult(true, null); }
        catch (ApplicationScreenCreationException exception) { return new OperationResult(false, exception); }
    }

    private static TestServices CreateServices()
    {
        var application = new ApplicationDescription(new ScreenTestApplication { ApplicationName = "Screens" });
        application.Screens.Add(new ApplicationScreen("Home"));
        var dataManager = Substitute.For<IApplicationDataManager>();
        dataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
            Task.FromResult(call.Arg<string>() == application.ApplicationId ? application : null));
        dataManager.AddApplicationScreen(Arg.Any<ApplicationDescription>(), Arg.Any<ApplicationScreen>()).Returns(call =>
        {
            application.Screens.Add(call.Arg<ApplicationScreen>());
            return Task.CompletedTask;
        });
        dataManager.RenameApplicationScreen(Arg.Any<ApplicationDescription>(), Arg.Any<ApplicationScreen>(), Arg.Any<string>())
            .Returns(call =>
            {
                var screen = call.Arg<ApplicationScreen>();
                screen.ScreenName = call.ArgAt<string>(2);
                return Task.CompletedTask;
            });

        var service = new ApplicationScreenCreationService(dataManager, new ApplicationWriteCoordinator());
        return new TestServices(service, dataManager, application);
    }

    private sealed record TestServices(ApplicationScreenCreationService Service, IApplicationDataManager DataManager,
        ApplicationDescription Application);

    private sealed record CapturedResult(ApplicationScreenCreationResult? Result, ApplicationScreenCreationException? Error);
    private sealed record OperationResult(bool Succeeded, ApplicationScreenOperationException? Error);

    private sealed class ScreenTestApplication : Pixel.Automation.Core.Application { }
}
