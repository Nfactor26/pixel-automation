using NUnit.Framework;
using System.Text.RegularExpressions;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Components.Sequences;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Web.Playwright.Components;
using Serializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring.Tests;

public class SequenceScopeTests
{
    private string scratch = "";
    private AuthoringContext context = null!;
    private AutomationSpec spec = null!;
    private readonly Serializer serializer = new();

    [SetUp] public void Setup()
    {
        scratch = Path.Combine(Path.GetTempPath(), "pixel-sequence-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(scratch);
        var inventory = Path.Combine(scratch, "Applications");
        Directory.CreateDirectory(inventory);
        context = new() { PixelHome = scratch, ApplicationsDirectory = inventory };
        File.WriteAllText(Path.Combine(scratch, "appsettings.json"), "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\"}}");
        spec = AuthoringTests.Example();
        foreach (var alias in new[] { "shop", "admin" })
        {
            var app = new WebApplication { ApplicationName = alias };
            var appDirectory = Path.Combine(inventory, app.ApplicationId);
            Directory.CreateDirectory(appDirectory);
            var file = Path.Combine(appDirectory, app.ApplicationId + ".app");
            serializer.Serialize(file, new ApplicationDescription(app));
            context.Applications.Add(new(alias, app.ApplicationId, alias, file));
            spec.Applications.Add(alias);
            var controlId = Guid.NewGuid().ToString();
            var controlFile = Path.Combine(appDirectory, "Controls", controlId, "1.0", controlId + ".dat");
            Directory.CreateDirectory(Path.GetDirectoryName(controlFile)!);
            File.WriteAllText(controlFile, "{}");
            context.Controls.Add(new(alias + "-button", app.ApplicationId, controlId, "Button", "1.0", controlFile));
        }
        spec.Fixtures[0].Tests[0].Steps = [Scope("shop", "main", [Click("first", "shop"), Click("second", "shop")])];
    }

    [TearDown] public void Cleanup() => Directory.Delete(scratch, true);
    private static StepSpec Click(string key, string app) => new() { Key = key, Component = typeof(ClickActorComponent).FullName!, Control = app + "-button" };
    private static StepSpec Scope(string app, string key, List<StepSpec> children) => new()
    {
        Key = key, Name = key, Component = typeof(SequenceEntity).FullName!, Application = app,
        Slots = new() { ["Children"] = children }
    };
    private AuthoringReport Export() => new ProjectExporter().Export(spec, context, Path.Combine(scratch, "output"));
    private string TestFile(AuthoringReport report) => Directory.GetFiles(Path.GetDirectoryName(report.ProjectFile!)!, "*.proc", SearchOption.AllDirectories)
        .Single(p => File.Exists(Path.ChangeExtension(p, ".test")));

    [Test] public void MultipleControlsShareOneNamedApplicationScope()
    {
        var report = Export();
        Assert.That(report.Diagnostics, Is.Empty, string.Join("\n", report.Diagnostics));
        var root = serializer.Deserialize<Entity>(TestFile(report));
        Assert.That(root.Components, Has.Count.EqualTo(1));
        var sequence = (SequenceEntity)root.Components.Single();
        Assert.That(sequence.Name, Is.EqualTo("main"));
        Assert.That(sequence.TargetAppId, Is.EqualTo(context.Application("shop").Id));
        Assert.That(sequence.Components, Has.Count.EqualTo(2));
        Assert.That(sequence.Components.All(c => c is WebControlEntity), Is.True);
        Assert.That(sequence.Components.Cast<Entity>().All(c => c.Components.Single() is ClickActorComponent), Is.True);
    }

    [Test] public void DifferentApplicationRequiresNewScope()
    {
        spec.Fixtures[0].Tests[0].Steps[0].Slots["Children"][1].Control = "admin-button";
        Assert.That(Export().Diagnostics.Single().Code, Is.EqualTo("CONTROL_APPLICATION"));
    }

    [Test] public void UIAActionRejectsPlaywrightApplicationBinding()
    {
        var uiaAction = typeof(Pixel.Automation.UIA.Components.InvokeActorComponent).FullName!;
        spec.Fixtures[0].Tests[0].Steps = [Scope("shop", "uia-scope",
            [new() { Key = "invoke", Component = uiaAction, Control = "shop-button" }])];

        var diagnostic = Export().Diagnostics.Single();

        Assert.That(diagnostic.Code, Is.EqualTo("UIA_APPLICATION_REQUIRED"));
        Assert.That(diagnostic.StepKey, Is.EqualTo("invoke"));
    }

    [Test] public void SeparateInventoryRootIsRejectedAndExportUsesPortableApplicationReference()
    {
        var report = Export();
        Assert.That(report.Diagnostics, Is.Empty, string.Join("\n", report.Diagnostics));
        var projectDirectory = Path.GetDirectoryName(report.ProjectFile!)!;
        var processFile = Directory.GetFiles(projectDirectory, "Automation.proc", SearchOption.AllDirectories).Single();
        var root = serializer.Deserialize<Entity>(processFile);
        var application = Descendants(root).OfType<WebApplicationEntity>().First(e => e.Name == "shop");
        Assert.That(application.ApplicationFile, Is.EqualTo($"Applications/{context.Application("shop").Id}/{context.Application("shop").Id}.app").IgnoreCase);

        var outsideApplication = Path.Combine(scratch, "outside.app");
        File.WriteAllText(outsideApplication, "{}");
        var originalApplication = context.Applications[0];
        context.Applications[0] = originalApplication with { File = outsideApplication };
        Assert.That(new ProjectExporter().Validate(spec, context).Diagnostics.Single().Code, Is.EqualTo("RESOURCE_OUTSIDE_INVENTORY"));
        context.Applications[0] = originalApplication;
        var outsideCapture = Path.Combine(scratch, "outside.dat");
        File.WriteAllText(outsideCapture, "{}");
        var originalControl = context.Controls[0];
        context.Controls[0] = originalControl with { File = outsideCapture };
        Assert.That(new ProjectExporter().Validate(spec, context).Diagnostics.Single().Code, Is.EqualTo("RESOURCE_OUTSIDE_INVENTORY"));
        context.Controls[0] = originalControl;
        var misplacedCapture = Path.Combine(Path.GetDirectoryName(originalControl.File)!, "extra", Path.GetFileName(originalControl.File));
        Directory.CreateDirectory(Path.GetDirectoryName(misplacedCapture)!);
        File.Copy(originalControl.File, misplacedCapture);
        context.Controls[0] = originalControl with { File = misplacedCapture };
        var captureDiagnostic = new ProjectExporter().Validate(spec, context).Diagnostics.Single();
        Assert.That(captureDiagnostic.Code, Is.EqualTo("CAPTURE_PATH_MISMATCH"));
        Assert.That(captureDiagnostic.Message, Does.Contain(originalControl.File));
        context.Controls[0] = originalControl;

        var externalInventory = Path.Combine(Path.GetTempPath(), "pixel-external-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(externalInventory);
        try
        {
            var external = AuthoringContext.Discover(scratch, externalInventory);
            Assert.Fail("Expected inventory outside workspace to be rejected.");
        }
        catch (AuthoringException ex)
        {
            Assert.That(ex.Diagnostic.Code, Is.EqualTo("RUNTIME_INVENTORY_PATH"));
        }
        finally { Directory.Delete(externalInventory, true); }
    }

    private static IEnumerable<IComponent> Descendants(Entity entity)
    {
        foreach (var component in entity.Components)
        {
            yield return component;
            if (component is Entity child)
                foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    [Test] public void ExplicitApplicationSwitchIsSupported()
    {
        spec.Fixtures[0].Tests[0].Steps.Add(Scope("admin", "administration", [Click("admin-action", "admin")]));
        var report = Export();
        Assert.That(report.Diagnostics, Is.Empty, string.Join("\n", report.Diagnostics));
        var root = serializer.Deserialize<Entity>(TestFile(report));
        Assert.That(root.Components.Cast<SequenceEntity>().Select(s => s.TargetAppId),
            Is.EqualTo(new[] { context.Application("shop").Id, context.Application("admin").Id }));
    }

    [Test] public void MissingScopeIsRejected()
    {
        spec.Fixtures[0].Tests[0].Steps[0].Application = null;
        Assert.That(Export().Diagnostics.Single().Code, Is.EqualTo("SEQUENCE_APPLICATION_REQUIRED"));
    }

    [Test] public void SmokeExampleGroupsAllTestActionsIncludingScriptsAndBranches()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "examples/authoring/pixel-identity-smoke.json")))
            directory = directory.Parent;
        Assert.That(directory, Is.Not.Null, "Cannot locate the repository smoke example.");
        var example = SpecJson.Read<AutomationSpec>(Path.Combine(directory!.FullName, "examples/authoring/pixel-identity-smoke.json"));
        Assert.That(example.DataModels.Keys, Is.EquivalentTo(new[] { "ProcessDataModel.cs", "RegistrationRow.cs" }));
        Assert.That(example.DataModels.Values.All(source => Regex.Matches(source, @"\bclass\s+").Count == 1), Is.True,
            "Keep each top-level data model class in its own source file.");
        var steps = example.Fixtures.Single().Tests.Single().Steps;
        Assert.That(steps, Has.Count.EqualTo(2));
        Assert.That(steps.All(s => s.Component == typeof(SequenceEntity).FullName && !string.IsNullOrWhiteSpace(s.Name)
            && s.Application == example.Applications.Single()), Is.True);
        Assert.That(steps[0].Slots["Children"].Select(s => s.Key),
            Is.EqualTo(new[] { "reset-page", "open-registration", "fill-email", "read-email", "check-email" }));
        Assert.That(steps[1].Slots["Children"].Select(s => s.Key),
            Is.EqualTo(new[] { "prepare-file", "conditional-delete", "verify-branch" }));
    }

    [Test] public void ScriptDeclarationsRemainAvailableAcrossSequenceGroups()
    {
        var scriptType = typeof(Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent).FullName!;
        spec.Fixtures[0].Tests[0].Steps =
        [
            Scope("shop", "prepare", [new() { Key = "declare", Component = scriptType,
                Scripts = new() { ["ScriptFile"] = "bool cleanupRequired = DeleteFile;" } }]),
            Scope("shop", "verify", [new() { Key = "consume", Component = scriptType,
                Scripts = new() { ["ScriptFile"] = "if (cleanupRequired != DeleteFile) throw new Exception();" } }])
        ];
        var report = Export();
        Assert.That(report.Diagnostics, Is.Empty, string.Join("\n", report.Diagnostics));
        ProjectExporter.VerifyNative(Path.GetDirectoryName(report.ProjectFile!)!);
        var root = serializer.Deserialize<Entity>(TestFile(report));
        Assert.That(root.Components, Has.Count.EqualTo(2));
        Assert.That(root.Components.All(c => c is SequenceEntity), Is.True);
    }
    [Test] public void LostSerializedApplicationIdIsRejected()
    {
        var report = Export();
        Assert.That(report.Diagnostics, Is.Empty, string.Join("\n", report.Diagnostics));
        var file = TestFile(report);
        var root = serializer.Deserialize<Entity>(file);
        ((SequenceEntity)root.Components.Single()).TargetAppId = "";
        serializer.Serialize<Entity>(file, root);
        var error = Assert.Throws<AuthoringException>(() => ProjectExporter.VerifyNative(Path.GetDirectoryName(report.ProjectFile!)!));
        Assert.That(error!.Diagnostic.Code, Is.EqualTo("SEQUENCE_APPLICATION"));
    }
}

