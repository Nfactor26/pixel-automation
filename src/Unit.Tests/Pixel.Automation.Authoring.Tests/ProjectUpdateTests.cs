using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Enums;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Web.Playwright.Components;
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring.Tests;

public sealed class ProjectUpdateTests
{
    [Test]
    public void CliUpdatesOneMappedCaseAndProtectsItsSibling()
    {
        const string version = "1.0.0.0";
        var root = Path.Combine(Path.GetTempPath(), "pixel-update-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var applications = Path.Combine(root, "Applications");
            Directory.CreateDirectory(applications);
            MaterializeRuntime(root);
            File.WriteAllText(Path.Combine(root, "appsettings.json"),
                "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\",\"defaultEditorReferences\":[\"refs/System.Runtime.dll\"],\"defaultCodeReferences\":[\"refs/Pixel.Automation.Core.dll\"],\"defaultScriptReferences\":[\"refs/System.Runtime.dll\"]}}");
            var app = new ApplicationAuthoringService(applications).Ensure(new ApplicationEnsureRequest(
                "update-app", "playwright", "Update App", "https://example.test/", "Chrome", ["Main"]));
            var controlId = Guid.NewGuid().ToString("D");
            var applicationSerializer = new NativeSerializer();
            var appDescription = applicationSerializer.Deserialize<ApplicationDescription>(app.ApplicationFile);
            appDescription.Screens.Single().AvailableControls.Add(controlId);
            applicationSerializer.Serialize(app.ApplicationFile, appDescription);
            var control = new Pixel.Automation.Core.Controls.ControlDescription(new WebControlIdentity
            { ApplicationId = app.ApplicationId, Name = "Update button", Identifier = "#update" })
            {
                ApplicationId = app.ApplicationId, ControlId = controlId, ControlName = "Update button", Version = Version.Parse("1.2.0.0")
            };
            var captureFile = Path.Combine(applications, app.ApplicationId, "Controls", controlId, "1.2.0.0", controlId + ".dat");
            Directory.CreateDirectory(Path.GetDirectoryName(captureFile)!);
            applicationSerializer.Serialize(captureFile, control);
            var contextDirectory = Path.Combine(root, "catalog");
            var catalog = RunCli("catalog", ["--pixel-home", root, "--applications", applications, "--out", contextDirectory]);
            Assert.That(catalog.ExitCode, Is.Zero, catalog.Output);
            var context = SpecJson.Read<AuthoringContext>(Path.Combine(contextDirectory, "context.json"));
            var controlAlias = context.Controls.Single(item => item.Id == controlId).Alias;

            var scaffoldSpec = new AutomationSpec
            {
                Name = "Update Verification", Namespace = "Pixel.Generated.UpdateVerification",
                Applications = [app.ApplicationId],
                DataModels = new()
                {
                    ["ProcessDataModel.cs"] = "namespace Pixel.Generated.UpdateVerification; public class ProcessDataModel {}",
                    ["Row.cs"] = "namespace Pixel.Generated.UpdateVerification; public class Row { public int Amount { get; set; } }"
                }
            };
            var scaffoldInput = Path.Combine(root, "scaffold.json");
            SpecJson.Write(scaffoldInput, scaffoldSpec);
            var scaffold = RunCli("scaffold", ["--spec", scaffoldInput, "--context", contextDirectory, "--out", Path.Combine(root, "project")]);
            Assert.That(scaffold.ExitCode, Is.Zero, scaffold.Output);
            var project = Path.GetDirectoryName(SpecJson.Read<AuthoringReport>(Path.Combine(root, "project.report.json")).ProjectFile!)!;
            var versionDirectory = Path.Combine(project, version);
            var native = new NativeSerializer();

            var appendRequest = AppendRequest();
            var appendSpecFile = Path.Combine(root, "append.json");
            var appendPlanFile = Path.Combine(root, "append-plan.json");
            SpecJson.Write(appendSpecFile, appendRequest);
            var appendArgs = new[] { "--project", project, "--version", version, "--spec", appendSpecFile,
                "--context", contextDirectory };
            var appendPlanResult = RunCli("project-plan", [.. appendArgs, "--out", appendPlanFile]);
            Assert.That(appendPlanResult.ExitCode, Is.Zero, appendPlanResult.Output);
            var appendApplyResult = RunCli("project-apply", [.. appendArgs, "--plan", appendPlanFile,
                "--out", Path.Combine(root, "append-applied.json")]);
            Assert.That(appendApplyResult.ExitCode, Is.Zero, appendApplyResult.Output);

            var fixtureId = native.Deserialize<ProjectReferences>(Path.Combine(versionDirectory, "References.ref")).Fixtures.Single();
            var fixtureDirectory = Path.Combine(versionDirectory, "TestCases", fixtureId);
            var fixtureMetadataFile = Path.Combine(fixtureDirectory, fixtureId + ".fixture");
            var fixtureMetadata = native.Deserialize<TestFixture>(fixtureMetadataFile);
            Assert.That(fixtureMetadata.TestCases, Has.Count.EqualTo(2));
            var selectedId = fixtureMetadata.TestCases[0];
            var siblingId = fixtureMetadata.TestCases[1];
            var referencesFile = Path.Combine(versionDirectory, "References.ref");
            SeedReferencesManifest(referencesFile);
            var referencesBeforeCaseOnlyUpdate = Hash(referencesFile);
            var selectedMetadataFile = Path.Combine(fixtureDirectory, selectedId, selectedId + ".test");
            var siblingDirectory = Path.Combine(fixtureDirectory, siblingId);
            var siblingBefore = Snapshot(siblingDirectory);
            var siblingMetadataBefore = native.Deserialize<TestCase>(Path.Combine(siblingDirectory, siblingId + ".test"));
            var selectedBefore = native.Deserialize<TestCase>(selectedMetadataFile);
            Assert.That(selectedBefore.TestCaseId, Is.EqualTo(selectedId));
            Assert.That(siblingMetadataBefore.TestCaseId, Is.EqualTo(siblingId));

            var selectedProc = native.Deserialize<Entity>(Path.Combine(fixtureDirectory, selectedId, selectedId + ".proc"));
            var siblingProc = native.Deserialize<Entity>(Path.Combine(siblingDirectory, siblingId + ".proc"));
            var selectedStepIds = selectedProc.GetComponentsOfType<IComponent>(SearchScope.Descendants).Select(item => item.Id).ToArray();
            var siblingStepIds = siblingProc.GetComponentsOfType<IComponent>(SearchScope.Descendants).Select(item => item.Id).ToArray();
            Assert.That(selectedStepIds.Intersect(siblingStepIds), Is.Empty,
                "Two appended cases may reuse a local step key while retaining test-scoped component IDs.");

            var firstUpdate = UpdateRequest("shared-case", "int offset = 20; if (Amount + offset != 21) throw new System.Exception(\"updated first case\");", applicationId: app.ApplicationId, controlAlias: controlAlias);
            firstUpdate.AcknowledgeMissingScenarioBaseline = true;
            var updateSpecFile = Path.Combine(root, "update.json");
            var updatePlanFile = Path.Combine(root, "update-plan.json");
            SpecJson.Write(updateSpecFile, firstUpdate);
            string[] adoptionArgs = ["--project", project, "--version", version, "--spec", updateSpecFile,
                "--context", contextDirectory, "--fixture", fixtureId, "--test", selectedId];
            var updatePlanResult = RunCli("project-update-plan", [.. adoptionArgs, "--out", updatePlanFile]);
            Assert.That(updatePlanResult.ExitCode, Is.Zero, updatePlanResult.Output);
            var updatePlan = SpecJson.Read<ProjectAppendPlan>(updatePlanFile);
            Assert.That(updatePlan.CaseKey, Is.EqualTo("shared-case"));
            var proposedCaptures = updatePlan.SelectedControlCaptures!;
            Assert.That(proposedCaptures.Single().Disposition, Is.EqualTo("proposed pin"));
            Assert.That(proposedCaptures.Single().Version, Is.EqualTo("1.2.0.0"));
            Assert.That(updatePlan.TestId, Is.EqualTo(selectedId));
            Assert.That(updatePlan.Changes.Select(change => change.Path), Does.Contain($"{version}/TestCases/{fixtureId}/{selectedId}/{selectedId}.test"));
            Assert.That(updatePlan.Changes.Select(change => change.Path), Does.Contain($"{version}/References.ref"),
                "The first case update must publish its newly proposed control pin.");

            string[] applyArgs = ["--project", project, "--version", version, "--spec", updateSpecFile,
                "--context", contextDirectory];
            var applied = RunCli("project-update-apply", [.. adoptionArgs, "--plan", updatePlanFile,
                "--out", Path.Combine(root, "update-applied.json")]);
            Assert.That(applied.ExitCode, Is.Zero, applied.Output);
            var selectedAfter = native.Deserialize<TestCase>(selectedMetadataFile);
            Assert.That(selectedAfter.TestCaseId, Is.EqualTo(selectedId));
            Assert.That(selectedAfter.TestDataId, Is.EqualTo(selectedBefore.TestDataId),
                "A blank update dataSource must keep the existing test data association.");
            Assert.That(Hash(referencesFile), Is.Not.EqualTo(referencesBeforeCaseOnlyUpdate),
                "The approved case update adds its selected control pin to References.ref.");
            Assert.That(Snapshot(siblingDirectory), Is.EqualTo(siblingBefore), "The sibling test's files must remain byte-for-byte unchanged.");
            Assert.That(new ProjectInspectionService().Inspect(project, version).ControlPins.Single(pin => pin.ControlId == controlId).Version,
                Is.EqualTo("1.2.0.0"), "The update must publish the reviewed capture pin.");

            // Once adopted, the same logical case cannot be rebound to its sibling's native ID.
            var mismatch = RunCli("project-update-plan", [.. adoptionArgs.Take(adoptionArgs.Length - 1), siblingId,
                "--out", Path.Combine(root, "mismatch-plan.json")]);
            Assert.That(mismatch.ExitCode, Is.EqualTo(2), mismatch.Output);
            Assert.That(mismatch.Output, Does.Contain("CASE_MAPPING_CONFLICT"));

            // Exact replay of the approved plan is a no-op; a fresh plan for the same edit is also empty.
            var replay = RunCli("project-update-apply", [.. applyArgs, "--plan", updatePlanFile,
                "--out", Path.Combine(root, "update-replayed.json")]);
            Assert.That(replay.ExitCode, Is.Zero, replay.Output);
            Assert.That(SpecJson.Read<ProjectAppendPlan>(Path.Combine(root, "update-replayed.json")).Changes, Is.Empty);
            Assert.That(SpecJson.Read<ProjectAppendPlan>(Path.Combine(root, "update-replayed.json")).SelectedControlCaptures!.Single().Disposition,
                Is.EqualTo("existing pin"), "Replay readback reflects the proposed-to-existing pin transition.");
            var selectedCaptureBytes = File.ReadAllBytes(captureFile);
            File.AppendAllText(captureFile, "\n ");
            var changedCaptureProjectSnapshot = Snapshot(project);
            var changedCaptureReplay = RunCli("project-update-apply", [.. applyArgs, "--plan", updatePlanFile,
                "--out", Path.Combine(root, "update-replay-after-capture-change.json")]);
            Assert.That(changedCaptureReplay.ExitCode, Is.EqualTo(2), changedCaptureReplay.Output);
            Assert.That(changedCaptureReplay.Output, Does.Contain("CONTROL_CAPTURE_CHANGED"));
            Assert.That(Snapshot(project), Is.EqualTo(changedCaptureProjectSnapshot), "A later selected capture change must reject replay without project writes.");
            File.WriteAllBytes(captureFile, selectedCaptureBytes);
            var freshPlan = RunCli("project-update-plan", [.. applyArgs, "--out", Path.Combine(root, "update-fresh-plan.json")]);
            Assert.That(freshPlan.ExitCode, Is.Zero, freshPlan.Output);
            var freshPlanPath = Path.Combine(root, "update-fresh-plan.json");
            var freshApproved = SpecJson.Read<ProjectAppendPlan>(freshPlanPath);
            Assert.That(freshApproved.Changes, Is.Empty);
            var freshHashes = Snapshot(project);
            var freshApply = RunCli("project-update-apply", [.. applyArgs, "--plan", freshPlanPath,
                "--out", Path.Combine(root, "update-fresh-applied.json")]);
            Assert.That(freshApply.ExitCode, Is.Zero, freshApply.Output);
            Assert.That(SpecJson.Read<ProjectAppendPlan>(Path.Combine(root, "update-fresh-applied.json")).Changes, Is.Empty);
            Assert.That(Snapshot(project), Is.EqualTo(freshHashes), "Applying a fresh empty plan at the current revision must perform zero writes.");

            var tamperedChanges = updatePlan.Changes.ToArray();
            Assert.That(tamperedChanges, Is.Not.Empty, "The original approved update should have a nonempty reviewed file list.");
            tamperedChanges[0] = tamperedChanges[0] with
            {
                Operation = tamperedChanges[0].Operation == "add" ? "update" : "delete"
            };
            var tamperedOriginalPlanPath = Path.Combine(root, "update-original-plan-tampered-operation.json");
            SpecJson.Write(tamperedOriginalPlanPath, updatePlan with { Changes = tamperedChanges });
            var hashesBeforeTamperedReplay = Snapshot(project);
            var tamperedOriginalReplay = RunCli("project-update-apply", [.. applyArgs, "--plan", tamperedOriginalPlanPath,
                "--out", Path.Combine(root, "update-original-tampered-report.json")]);
            Assert.That(tamperedOriginalReplay.ExitCode, Is.EqualTo(2), tamperedOriginalReplay.Output);
            Assert.That(tamperedOriginalReplay.Output, Does.Contain("PROJECT_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(hashesBeforeTamperedReplay), "Changing a reviewed operation must not write project files.");

            // A deliberately changed source is added as a new case-scoped source; the original remains untouched.
            var oldDataId = selectedAfter.TestDataId;
            var oldDataFile = Path.Combine(versionDirectory, "TestData", oldDataId + ".dat");
            var oldDataScript = Path.Combine(versionDirectory, "TestData", oldDataId + ".csx");
            var oldDataHashes = new[] { Hash(oldDataFile), Hash(oldDataScript) };
            var changedSourceRequest = UpdateRequest("shared-case",
                "if (Amount != 5) throw new System.Exception(\"replacement data\");", "replacement-rows", app.ApplicationId, controlAlias);
            changedSourceRequest.AcknowledgeMissingScenarioBaseline = true;
            SpecJson.Write(updateSpecFile, changedSourceRequest);
            var changedSourcePlanPath = Path.Combine(root, "changed-source-plan.json");
            var changedSourcePlanResult = RunCli("project-update-plan", [.. applyArgs, "--out", changedSourcePlanPath]);
            Assert.That(changedSourcePlanResult.ExitCode, Is.Zero, changedSourcePlanResult.Output);
            var changedSourcePlan = SpecJson.Read<ProjectAppendPlan>(changedSourcePlanPath);
            Assert.That(changedSourcePlan.Changes.Select(change => change.Path), Does.Contain($"{version}/References.ref"),
                "Adding a source must update the reference manifest.");
            var changedSourceApply = RunCli("project-update-apply", [.. applyArgs, "--plan", changedSourcePlanPath,
                "--out", Path.Combine(root, "changed-source-applied.json")]);
            Assert.That(changedSourceApply.ExitCode, Is.Zero, changedSourceApply.Output);
            selectedAfter = native.Deserialize<TestCase>(selectedMetadataFile);
            Assert.That(selectedAfter.TestDataId, Is.Not.EqualTo(oldDataId));
            Assert.That(new[] { Hash(oldDataFile), Hash(oldDataScript) }, Is.EqualTo(oldDataHashes));
            Assert.That(File.Exists(Path.Combine(versionDirectory, "TestData", selectedAfter.TestDataId + ".dat")), Is.True);
            Assert.That(File.Exists(Path.Combine(versionDirectory, "TestData", selectedAfter.TestDataId + ".csx")), Is.True);
            AssertReferencesManifestPreserved(referencesFile, selectedAfter.TestDataId);
            Assert.That(Snapshot(siblingDirectory), Is.EqualTo(siblingBefore));

            // A Designer-style edit after planning must invalidate the base revision.
            var changedUpdate = UpdateRequest("shared-case", "if (Amount != 5) throw new System.Exception(\"second update\");", "replacement-rows", app.ApplicationId, controlAlias);
            changedUpdate.AcknowledgeMissingScenarioBaseline = true;
            SpecJson.Write(updateSpecFile, changedUpdate);
            var stalePlanPath = Path.Combine(root, "stale-plan.json");
            var plannedBeforeDesignerEdit = RunCli("project-update-plan", [.. applyArgs, "--out", stalePlanPath]);
            Assert.That(plannedBeforeDesignerEdit.ExitCode, Is.Zero, plannedBeforeDesignerEdit.Output);
            fixtureMetadata = native.Deserialize<TestFixture>(fixtureMetadataFile);
            fixtureMetadata.Description = "Edited in Designer after the agent planned.";
            native.Serialize(fixtureMetadataFile, fixtureMetadata);
            var staleApply = RunCli("project-update-apply", [.. applyArgs, "--plan", stalePlanPath,
                "--out", Path.Combine(root, "stale-applied.json")]);
            Assert.That(staleApply.ExitCode, Is.EqualTo(2), staleApply.Output);
            Assert.That(staleApply.Output, Does.Contain("STALE_REVISION"));
            Assert.That(native.Deserialize<TestCase>(selectedMetadataFile).TestCaseId, Is.EqualTo(selectedId));
            Assert.That(Snapshot(siblingDirectory), Is.EqualTo(siblingBefore));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static AutomationSpec AppendRequest() => new()
    {
        DataSources = [new()
        {
            Key = "rows", Name = "Rows", RowType = "Pixel.Generated.UpdateVerification.Row",
            Code = "using Pixel.Generated.UpdateVerification; IEnumerable<Row> GetDataRows() { yield return new Row { Amount = 1 }; }"
        }],
        Fixtures = [new()
        {
            Key = "shared-step-fixture", Name = "Shared step fixture",
            Tests =
            [
                AppendedTest("shared-case", "First", "if (Amount != 1) throw new System.Exception(\"first\");"),
                AppendedTest("sibling-case", "Sibling", "if (Amount != 1) throw new System.Exception(\"sibling\");")
            ]
        }]
    };

    private static TestSpec AppendedTest(string key, string name, string script) => new()
    {
        Key = key, Name = name, DataSource = "rows",
        Steps = [new() { Key = "same-local-step", Component = "Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent",
            Scripts = new() { ["ScriptFile"] = script } }]
    };

    private static AutomationSpec UpdateRequest(string caseKey, string script, string? dataSource = null,
        string? applicationId = null, string? controlAlias = null) => new()
    {
        Applications = applicationId is null ? [] : [applicationId],
        // No explicit source: the update must preserve the selected test's existing data source.
        DataSources = dataSource == null ? [] : [new()
        {
            Key = dataSource, Name = dataSource, RowType = "Pixel.Generated.UpdateVerification.Row",
            Code = "using Pixel.Generated.UpdateVerification; IEnumerable<Row> GetDataRows() { yield return new Row { Amount = 5 }; }"
        }],
        Fixtures = [new() { Key = "update-fixture", Name = "Updated fixture",
            Tests = [new() { Key = caseKey, Name = "Updated first", DataSource = dataSource ?? "", Steps = [new()
            {
                Key = "application-sequence", Component = typeof(Pixel.Automation.Core.Components.Sequences.SequenceEntity).FullName!,
                Application = applicationId,
                Slots = new() { ["Children"] = [new StepSpec
                {
                    Key = "same-local-step", Component = "Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent",
                    Scripts = new() { ["ScriptFile"] = script }, Control = controlAlias
                }] }
            }] }] }]
    };

    private static SortedDictionary<string, string> Snapshot(string directory) => new(
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(
            file => Path.GetRelativePath(directory, file), Hash, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    private static void SeedReferencesManifest(string path)
    {
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var editorReferences = manifest["EditorReferences"]!.AsObject();
        var codeReferences = ReadStringArray(editorReferences["CodeEditorReferences"]!);
        editorReferences["CodeEditorReferences"] = new JsonObject
        {
            ["$type"] = "System.String[], System.Private.CoreLib",
            ["$values"] = new JsonArray(codeReferences.Select(value => JsonValue.Create(value)).ToArray())
        };
        var scriptImports = ReadStringArray(editorReferences["ScriptImports"]!);
        editorReferences["ScriptImports"] = new JsonObject
        {
            ["$type"] = "System.String[], System.Private.CoreLib",
            ["$values"] = new JsonArray(scriptImports.Select(value => JsonValue.Create(value)).ToArray())
        };
        manifest["R03Sentinel"] = "preserve-root-extension";
        var defaultGroup = manifest["TestDataSources"]!.AsArray().Single(group =>
            group!["GroupName"]!.GetValue<string>() == "Group-1")!.AsObject();
        defaultGroup["R03GroupMetadata"] = "preserve-group-extension";
        File.WriteAllText(path, manifest.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private static string[] ReadStringArray(JsonNode node)
    {
        var values = node is JsonArray array ? array : node["$values"]!.AsArray();
        return values.Select(value => value!.GetValue<string>()).ToArray();
    }

    private static void AssertReferencesManifestPreserved(string path, string newSourceId)
    {
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var editorReferences = manifest["EditorReferences"]!.AsObject();
        foreach (var property in new[] { "CodeEditorReferences", "ScriptImports" })
        {
            var collection = editorReferences[property]!.AsObject();
            Assert.That(collection["$type"]!.GetValue<string>(), Is.EqualTo("System.String[], System.Private.CoreLib"),
                $"{property} must retain its native typed-array marker.");
            Assert.That(collection["$values"]!.AsArray(), Is.Not.Empty);
        }
        Assert.That(manifest["R03Sentinel"]!.GetValue<string>(), Is.EqualTo("preserve-root-extension"));
        var groups = manifest["TestDataSources"]!.AsArray();
        var defaultGroup = groups.Single(group => group!["GroupName"]!.GetValue<string>() == "Group-1")!;
        Assert.That(defaultGroup["R03GroupMetadata"]!.GetValue<string>(), Is.EqualTo("preserve-group-extension"));
        var generatedGroup = groups.Single(group => group!["GroupName"]!.GetValue<string>() == "Generated")!;
        Assert.That(generatedGroup["Collection"]!.AsArray().Any(id => id!.GetValue<string>() == newSourceId), Is.True,
            "The replacement source must be registered in References.ref.");
    }

    private static void MaterializeRuntime(string root)
    {
        void Copy(string source, string relative)
        {
            var target = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
        }
        Copy(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "System.Runtime.dll"), "refs/System.Runtime.dll");
        Copy(typeof(ApplicationDescription).Assembly.Location, "refs/Pixel.Automation.Core.dll");
        Copy(typeof(WebApplicationEntity).Assembly.Location,
            "plugins/Pixel.Automation.Web.Playwright.Components/Pixel.Automation.Web.Playwright.Components.dll");
        Copy(Directory.GetFiles(AppContext.BaseDirectory, "Microsoft.Playwright.dll").First(),
            "plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll");
        foreach (var assembly in new[] { "Pixel.Automation.IO.Components.dll", "Pixel.Automation.Scripting.Components.dll" })
            Copy(Directory.GetFiles(AppContext.BaseDirectory, assembly).First(), "runtime/" + assembly);
    }

    private static (int ExitCode, string Output) RunCli(string command, IEnumerable<string> options)
    {
        var start = new ProcessStartInfo("dotnet")
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Pixel.Automation.Authoring.Cli.dll"));
        start.ArgumentList.Add(command);
        foreach (var option in options) start.ArgumentList.Add(option);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The authoring CLI did not exit within 30 seconds.");
        }
        Task.WaitAll(stdout, stderr);
        return (process.ExitCode, stdout.Result + stderr.Result);
    }
}
