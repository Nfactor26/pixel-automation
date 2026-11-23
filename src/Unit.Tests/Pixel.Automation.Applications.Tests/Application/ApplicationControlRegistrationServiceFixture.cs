#nullable enable
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Persistence.Services.Client;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Automation.Applications.Tests;

[TestFixture]
public sealed class ApplicationControlRegistrationServiceFixture
{
    [Test]
    public async Task RegistrationPersistsPreparedImageAndSetsApplicationIdAcrossIdentityChain()
    {
        var application = CreateApplication();
        var rootIdentity = new ImageTestIdentity { ApplicationId = "wrong-root" };
        rootIdentity.Next = new ImageTestIdentity { ApplicationId = "wrong-child" };
        var control = new ControlDescription(rootIdentity)
        {
            ControlName = "Captured button",
            Version = new Version(1, 0)
        };
        var imageMetadata = new ImageDescription { ScreenWidth = 1920, ScreenHeight = 1080 };
        rootIdentity.AddImage(imageMetadata);
        var dataManager = CreateManager(application);
        dataManager.AddOrUpdateControlImageAsync(control, Arg.Any<Stream>()).Returns("images/control.png");
        dataManager.GetAllVersionsOfControl(application.ApplicationId, control.ControlId).Returns(new[] { control });
        dataManager.AddControlToScreenAsync(control, application.Screens[0].ScreenId).Returns(_ =>
        {
            application.Screens[0].AvailableControls.Add(control.ControlId);
            return Task.CompletedTask;
        });
        using var image = new MemoryStream(new byte[] { 1, 2, 3 });
        var service = new ApplicationControlRegistrationService(dataManager, new ApplicationWriteCoordinator());

        var result = await service.RegisterAsync(application.ApplicationId, application.Screens[0].ScreenId, control, image);

        Assert.That(result.ControlId, Is.EqualTo(control.ControlId));
        Assert.That(result.ScreenId, Is.EqualTo(application.Screens[0].ScreenId));
        Assert.That(result.Version, Is.EqualTo(new Version(1, 0)));
        Assert.That(control.ControlName, Is.EqualTo("Captured button"));
        Assert.That(control.ControlImage, Is.EqualTo("images/control.png"));
        Assert.That(rootIdentity.ApplicationId, Is.EqualTo(application.ApplicationId));
        Assert.That(rootIdentity.Next.ApplicationId, Is.EqualTo(application.ApplicationId));
        Assert.That(imageMetadata.ControlImage, Is.EqualTo("images/control.png"));
        Assert.That(result.SavedControl, Is.SameAs(control));
        await dataManager.Received(1).AddOrUpdateControlImageAsync(control, image);
        await dataManager.Received(1).AddControlToScreenAsync(control, application.Screens[0].ScreenId);
    }

    [Test]
    public async Task RegistrationRejectsScreenOutsideTheRequestedApplicationBeforeWriting()
    {
        var application = CreateApplication();
        var dataManager = CreateManager(application);
        var service = new ApplicationControlRegistrationService(dataManager, new ApplicationWriteCoordinator());
        var control = CreateControl();

        var exception = await Assert.ThrowsAsync<ApplicationControlRegistrationException>(async () =>
            await service.RegisterAsync(application.ApplicationId, "another-app-screen", control));

        Assert.That(exception!.Code, Is.EqualTo("UnknownScreen"));
        Assert.That(exception.ControlId, Is.EqualTo(control.ControlId));
        await dataManager.DidNotReceive().AddControlToScreenAsync(Arg.Any<ControlDescription>(), Arg.Any<string>());
    }

    private static IApplicationDataManager CreateManager(ApplicationDescription application)
    {
        var dataManager = Substitute.For<IApplicationDataManager>();
        dataManager.GetApplicationForReconciliationAsync(application.ApplicationId)
            .Returns(Task.FromResult<ApplicationDescription?>(application));
        dataManager.AddControlToScreenAsync(Arg.Any<ControlDescription>(), Arg.Any<string>())
            .Returns(Task.CompletedTask);
        return dataManager;
    }

    private static ApplicationDescription CreateApplication()
    {
        var application = new ApplicationDescription(new RegistrationTestApplication { ApplicationName = "Registration" });
        application.Screens.Add(new ApplicationScreen("Home"));
        return application;
    }

    private static ControlDescription CreateControl() => new(new RegistrationTestIdentity())
    {
        ControlName = "Submit",
        Version = new Version(1, 0)
    };

    private sealed class RegistrationTestApplication : Pixel.Automation.Core.Application { }

    private class RegistrationTestIdentity : Pixel.Automation.Core.Controls.ControlIdentity
    {
        public override object Clone() => new RegistrationTestIdentity { ApplicationId = ApplicationId, Name = Name };
    }

    private sealed class ImageTestIdentity : RegistrationTestIdentity, IImageControlIdentity
    {
        private readonly List<ImageDescription> images = new();
        public BoundingBox BoundingBox { get; set; } = new();
        public void AddImage(ImageDescription imageDescription) => images.Add(imageDescription);
        public void DeleteImage(ImageDescription imageDescription) => images.Remove(imageDescription);
        public IEnumerable<ImageDescription> GetImages() => images;
        public override object Clone()
        {
            var clone = new ImageTestIdentity { ApplicationId = ApplicationId, Name = Name };
            foreach (var image in images)
                clone.AddImage((ImageDescription)image.Clone());
            if (Next != null)
                clone.Next = (IControlIdentity)Next.Clone();
            return clone;
        }
    }
}
