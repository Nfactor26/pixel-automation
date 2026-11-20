using System.Text.Json.Nodes;
using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core.Models;

namespace Pixel.Automation.Authoring.Tests;

public sealed class ControlCaptureBindingResolverTests
{
    [Test]
    public void MultiAppResolutionUsesEachNativeIdentityAndItsOwnProjectPin()
    {
        var home = Path.Combine(Path.GetTempPath(), "control-binding-resolution-" + Guid.NewGuid().ToString("N"));
        var inventory = Path.Combine(home, "Applications");
        var project = Path.Combine(home, "project");
        const string version = "1.0.0.0";
        var appA = Guid.NewGuid().ToString("D");
        var appB = Guid.NewGuid().ToString("D");
        var controlId = Guid.NewGuid().ToString("D");
        Directory.CreateDirectory(inventory);
        Directory.CreateDirectory(Path.Combine(project, version));
        try
        {
            File.WriteAllText(Path.Combine(home, "appsettings.json"), "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\"}}");
            WriteApp(home, appA, controlId, "App A");
            WriteApp(home, appB, controlId, "App B");
            WriteCapture(home, appA, controlId, "1.2.0.0");
            WriteCapture(home, appA, controlId, "1.10.0.0");
            WriteCapture(home, appB, controlId, "1.2.0.0");
            WriteCapture(home, appB, controlId, "1.10.0.0");
            var context = CatalogDiscoveryService.Discover(home, inventory).Context;
            var aliases = context.Controls.ToDictionary(item => (item.ApplicationId, item.Version), item => item.Alias);

            var references = new ProjectReferences();
            references.ControlReferences.Add(new ControlReference(appA, controlId, System.Version.Parse("1.2.0.0")));
            var serializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
            serializer.Serialize(Path.Combine(project, version, "References.ref"), references);
            var request = new AutomationSpec
            {
                Applications = [appA, appB],
                Setup =
                [
                    new StepSpec { Key = "action-a", Control = appA + "/" + controlId },
                    new StepSpec { Key = "action-b", ControlPath = [new ControlSpec { Resource = appB + "/" + controlId }] }
                ]
            };

            var resolved = ControlCaptureBindingResolver.Resolve(project, version, request, context);
            var a = resolved.Evidence.Single(item => item.ApplicationId == appA && item.ControlId == controlId);
            var b = resolved.Evidence.Single(item => item.ApplicationId == appB && item.ControlId == controlId);
            Assert.That(a.Version, Is.EqualTo("1.2.0.0"));
            Assert.That(a.Disposition, Is.EqualTo("existing pin"));
            Assert.That(b.Version, Is.EqualTo("1.10.0.0"));
            Assert.That(b.Disposition, Is.EqualTo("proposed pin"));
            Assert.That(resolved.Specification.Setup.Select(step => step.Control), Is.EqualTo(new[]
            {
                aliases[(appA, "1.2.0.0")], null
            }));
            Assert.That(resolved.Specification.Setup[1].ControlPath[0].Resource, Is.EqualTo(aliases[(appB, "1.10.0.0")]));

            request.Setup[0].ControlVersion = "1.10.0.0";
            var mismatch = Assert.Throws<AuthoringException>(() =>
                ControlCaptureBindingResolver.Resolve(project, version, request, context));
            Assert.That(mismatch!.Diagnostic.Code, Is.EqualTo("CONTROL_VERSION_CONFLICT"));
            Assert.That(mismatch.Message, Does.Contain(appA).And.Contain(controlId).And.Contain("1.2.0.0"));

            request.Setup[0].ControlVersion = null;
            request.Setup[0].Control = appA + "/" + controlId + "@1.10.0.0";
            var versionedAliasConflict = Assert.Throws<AuthoringException>(() =>
                ControlCaptureBindingResolver.Resolve(project, version, request, context));
            Assert.That(versionedAliasConflict!.Diagnostic.Code, Is.EqualTo("CONTROL_VERSION_CONFLICT"));
            Assert.That(versionedAliasConflict.Message, Does.Contain("1.10.0.0").And.Contain("1.2.0.0"));

            request.Setup[0].Control = appA + "/" + controlId + "@1.2.0.0";
            request.Setup[0].ControlVersion = "1.10.0.0";
            var conflictingFields = Assert.Throws<AuthoringException>(() =>
                ControlCaptureBindingResolver.Resolve(project, version, request, context));
            Assert.That(conflictingFields!.Diagnostic.Code, Is.EqualTo("CONTROL_VERSION_CONFLICT"));

            request.Setup[0].Control = appA + "/" + controlId;
            request.Setup[0].ControlVersion = null;
            var nested = request.Setup[1].ControlPath[0];
            nested.Resource = aliases[(appB, "1.10.0.0")];
            nested.Version = null;
            var nestedExplicit = ControlCaptureBindingResolver.Resolve(project, version, request, context);
            Assert.That(nestedExplicit.Evidence.Single(item => item.ApplicationId == appB).Version, Is.EqualTo("1.10.0.0"));
            nested.Resource = aliases[(appB, "1.2.0.0")];
            var nestedPolicyConflict = Assert.Throws<AuthoringException>(() =>
                ControlCaptureBindingResolver.Resolve(project, version, request, context));
            Assert.That(nestedPolicyConflict!.Diagnostic.Code, Is.EqualTo("CONTROL_VERSION_CONFLICT"));

            nested.Resource = appB + "/" + controlId;
            nested.Version = "1.2.0.0";
            var nestedFieldConflict = Assert.Throws<AuthoringException>(() =>
                ControlCaptureBindingResolver.Resolve(project, version, request, context));
            Assert.That(nestedFieldConflict!.Diagnostic.Code, Is.EqualTo("CONTROL_VERSION_CONFLICT"));
        }
        finally { if (Directory.Exists(home)) Directory.Delete(home, recursive: true); }
    }

    private static void WriteApp(string home, string appId, string controlId, string name)
    {
        var path = Path.Combine(home, "Applications", appId, appId + ".app");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var root = new JsonObject
        {
            ["ApplicationDetails"] = new JsonObject
            {
                ["$type"] = "Pixel.Automation.Web.Playwright.Components.WebApplication, Pixel.Automation.Web.Playwright.Components",
                ["ApplicationId"] = appId, ["ApplicationName"] = name
            },
            ["Screens"] = new JsonArray(new JsonObject
            {
                ["ScreenName"] = "Main", ["ScreenId"] = Guid.NewGuid().ToString("D"),
                ["AvailableControls"] = new JsonArray(JsonValue.Create(controlId))
            })
        };
        File.WriteAllText(path, root.ToJsonString());
    }

    private static void WriteCapture(string home, string appId, string controlId, string version)
    {
        var path = Path.Combine(home, "Applications", appId, "Controls", controlId, version, controlId + ".dat");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var root = new JsonObject
        {
            ["ControlId"] = controlId, ["Version"] = version, ["ControlName"] = "Search button",
            ["ControlDetails"] = new JsonObject { ["$type"] = "Pixel.Test.ControlDetails, Pixel.Test" }
        };
        File.WriteAllText(path, root.ToJsonString());
    }
}
