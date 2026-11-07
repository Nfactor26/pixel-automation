using NUnit.Framework;
using Pixel.Automation.Authoring;

namespace Pixel.Automation.Authoring.Tests;

public class ContextDiscoveryTests
{
    [Test] public void RejectsInventoryThatDiffersFromRuntimeApplicationDirectory()
    {
        var home = Path.Combine(Path.GetTempPath(), "pixel-inventory-path-test-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(home, "Applications"));
        Directory.CreateDirectory(Path.Combine(home, "NestedInventory"));
        File.WriteAllText(Path.Combine(home, "appsettings.json"), "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\"}}");
        try
        {
            var error = Assert.Throws<AuthoringException>(() => AuthoringContext.Discover(home, Path.Combine(home, "NestedInventory")));
            Assert.That(error!.Diagnostic.Code, Is.EqualTo("RUNTIME_INVENTORY_PATH"));
            Assert.That(error.Diagnostic.Message, Does.Contain(Path.Combine(home, "Applications")));
        }
        finally { Directory.Delete(home, true); }
    }

    [Test] public void RejectsJunctionToInventoryOutsideWorkspaceDuringDiscovery()
    {
        var home = Path.Combine(Path.GetTempPath(), "pixel-inventory-junction-test-" + Guid.NewGuid());
        var outside = Path.Combine(Path.GetTempPath(), "pixel-inventory-target-" + Guid.NewGuid());
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(home, "appsettings.json"), "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\"}}");
        try
        {
            var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/c mklink /J \"{Path.Combine(home, "Applications")}\" \"{outside}\"")
            { UseShellExecute = false, CreateNoWindow = true });
            process!.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero);
            var error = Assert.Throws<AuthoringException>(() => AuthoringContext.Discover(home, Path.Combine(home, "Applications")));
            Assert.That(error!.Diagnostic.Code, Is.EqualTo("WORKSPACE_LINK_NOT_ALLOWED"));
        }
        finally
        {
            if (Directory.Exists(Path.Combine(home, "Applications"))) Directory.Delete(Path.Combine(home, "Applications"));
            Directory.Delete(home, true);
            Directory.Delete(outside, true);
        }
    }

    [Test] public void DiscoveryDoesNotFollowJunctionBelowApplications()
    {
        var home = Path.Combine(Path.GetTempPath(), "pixel-child-link-test-" + Guid.NewGuid());
        var external = Path.Combine(Path.GetTempPath(), "pixel-child-link-target-" + Guid.NewGuid());
        var appId = Guid.NewGuid().ToString();
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(external);
        Directory.CreateDirectory(Path.Combine(home, "refs"));
        File.WriteAllText(Path.Combine(home, "refs/System.Runtime.dll"), "");
        File.WriteAllText(Path.Combine(home, "appsettings.json"), "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\",\"defaultEditorReferences\":[\"refs/System.Runtime.dll\"]}}");
        foreach (var name in new[] { "Pixel.Automation.IO.Components", "Pixel.Automation.Scripting.Components", "Pixel.Automation.Web.Playwright.Components" })
        {
            var plugin = Path.Combine(home, "Plugins", name);
            Directory.CreateDirectory(plugin);
            File.WriteAllText(Path.Combine(plugin, name + ".dll"), "");
        }
        File.WriteAllText(Path.Combine(home, "Plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll"), "");
        try
        {
            var junction = Path.Combine(home, "Applications", appId);
            Directory.CreateDirectory(Path.GetDirectoryName(junction)!);
            var app = new Pixel.Automation.Web.Playwright.Components.WebApplication { ApplicationName = "external" };
            var appFile = Path.Combine(external, appId + ".app");
            new Pixel.Automation.RunTime.Serialization.JsonSerializer().Serialize(appFile, new Pixel.Automation.Core.Models.ApplicationDescription(app));
            var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{external}\"") { UseShellExecute = false, CreateNoWindow = true });
            process!.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero);
            var context = AuthoringContext.Discover(home, Path.Combine(home, "Applications"));
            Assert.That(context.Applications, Is.Empty);
        }
        finally
        {
            if (Directory.Exists(Path.Combine(home, "Applications", appId))) Directory.Delete(Path.Combine(home, "Applications", appId));
            if (Directory.Exists(Path.Combine(home, "Applications"))) Directory.Delete(Path.Combine(home, "Applications"), true);
            Directory.Delete(home, true);
            Directory.Delete(external, true);
        }
    }

    [Test] public void CatalogDiscoveryRejectsCaptureInExtraSubfolderWithExpectedRuntimePath()
    {
        var home = CreateDiscoveryWorkspace();
        try
        {
            var controlId = Guid.NewGuid().ToString();
            var app = new Pixel.Automation.Web.Playwright.Components.WebApplication { ApplicationName = "misplaced capture test" };
            var appId = app.ApplicationId;
            var appDirectory = Path.Combine(home, "Applications", appId);
            Directory.CreateDirectory(appDirectory);
            new Pixel.Automation.RunTime.Serialization.JsonSerializer().Serialize(
                Path.Combine(appDirectory, appId + ".app"), new Pixel.Automation.Core.Models.ApplicationDescription(app));
            var misplaced = Path.Combine(appDirectory, "Controls", controlId, "1.0", "extra", controlId + ".dat");
            Directory.CreateDirectory(Path.GetDirectoryName(misplaced)!);
            File.WriteAllText(misplaced, $$"""{"ControlId":"{{controlId}}","Version":"1.0","ControlName":"Email"}""");

            var error = Assert.Throws<AuthoringException>(() => AuthoringContext.Discover(home, Path.Combine(home, "Applications")));

            Assert.That(error!.Diagnostic.Code, Is.EqualTo("CAPTURE_PATH_MISMATCH"));
            Assert.That(error.Diagnostic.Message, Does.Contain(Path.Combine(appDirectory, "Controls", controlId, "1.0", controlId + ".dat")));
        }
        finally { Directory.Delete(home, true); }
    }

    [Test] public void CatalogDiscoverySkipsControlsDirectoryJunctionBeforeReadingCaptures()
    {
        var home = CreateDiscoveryWorkspace();
        var external = Path.Combine(Path.GetTempPath(), "pixel-controls-link-target-" + Guid.NewGuid());
        Directory.CreateDirectory(external);
        try
        {
            var controlId = Guid.NewGuid().ToString();
            var app = new Pixel.Automation.Web.Playwright.Components.WebApplication { ApplicationName = "linked controls test" };
            var appId = app.ApplicationId;
            var appDirectory = Path.Combine(home, "Applications", appId);
            Directory.CreateDirectory(appDirectory);
            new Pixel.Automation.RunTime.Serialization.JsonSerializer().Serialize(
                Path.Combine(appDirectory, appId + ".app"), new Pixel.Automation.Core.Models.ApplicationDescription(app));
            File.WriteAllText(Path.Combine(external, controlId + ".dat"), $$"""{"ControlId":"{{controlId}}","Version":"1.0","ControlName":"External"}""");
            var controls = Path.Combine(appDirectory, "Controls");
            var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/c mklink /J \"{controls}\" \"{external}\"") { UseShellExecute = false, CreateNoWindow = true });
            process!.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero);

            var context = AuthoringContext.Discover(home, Path.Combine(home, "Applications"));

            Assert.That(context.Applications, Has.Count.EqualTo(1));
            Assert.That(context.Controls, Is.Empty);
        }
        finally
        {
            var controls = Path.Combine(home, "Applications", Directory.GetDirectories(Path.Combine(home, "Applications")).Select(Path.GetFileName).Single()!, "Controls");
            if (Directory.Exists(controls)) Directory.Delete(controls);
            Directory.Delete(home, true);
            Directory.Delete(external, true);
        }
    }

    private static string CreateDiscoveryWorkspace()
    {
        var home = Path.Combine(Path.GetTempPath(), "pixel-catalog-discovery-test-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(home, "Applications"));
        Directory.CreateDirectory(Path.Combine(home, "refs"));
        File.WriteAllText(Path.Combine(home, "appsettings.json"), """
{"applicationSettings":{"applicationDirectory":"Applications","defaultEditorReferences":["refs/System.Runtime.dll"]}}
""");
        File.WriteAllText(Path.Combine(home, "refs/System.Runtime.dll"), "");
        foreach (var name in new[] { "Pixel.Automation.IO.Components", "Pixel.Automation.Scripting.Components", "Pixel.Automation.Web.Playwright.Components" })
        {
            var plugin = Path.Combine(home, "Plugins", name);
            Directory.CreateDirectory(plugin);
            File.WriteAllText(Path.Combine(plugin, name + ".dll"), "");
        }
        File.WriteAllText(Path.Combine(home, "Plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll"), "");
        return home;
    }

    [TestCase(false)] [TestCase(true)] public void UsesConfiguredFrameworkAndAutomationPluginReferences(bool runnerLayout)
    {
        var home = Path.Combine(Path.GetTempPath(), "pixel-context-tests-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(Path.Combine(home, "Applications"));
            Directory.CreateDirectory(Path.Combine(home, "refs"));
            File.WriteAllText(Path.Combine(home, "appsettings.json"), """
{"applicationSettings":{"defaultEditorReferences":["./refs/System.Runtime.dll"]}}
""");
            if (runnerLayout)
                File.WriteAllText(Path.Combine(home, "appsettings.json"),
                    """{"applicationSettings":{},"defaultEditorReferences":["./refs/System.Runtime.dll"]}""");
            File.WriteAllText(Path.Combine(home, "refs/System.Runtime.dll"), "");
            File.WriteAllText(Path.Combine(home, "refs/DesignerOnly.dll"), "");
            foreach (var name in new[] { "Pixel.Automation.Core", "Pixel.Automation.Core.Components", "Pixel.Automation.Web.Playwright.Components", "Pixel.Automation.IO.Components", "Pixel.Automation.Scripting.Components" })
            {
                File.WriteAllText(Path.Combine(home, name + ".dll"), "");
                Directory.CreateDirectory(Path.Combine(home, "Plugins", name));
                File.WriteAllText(Path.Combine(home, "Plugins", name, name + ".dll"), "");
            }
            Directory.CreateDirectory(Path.Combine(home, "Plugins", "Scraper"));
            File.WriteAllText(Path.Combine(home, "Plugins/Scraper/Microsoft.Playwright.dll"), "");
            File.WriteAllText(Path.Combine(home, "Plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll"), "");
            var context = AuthoringContext.Discover(home, Path.Combine(home, "Applications"));
            Assert.That(context.References.CommonEditorReferences, Is.EqualTo(new[] { "refs/System.Runtime.dll" }));
            Assert.That(context.References.ScriptEngineReferences, Does.Contain("Plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll"));
            Assert.That(context.References.ScriptEngineReferences, Does.Contain("Plugins/Pixel.Automation.IO.Components/Pixel.Automation.IO.Components.dll"));
            File.Delete(Path.Combine(home, "refs/System.Runtime.dll"));
            Assert.That(Assert.Throws<AuthoringException>(() => AuthoringContext.Discover(home, Path.Combine(home, "Applications")))!.Diagnostic.Code,
                Is.EqualTo("MISSING_RUNTIME_REFERENCE"));
        }
        finally { if (Directory.Exists(home)) Directory.Delete(home, true); }
    }
}

