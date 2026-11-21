using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Web.Playwright.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
public class ApplicationTypeRegistryFixture
{
    [Test]
    public void DiscoversInstalledConcreteApplicationsWithPublicParameterlessConstructorsWithoutInstantiatingThem()
    {
        ThrowingConstructorApplication.ConstructorCalls = 0;
        ThrowingConstructorApplication.GetterCalls = 0;
        var registry = CreateRegistry(typeof(AbstractApplication), typeof(NoPublicConstructorApplication), typeof(ThrowingConstructorApplication));

        Assert.That(registry.Applications.Select(x => x.ApplicationType), Is.EquivalentTo(new[] { typeof(ThrowingConstructorApplication) }));
        Assert.That(ThrowingConstructorApplication.ConstructorCalls, Is.Zero);
        Assert.That(ThrowingConstructorApplication.GetterCalls, Is.Zero);
        Assert.That(registry.Resolve(ApplicationTypeRegistry.GetTypeKey(typeof(ThrowingConstructorApplication))).ApplicationType,
            Is.EqualTo(typeof(ThrowingConstructorApplication)));
    }

    [Test]
    public void SeleniumAndPlaywrightReceiveDistinctStableKeysAndPreserveMetadata()
    {
        var playwrightType = typeof(Pixel.Automation.Web.Playwright.Components.WebApplication);
        var seleniumType = typeof(Pixel.Automation.Web.Selenium.Components.WebApplication);
        var registry = CreateRegistry(playwrightType, seleniumType);

        var playwright = registry.Resolve(ApplicationTypeRegistry.GetTypeKey(playwrightType));
        var selenium = registry.Resolve(ApplicationTypeRegistry.GetTypeKey(seleniumType));
        Assert.That(playwright.TypeKey, Is.Not.EqualTo(selenium.TypeKey));
        Assert.That(playwright.TypeKey, Does.Contain(playwrightType.Assembly.GetName().Name));
        Assert.That(playwright.TypeKey, Does.Contain(playwrightType.FullName));
        Assert.That(playwright.DisplayName, Is.EqualTo("Browser Playwright"));
        Assert.That(playwright.Description, Is.EqualTo("Browser based web applications using Playwright"));
        Assert.That(playwright.SupportedPlatforms, Is.EqualTo(new[] { "WINDOWS", "LINUX", "OSX" }));
        Assert.That(selenium.DisplayName, Is.EqualTo("Browser Selenium"));
        Assert.That(selenium.Description, Is.EqualTo("Browser based web applications using Selenium"));
        Assert.That(selenium.SupportedPlatforms, Is.EqualTo(new[] { "WINDOWS", "LINUX", "OSX" }));
    }

    [Test]
    public void UnknownKeysAreReportedExplicitly()
    {
        var registry = CreateRegistry(typeof(Pixel.Automation.Web.Playwright.Components.WebApplication));

        Assert.That(registry.TryResolve("unknown:key", out _), Is.False);
        Assert.Throws<KeyNotFoundException>(() => registry.Resolve("unknown:key"));
    }

    private static ApplicationTypeRegistry CreateRegistry(params Type[] types)
    {
        var provider = Substitute.For<ITypeProvider>();
        provider.GetKnownTypes().Returns(types.ToList());
        return new ApplicationTypeRegistry(provider);
    }

    public abstract class AbstractApplication : Pixel.Automation.Core.Application { }

    public class NoPublicConstructorApplication : Pixel.Automation.Core.Application
    {
        private NoPublicConstructorApplication() { }
    }

    public class ThrowingConstructorApplication : Pixel.Automation.Core.Application
    {
        public static int ConstructorCalls { get; set; }
        public static int GetterCalls { get; set; }

        public ThrowingConstructorApplication()
        {
            ConstructorCalls++;
            throw new InvalidOperationException("Discovery must not construct application types.");
        }

        public string InstanceValue
        {
            get
            {
                GetterCalls++;
                return string.Empty;
            }
            set { }
        }
    }
}
