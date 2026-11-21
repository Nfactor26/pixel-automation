using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Web.Playwright.Components;
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring.Tests;

[TestFixture]
public sealed class DynamicPluginCliIntegrationTests
{
    [Test]
    public void SeparateCliProcessesCompileExportApplyAndVerifyInstallationPluginActors()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var sourceHome = Path.Combine(checkout, ".builds", "Debug", "Designer", "net10.0-windows");
        var scratch = Path.Combine(checkout, ".builds", "dynamic-plugin-cli-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(scratch, "Selected Designer PixelHome");
        var applications = Path.Combine(home, "Applications");
        Directory.CreateDirectory(Path.Combine(home, "Plugins"));
        Directory.CreateDirectory(applications);
        try
        {
            File.Copy(Path.Combine(sourceHome, "Plugins.json"), Path.Combine(home, "Plugins.json"));
            File.Copy(Path.Combine(sourceHome, "appsettings.json"), Path.Combine(home, "appsettings.json"));
            CopyDirectory(Path.Combine(sourceHome, "refs"), Path.Combine(home, "refs"));
            CopyRootDlls(sourceHome, home);
            foreach (var plugin in ComponentPluginLoader.SupportedPlugins)
                CopyDirectory(Path.Combine(sourceHome, "Plugins", plugin), Path.Combine(home, "Plugins", plugin));
            foreach (var builtinPlugin in new[] { "Pixel.Automation.Scripting.Components", "Pixel.Automation.IO.Components",
                         "Pixel.Automation.UIA.Components", "Pixel.Automation.Web.Playwright.Components" })
                CopyDirectory(Path.Combine(sourceHome, "Plugins", builtinPlugin), Path.Combine(home, "Plugins", builtinPlugin));

            var app = new ApplicationAuthoringService(applications).Ensure(new ApplicationEnsureRequest(
                "plugin-verification-app", "playwright", "Plugin Verification App", "https://example.test/", "Chrome", ["Main"]));
            var serializer = new NativeSerializer();
            var appDescription = serializer.Deserialize<ApplicationDescription>(app.ApplicationFile);
            var screen = appDescription.Screens.Single();
            var controlIds = new[] { Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D") };
            foreach (var (id, index) in controlIds.Select((id, index) => (id, index)))
            {
                screen.AvailableControls.Add(id);
                var identity = new WebControlIdentity { ApplicationId = app.ApplicationId, Name = $"Captured target {index}", Identifier = $"#target-{index}" };
                var control = new ControlDescription(identity)
                {
                    ApplicationId = app.ApplicationId, ControlId = id, ControlName = $"Captured target {index}", Version = Version.Parse("1.2.0.0")
                };
                var capture = Path.Combine(applications, app.ApplicationId, "Controls", id, "1.2.0.0", id + ".dat");
                Directory.CreateDirectory(Path.GetDirectoryName(capture)!);
                serializer.Serialize(capture, control);
            }
            serializer.Serialize(app.ApplicationFile, appDescription);

            var catalogOutput = Path.Combine(scratch, "catalog");
            var catalog = RunCli("catalog", ["--pixel-home", home, "--applications", applications, "--out", catalogOutput]);
            Assert.That(catalog.ExitCode, Is.Zero, catalog.Output);
            using (var catalogJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(catalogOutput, "catalog.json"))))
            {
                var components = catalogJson.RootElement.GetProperty("components").EnumerateArray().ToArray();
                var expectedActors = new[]
                {
                    "Pixel.Automation.Window.Management.Components.GetForegroundWindowActorComponent",
                    "Pixel.Automation.Windows.Shell.OpenExplorerWindowActorComponent",
                    "Pixel.Automation.CloudFile.GetSyncStatusActorComponent",
                    "Pixel.Automation.Assertions.Components.AssertIsVisibleActorComponent"
                };
                foreach (var actor in expectedActors) Assert.That(components.Any(item => item.GetProperty("key").GetString() == actor), Is.True, actor);
                var cloud = components.Single(item => item.GetProperty("key").GetString() == expectedActors[2]);
                Assert.That(cloud.GetProperty("properties").EnumerateArray().Any(property =>
                    property.GetProperty("name").GetString() == "Status" &&
                    property.GetProperty("argumentType").GetString()?.Contains("SyncState", StringComparison.Ordinal) == true), Is.True,
                    "The catalog must include CloudFile's typed SyncState output argument schema.");
            }

            var workflowPlan = CreateWorkflow(app.ApplicationId, controlIds[0]);
            var workflowPlanPath = Path.Combine(scratch, "four-plugin-plan.json");
            SpecJson.Write(workflowPlanPath, workflowPlan);
            var compiledPath = Path.Combine(scratch, "four-plugin-workflow.json");
            var compile = RunCli("compile-plan", ["--plan", workflowPlanPath, "--pixel-home", home, "--out", compiledPath]);
            Assert.That(compile.ExitCode, Is.Zero, compile.Output);
            var exportDirectory = Path.Combine(scratch, "full-plugin-export");
            var export = RunCli("export", ["--spec", compiledPath, "--context", catalogOutput, "--out", exportDirectory]);
            Assert.That(export.ExitCode, Is.Zero, export.Output);
            var exportReport = SpecJson.Read<AuthoringReport>(exportDirectory + ".report.json");
            Assert.That(exportReport.Success, Is.True, JsonSerializer.Serialize(exportReport.Diagnostics, SpecJson.Options));
            var fullProject = Path.GetDirectoryName(exportReport.ProjectFile!)!;
            var exportedReferences = serializer.Deserialize<ProjectReferences>(Path.Combine(fullProject, "1.0.0.0", "References.ref"));
            var cloudFileReference = "Plugins/Pixel.Automation.CloudFile/Pixel.Automation.CloudFile.dll";
            Assert.That(exportedReferences.EditorReferences.ScriptEditorReferences, Does.Contain(cloudFileReference));
            Assert.That(exportedReferences.EditorReferences.ScriptEngineReferences, Does.Contain(cloudFileReference),
                "Runner-facing script references must include CloudFile.SyncState's assembly.");
            Assert.That(exportedReferences.EditorReferences.CodeEditorReferences, Does.Contain(cloudFileReference),
                "Runner-facing model references must include the assembly used by the ProcessDataModel property.");
            var runnerReferences = exportedReferences.EditorReferences.ScriptEngineReferences
                .Select(path => Path.GetFullPath(Path.Combine(home, path))).ToArray();
            var runnerPluginDirectories = ComponentPluginLoader.SupportedPlugins
                .Select(plugin => Path.Combine(home, "Plugins", plugin)).ToArray();
            var runnerScriptOptions = ScriptOptions.Default
                .WithReferences(ScriptOptions.Default.MetadataReferences.Concat(runnerReferences.Select(path => MetadataReference.CreateFromFile(path))))
                .WithMetadataResolver(ScriptMetadataResolver.Default.WithSearchPaths(runnerPluginDirectories));
            var typedCloudOutputDiagnostics = CSharpScript.Create(
                "Pixel.Automation.CloudFile.SyncState state = default; return state;", runnerScriptOptions).Compile();
            Assert.That(typedCloudOutputDiagnostics.Where(item => item.Severity == DiagnosticSeverity.Error), Is.Empty,
                string.Join(Environment.NewLine, typedCloudOutputDiagnostics));

            var actorOnlyPlan = JsonSerializer.Deserialize<WorkflowPlan>(SpecJson.Serialize(workflowPlan), SpecJson.Options)!;
            var actorOnlyTest = actorOnlyPlan.Fixtures.Single().Tests.Single();
            actorOnlyPlan.DataModels["ProcessDataModel.cs"] = "namespace Pixel.Generated.FourPlugin; public class ProcessDataModel {}";
            actorOnlyTest.ScriptVariables.Clear();
            var shellActor = actorOnlyTest.Sequences.SelectMany(sequence => sequence.Actions).Single(action => action.Key == "shell-action");
            var coreScriptActor = new WorkflowActionPlan
            {
                Key = "core-script-action", Component = "Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent",
                Scripts = new() { ["ScriptFile"] = "await System.Threading.Tasks.Task.CompletedTask;" }
            };
            actorOnlyTest.Sequences.Single().Actions = [shellActor, coreScriptActor];
            var actorOnlyPlanPath = Path.Combine(scratch, "plugin-actors-only-plan.json");
            SpecJson.Write(actorOnlyPlanPath, actorOnlyPlan);
            var actorOnlyCompiledPath = Path.Combine(scratch, "plugin-actors-only.json");
            var actorOnlyCompile = RunCli("compile-plan", ["--plan", actorOnlyPlanPath, "--pixel-home", home, "--out", actorOnlyCompiledPath]);
            Assert.That(actorOnlyCompile.ExitCode, Is.Zero, actorOnlyCompile.Output);
            var actorOnlyExportDirectory = Path.Combine(scratch, "plugin-actors-only-export");
            var actorOnlyExport = RunCli("export", ["--spec", actorOnlyCompiledPath, "--context", catalogOutput, "--out", actorOnlyExportDirectory]);
            Assert.That(actorOnlyExport.ExitCode, Is.Zero, actorOnlyExport.Output);
            var actorOnlyReport = SpecJson.Read<AuthoringReport>(actorOnlyExportDirectory + ".report.json");
            var actorOnlyProject = Path.GetDirectoryName(actorOnlyReport.ProjectFile!)!;
            var actorOnlyReferences = serializer.Deserialize<ProjectReferences>(Path.Combine(actorOnlyProject, "1.0.0.0", "References.ref"));
            foreach (var plugin in ComponentPluginLoader.SupportedPlugins)
            {
                var reference = "Plugins/" + plugin + "/" + plugin + ".dll";
                Assert.That(actorOnlyReferences.EditorReferences.ScriptEditorReferences, Does.Not.Contain(reference), plugin);
                Assert.That(actorOnlyReferences.EditorReferences.ScriptEngineReferences, Does.Not.Contain(reference), plugin);
                Assert.That(actorOnlyReferences.EditorReferences.CodeEditorReferences, Does.Not.Contain(reference), plugin);
            }
            var unusedCloudScript = Path.Combine(actorOnlyProject, "1.0.0.0", "Scripts", "UnusedCloudFile.csx");
            File.WriteAllText(unusedCloudScript, "using Pixel.Automation.CloudFile; SyncState unused = default;");
            var unusedScriptVerify = RunCli("verify", ["--project", actorOnlyProject, "--pixel-home", home,
                "--out", Path.Combine(scratch, "actor-only-verify-unused-plugin-script")]);
            Assert.That(unusedScriptVerify.ExitCode, Is.Zero, unusedScriptVerify.Output);
            Assert.That(ReplaceFirstScriptReference(actorOnlyProject, "Scripts/UnusedCloudFile.csx"), Is.True,
                "The generated core script component should have one native ScriptFile reference to replace.");
            var referencedScriptVerify = RunCli("verify", ["--project", actorOnlyProject, "--pixel-home", home,
                "--out", Path.Combine(scratch, "actor-only-verify-referenced-plugin-script")]);
            Assert.That(referencedScriptVerify.ExitCode, Is.EqualTo(2), referencedScriptVerify.Output);
            Assert.That(referencedScriptVerify.Output, Does.Contain("PLUGIN_SCRIPT_DEPENDENCY_MISSING").And
                .Contain("Pixel.Automation.CloudFile").And.Contain("ScriptEngineReferences"));

            var importedControlArgumentPlan = JsonSerializer.Deserialize<WorkflowPlan>(SpecJson.Serialize(actorOnlyPlan), SpecJson.Options)!;
            var importedArgumentTest = importedControlArgumentPlan.Fixtures.Single().Tests.Single();
            var assertionAction = workflowPlan.Fixtures.Single().Tests.Single().Sequences.Single().Actions.Single(action => action.Key == "assertion-action");
            var nestedAssertion = JsonSerializer.Deserialize<WorkflowActionPlan>(JsonSerializer.Serialize(assertionAction, SpecJson.Options), SpecJson.Options)!;
            nestedAssertion.ControlPath.Single().Arguments["SearchRoot"] = new ArgumentSpec
            {
                Mode = "script", TemplateBody = "SyncState status = default; return default;",
                Imports = ["Pixel.Automation.CloudFile"]
            };
            importedArgumentTest.Sequences.Single().Actions = [nestedAssertion];
            var importedArgumentPath = Path.Combine(scratch, "nested-imported-plugin-type-plan.json");
            SpecJson.Write(importedArgumentPath, importedControlArgumentPlan);
            var importedArgumentSpecPath = Path.Combine(scratch, "nested-imported-plugin-type.json");
            var importedArgumentCompile = RunCli("compile-plan", ["--plan", importedArgumentPath, "--pixel-home", home, "--out", importedArgumentSpecPath]);
            Assert.That(importedArgumentCompile.ExitCode, Is.Zero, importedArgumentCompile.Output);
            var importedArgumentExportDirectory = Path.Combine(scratch, "nested-imported-plugin-type-export");
            var importedArgumentExport = RunCli("export", ["--spec", importedArgumentSpecPath, "--context", catalogOutput, "--out", importedArgumentExportDirectory]);
            Assert.That(importedArgumentExport.ExitCode, Is.Zero, importedArgumentExport.Output);
            var importedArgumentReport = SpecJson.Read<AuthoringReport>(importedArgumentExportDirectory + ".report.json");
            var importedArgumentProject = Path.GetDirectoryName(importedArgumentReport.ProjectFile!)!;
            var importedArgumentReferences = serializer.Deserialize<ProjectReferences>(Path.Combine(importedArgumentProject, "1.0.0.0", "References.ref"));
            Assert.That(importedArgumentReferences.EditorReferences.ScriptEngineReferences, Does.Contain(cloudFileReference),
                "The short SyncState type in a nested controlPath argument script must require CloudFile in Runner script references.");
            var fullVerify = RunCli("verify", ["--project", fullProject, "--pixel-home", home, "--out", Path.Combine(scratch, "full-verify")]);
            Assert.That(fullVerify.ExitCode, Is.Zero, fullVerify.Output);
            var explicitContextVerify = RunCli("verify", ["--project", fullProject, "--context", catalogOutput,
                "--out", Path.Combine(scratch, "full-verify-explicit-context")]);
            Assert.That(explicitContextVerify.ExitCode, Is.Zero, explicitContextVerify.Output);
            File.Copy(Path.Combine(catalogOutput, "context.json"), Path.Combine(fullProject, "authoring-context.json"));
            var discoveredContextVerify = RunCli("verify", ["--project", fullProject, "--out", Path.Combine(scratch, "full-verify-discovered-context")]);
            Assert.That(discoveredContextVerify.ExitCode, Is.Zero, discoveredContextVerify.Output);
            var conflictingHome = Path.Combine(scratch, "Different PixelHome");
            Directory.CreateDirectory(Path.Combine(conflictingHome, "Applications"));
            SpecJson.Write(Path.Combine(fullProject, "authoring-context.json"), new AuthoringContext
            {
                PixelHome = conflictingHome,
                ApplicationsDirectory = Path.Combine(conflictingHome, "Applications")
            });
            var explicitHomeWins = RunCli("verify", ["--project", fullProject, "--pixel-home", home,
                "--out", Path.Combine(scratch, "full-verify-explicit-home-precedence")]);
            Assert.That(explicitHomeWins.ExitCode, Is.Zero, explicitHomeWins.Output);
            var fullReferencesPath = Path.Combine(fullProject, "1.0.0.0", "References.ref");
            var cloudModelReference = exportedReferences.EditorReferences.CodeEditorReferences.Single(item =>
                item.EndsWith("Pixel.Automation.CloudFile.dll", StringComparison.OrdinalIgnoreCase));
            exportedReferences.EditorReferences.CodeEditorReferences.Remove(cloudModelReference);
            serializer.Serialize(fullReferencesPath, exportedReferences);
            var missingModelReferenceVerify = RunCli("verify", ["--project", fullProject, "--pixel-home", home,
                "--out", Path.Combine(scratch, "full-verify-missing-cloud-model-reference")]);
            Assert.That(missingModelReferenceVerify.ExitCode, Is.EqualTo(2), missingModelReferenceVerify.Output);
            Assert.That(missingModelReferenceVerify.Output, Does.Contain("PLUGIN_SCRIPT_DEPENDENCY_MISSING").And
                .Contain("Pixel.Automation.CloudFile").And.Contain("CodeEditorReferences"));
            exportedReferences.EditorReferences.CodeEditorReferences.Add(cloudModelReference);
            serializer.Serialize(fullReferencesPath, exportedReferences);
            var bothVerifyOptions = RunCli("verify", ["--project", fullProject, "--pixel-home", home, "--context", catalogOutput,
                "--out", Path.Combine(scratch, "full-verify-conflicting-options")]);
            Assert.That(bothVerifyOptions.ExitCode, Is.EqualTo(2), bothVerifyOptions.Output);
            Assert.That(bothVerifyOptions.Output, Does.Contain("VERIFY_CONTEXT_INVALID").And.Contain("either --context or --pixel-home"));

            var coreScaffoldSpec = new AutomationSpec
            {
                Name = "Plugin Apply Seed", Namespace = "Pixel.Generated.PluginApplySeed", Version = "1.0.0.0",
                Applications = [app.ApplicationId],
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.PluginApplySeed; public class ProcessDataModel {}" }
            };
            var coreSpecPath = Path.Combine(scratch, "core-scaffold.json");
            SpecJson.Write(coreSpecPath, coreScaffoldSpec);
            var scaffoldOut = Path.Combine(scratch, "core-scaffold");
            var scaffold = RunCli("scaffold", ["--spec", coreSpecPath, "--context", catalogOutput, "--out", scaffoldOut]);
            Assert.That(scaffold.ExitCode, Is.Zero, scaffold.Output);
            var scaffoldReport = SpecJson.Read<AuthoringReport>(scaffoldOut + ".report.json");
            var project = Path.GetDirectoryName(scaffoldReport.ProjectFile!)!;
            File.Copy(Path.Combine(catalogOutput, "context.json"), Path.Combine(project, "authoring-context.json"));
            var appendSpec = SpecJson.Read<AutomationSpec>(compiledPath);
            appendSpec.DataModels.Clear(); // The existing project's model files remain authoritative for append.
            var appendSpecPath = Path.Combine(scratch, "four-plugin-append.json");
            SpecJson.Write(appendSpecPath, appendSpec);

            // Preserve an existing control pin while the approved append proposes a separate new pin.
            var refsPath = Path.Combine(project, "1.0.0.0", "References.ref");
            var refs = serializer.Deserialize<ProjectReferences>(refsPath);
            refs.ControlReferences.Add(new ControlReference(app.ApplicationId, controlIds[1], Version.Parse("1.2.0.0")));
            serializer.Serialize(refsPath, refs);
            var initialPin = refs.ControlReferences.Single(item => item.ApplicationId == app.ApplicationId && item.ControlId == controlIds[1]);
            var missingDependencySnapshot = Snapshot(project);
            var missingDependencyPlan = RunCli("project-plan", ["--project", project, "--version", "1.0.0.0", "--spec", appendSpecPath,
                "--context", catalogOutput, "--out", Path.Combine(scratch, "missing-plugin-reference-plan.json")]);
            Assert.That(missingDependencyPlan.ExitCode, Is.EqualTo(2), missingDependencyPlan.Output);
            Assert.That(missingDependencyPlan.Output, Does.Contain("PLUGIN_SCRIPT_DEPENDENCY_MISSING").And.Contain("ScriptEngineReferences"));
            Assert.That(Snapshot(project), Is.EqualTo(missingDependencySnapshot), "Missing plugin script references must fail before project writes.");
            foreach (var plugin in ComponentPluginLoader.SupportedPlugins)
            {
                var pluginReference = "Plugins/" + plugin + "/" + plugin + ".dll";
                refs.EditorReferences.ScriptEditorReferences.Add(pluginReference);
                refs.EditorReferences.ScriptEngineReferences.Add(pluginReference);
            }
            serializer.Serialize(refsPath, refs);
            var scriptReferencesBefore = JsonSerializer.Serialize(new
            {
                refs.EditorReferences.CommonEditorReferences,
                refs.EditorReferences.CodeEditorReferences,
                refs.EditorReferences.ScriptEditorReferences,
                refs.EditorReferences.ScriptEngineReferences,
                refs.EditorReferences.ScriptImports,
                refs.EditorReferences.WhiteListedReferences
            }, SpecJson.Options);
            var originalProjectSnapshot = Snapshot(project);

            var shellPlugin = "Pixel.Automation.Windows.Shell";
            var shellPath = Path.Combine(home, "Plugins", shellPlugin, shellPlugin + ".dll");
            var temporarilyRemoved = shellPath + ".disabled";
            File.Move(shellPath, temporarilyRemoved);
            try
            {
                var unavailablePlan = RunCli("project-plan", ["--project", project, "--version", "1.0.0.0", "--spec", appendSpecPath,
                    "--context", catalogOutput, "--out", Path.Combine(scratch, "unavailable-plugin-approval.json")]);
                Assert.That(unavailablePlan.ExitCode, Is.EqualTo(2), unavailablePlan.Output);
                Assert.That(unavailablePlan.Output, Does.Contain("COMPONENT_PLUGIN_UNAVAILABLE").And.Contain(shellPlugin).And.Contain(shellPath));
                Assert.That(Snapshot(project), Is.EqualTo(originalProjectSnapshot), "Unavailable optional plugin planning must make no native project writes.");

                var coreOnlyPlan = CreateCoreOnlyPlan(app.ApplicationId);
                var coreOnlyPlanPath = Path.Combine(scratch, "core-only-plan.json");
                SpecJson.Write(coreOnlyPlanPath, coreOnlyPlan);
                var coreOnlyOutput = Path.Combine(scratch, "core-only-compiled.json");
                var coreOnly = RunCli("compile-plan", ["--plan", coreOnlyPlanPath, "--pixel-home", home, "--out", coreOnlyOutput]);
                Assert.That(coreOnly.ExitCode, Is.Zero, coreOnly.Output);
            }
            finally { File.Move(temporarilyRemoved, shellPath); }

            var approvalPath = Path.Combine(scratch, "plugin-append-approval.json");
            var planResult = RunCli("project-plan", ["--project", project, "--version", "1.0.0.0", "--spec", appendSpecPath,
                "--context", catalogOutput, "--out", approvalPath]);
            Assert.That(planResult.ExitCode, Is.Zero, planResult.Output);
            var approval = SpecJson.Read<ProjectAppendPlan>(approvalPath);
            Assert.That(approval.SelectedControlCaptures, Has.Count.EqualTo(1));
            Assert.That(approval.SelectedControlCaptures!.Single().ControlId, Is.EqualTo(controlIds[0]));
            Assert.That(approval.SelectedControlCaptures!.Single().Disposition, Is.EqualTo("proposed pin"));
            Assert.That(Snapshot(project), Is.EqualTo(originalProjectSnapshot), "Project planning must be read-only.");
            var applyReportPath = Path.Combine(scratch, "plugin-append-report.json");
            var applyResult = RunCli("project-apply", ["--project", project, "--version", "1.0.0.0", "--spec", appendSpecPath,
                "--context", catalogOutput, "--plan", approvalPath, "--out", applyReportPath]);
            Assert.That(applyResult.ExitCode, Is.Zero, applyResult.Output);
            var refsAfter = serializer.Deserialize<ProjectReferences>(refsPath);
            var scriptReferencesAfter = JsonSerializer.Serialize(new
            {
                refsAfter.EditorReferences.CommonEditorReferences,
                refsAfter.EditorReferences.CodeEditorReferences,
                refsAfter.EditorReferences.ScriptEditorReferences,
                refsAfter.EditorReferences.ScriptEngineReferences,
                refsAfter.EditorReferences.ScriptImports,
                refsAfter.EditorReferences.WhiteListedReferences
            }, SpecJson.Options);
            Assert.That(scriptReferencesAfter, Is.EqualTo(scriptReferencesBefore));
            Assert.That(refsAfter.ControlReferences.Any(item => item.ApplicationId == initialPin.ApplicationId &&
                item.ControlId == initialPin.ControlId && item.Version == initialPin.Version), Is.True,
                "An unrelated existing control pin must survive plugin apply.");
            Assert.That(refsAfter.ControlReferences.Any(item => item.ApplicationId == app.ApplicationId &&
                item.ControlId == controlIds[0] && item.Version?.ToString() == approval.SelectedControlCaptures!.Single().Version), Is.True,
                "The only new pin must match selected capture evidence shown in the plan.");

            var applyVerify = RunCli("verify", ["--project", project, "--pixel-home", home, "--out", Path.Combine(scratch, "apply-verify")]);
            Assert.That(applyVerify.ExitCode, Is.Zero, applyVerify.Output);
            var missingCloudReference = refsAfter.EditorReferences.ScriptEngineReferences.Single(item => item.EndsWith("Pixel.Automation.CloudFile.dll", StringComparison.OrdinalIgnoreCase));
            refsAfter.EditorReferences.ScriptEditorReferences.Remove(missingCloudReference);
            refsAfter.EditorReferences.ScriptEngineReferences.Remove(missingCloudReference);
            serializer.Serialize(refsPath, refsAfter);
            var missingReferenceVerify = RunCli("verify", ["--project", project, "--pixel-home", home,
                "--out", Path.Combine(scratch, "apply-verify-missing-cloud-reference")]);
            Assert.That(missingReferenceVerify.ExitCode, Is.EqualTo(2), missingReferenceVerify.Output);
            Assert.That(missingReferenceVerify.Output, Does.Contain("PLUGIN_SCRIPT_DEPENDENCY_MISSING").And.Contain("Pixel.Automation.CloudFile"));
            refsAfter.EditorReferences.ScriptEditorReferences.Add(missingCloudReference);
            refsAfter.EditorReferences.ScriptEngineReferences.Add(missingCloudReference);
            serializer.Serialize(refsPath, refsAfter);
            var inspected = RunCli("project-inspect", ["--project", project, "--version", "1.0.0.0", "--pixel-home", home,
                "--out", Path.Combine(scratch, "plugin-project-inspect.json")]);
            Assert.That(inspected.ExitCode, Is.Zero, inspected.Output);
            Assert.That(SpecJson.Read<ProjectInspection>(Path.Combine(scratch, "plugin-project-inspect.json")).Fixtures, Has.Count.EqualTo(1));
            var processText = string.Join("\n", Directory.GetFiles(Path.Combine(project, "1.0.0.0", "TestCases"), "*.proc", SearchOption.AllDirectories)
                .Select(File.ReadAllText));
            Assert.That(processText, Does.Contain("Pixel.Automation.Window.Management.Components.GetForegroundWindowActorComponent"));
            Assert.That(processText, Does.Contain("Pixel.Automation.Windows.Shell.OpenExplorerWindowActorComponent"));
            Assert.That(processText, Does.Contain("Pixel.Automation.CloudFile.GetSyncStatusActorComponent"));
            Assert.That(processText, Does.Contain("Pixel.Automation.Assertions.Components.AssertIsVisibleActorComponent"));
        }
        finally
        {
            try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static WorkflowPlan CreateWorkflow(string applicationId, string controlId)
    {
        using var literalPath = JsonDocument.Parse("\".\"");
        using var cloudPath = JsonDocument.Parse("\"C:\\\\Pixel\\\\sync-check.txt\"");
        return new WorkflowPlan
        {
            Name = "Four Plugin Workflow", Namespace = "Pixel.Generated.FourPlugin", Version = "1.0.0.0",
            Applications = [applicationId],
            DataModels = new() { ["ProcessDataModel.cs"] = "using Pixel.Automation.CloudFile; namespace Pixel.Generated.FourPlugin; public class ProcessDataModel { public SyncState LastSyncStatus { get; set; } }" },
            Fixtures = [new WorkflowFixturePlan
            {
                Key = "four-plugin-fixture",
                Tests = [new WorkflowTestPlan
                {
                    Key = "four-plugin-case", Name = "Four plugin smoke", DataSource = "empty", ScriptVariables =
                    [
                        new ScriptVariablePlan { Name = "syncStatus", Type = "Pixel.Automation.CloudFile.SyncState" },
                        new ScriptVariablePlan { Name = "foregroundWindow", Type = "Pixel.Automation.Core.Models.ApplicationWindow" }
                    ],
                    Sequences = [new SequencePlan
                    {
                        Key = "four-plugin-actions", Name = "Four plugin actions", Application = applicationId,
                        Actions =
                        [
                            new WorkflowActionPlan
                            {
                                Key = "window-action", Component = "Pixel.Automation.Window.Management.Components.GetForegroundWindowActorComponent",
                                Outputs = new() { ["ForeGroundWindow"] = "foregroundWindow" }
                            },
                            new WorkflowActionPlan
                            {
                                Key = "shell-action", Component = "Pixel.Automation.Windows.Shell.OpenExplorerWindowActorComponent",
                                Arguments = new() { ["Path"] = new ArgumentSpec { Type = "System.String", Mode = "literal", Value = literalPath.RootElement.Clone() } }
                            },
                            new WorkflowActionPlan
                            {
                                Key = "cloud-action", Component = "Pixel.Automation.CloudFile.GetSyncStatusActorComponent",
                                Arguments = new() { ["Path"] = new ArgumentSpec { Type = "System.String", Mode = "literal", Value = cloudPath.RootElement.Clone() } },
                                Outputs = new() { ["Status"] = "syncStatus" }
                            },
                            new WorkflowActionPlan
                            {
                                Key = "assertion-action", Component = "Pixel.Automation.Assertions.Components.AssertIsVisibleActorComponent",
                                ControlPath = [new ControlSpec { Resource = applicationId + "/" + controlId + "@1.2.0.0" }]
                            }
                        ]
                    }]
                }]
            }]
        };
    }

    private static WorkflowPlan CreateCoreOnlyPlan(string applicationId) => new()
    {
        Name = "Core Only Workflow", Namespace = "Pixel.Generated.CoreOnly", Version = "1.0.0.0",
        Applications = [applicationId],
        Fixtures = [new WorkflowFixturePlan
        {
            Key = "core-only-fixture", Tests = [new WorkflowTestPlan
            {
                Key = "core-only-case", DataSource = "empty", Sequences = [new SequencePlan
                {
                    Key = "core-sequence", Name = "Core actions", Application = applicationId,
                    Actions = [new WorkflowActionPlan
                    {
                        Key = "core-script", Component = "Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent",
                        Scripts = new() { ["ScriptFile"] = "await System.Threading.Tasks.Task.CompletedTask;" }
                    }]
                }]
            }]
        }]
    };

    private static (int ExitCode, string Output) RunCli(string command, IEnumerable<string> options)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Pixel.Automation.Authoring.Cli.dll"));
        start.ArgumentList.Add(command);
        foreach (var option in options) start.ArgumentList.Add(option);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.That(process.WaitForExit(120_000), Is.True, $"CLI command '{command}' should finish within two minutes.");
        Task.WaitAll(stdout, stderr);
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private static void CopyRootDlls(string source, string destination)
    {
        foreach (var path in Directory.GetFiles(source, "*.dll", SearchOption.TopDirectoryOnly))
            File.Copy(path, Path.Combine(destination, Path.GetFileName(path)));
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var child in Directory.GetDirectories(source)) CopyDirectory(child, Path.Combine(destination, Path.GetFileName(child)));
    }

    private static bool ReplaceFirstScriptReference(string project, string replacement)
    {
        foreach (var processFile in Directory.GetFiles(Path.Combine(project, "1.0.0.0"), "*.proc", SearchOption.AllDirectories))
        {
            var document = JsonNode.Parse(File.ReadAllText(processFile));
            var replaced = false;
            bool Visit(JsonNode? node)
            {
                if (node is JsonObject obj)
                {
                    foreach (var property in obj.ToArray())
                    {
                        if (string.Equals(property.Key, "ScriptFile", StringComparison.OrdinalIgnoreCase) &&
                            property.Value is JsonValue value && value.TryGetValue<string>(out var scriptPath) &&
                            scriptPath.EndsWith(".csx", StringComparison.OrdinalIgnoreCase))
                        {
                            obj[property.Key] = replacement;
                            return true;
                        }
                        if (Visit(property.Value)) return true;
                    }
                }
                else if (node is JsonArray array)
                {
                    foreach (var child in array)
                        if (Visit(child)) return true;
                }
                return false;
            }
            replaced = Visit(document);
            if (!replaced) continue;
            File.WriteAllText(processFile, document!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        return false;
    }

    private static Dictionary<string, string> Snapshot(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .ToDictionary(path => Path.GetRelativePath(root, path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparer.OrdinalIgnoreCase);
}
