using System.Diagnostics;
using System.Text.Json;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Web.Playwright.Components;
using Pixel.Automation.Core.Components.Entities;
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring.Tests;

public class ProjectScaffoldTests
{
    [Test]
    public void NewProjectsIncludeOnlyProvidersForSelectedApplicationTypes()
    {
        var root = Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..")),
            ".builds", "reference-provider-selection-" + Guid.NewGuid().ToString("N"));
        try
        {
            var applications = Path.Combine(root, "Applications");
            Directory.CreateDirectory(applications);
            MaterializeRuntime(root);
            void CopyRuntimeAssembly(string source, string relative)
            {
                var target = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target, overwrite: true);
            }
            CopyRuntimeAssembly(typeof(Pixel.Automation.UIA.Components.WinApplicationEntity).Assembly.Location,
                "plugins/Pixel.Automation.UIA.Components/Pixel.Automation.UIA.Components.dll");
            CopyRuntimeAssembly(typeof(Pixel.Windows.Automation.AutomationElement).Assembly.Location,
                "plugins/Pixel.Automation.UIA.Components/" + Path.GetFileName(typeof(Pixel.Windows.Automation.AutomationElement).Assembly.Location));
            File.WriteAllText(Path.Combine(root, "appsettings.json"),
                "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\",\"defaultEditorReferences\":[\"refs/System.Runtime.dll\"],\"defaultCodeReferences\":[\"refs/Pixel.Automation.Core.dll\"],\"defaultScriptReferences\":[]}} ");

            var web = new ApplicationAuthoringService(applications).Ensure(
                new("web", "playwright", "Web Application", "https://example.test", "Chrome", ["Home"]));
            var windowsApp = new Pixel.Automation.UIA.Components.WinApplication
            {
                ApplicationName = "Windows Application",
                ExecutablePath = Path.Combine(root, "fixture-app.exe")
            };
            var windowsId = windowsApp.ApplicationId;
            var windowsDirectory = Path.Combine(applications, windowsId);
            Directory.CreateDirectory(windowsDirectory);
            new NativeSerializer().Serialize(Path.Combine(windowsDirectory, windowsId + ".app"),
                new Pixel.Automation.Core.Models.ApplicationDescription(windowsApp));

            var catalogDirectory = Path.Combine(root, "catalog");
            var catalog = RunCli("catalog", ["--pixel-home", root, "--applications", applications, "--out", catalogDirectory]);
            Assert.That(catalog.ExitCode, Is.Zero, catalog.Output);
            var specPath = Path.Combine(root, "provider-project.json");
            var spec = new AutomationSpec
            {
                Name = "Provider Selection", Namespace = "Pixel.Generated.ProviderSelection",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.ProviderSelection; public class ProcessDataModel {}" }
            };
            string[] CreateAndRead(string suffix, params string[] selected)
            {
                spec.Applications = selected.ToList();
                SpecJson.Write(specPath, spec);
                var output = Path.Combine(root, suffix);
                var result = RunCli("scaffold", ["--spec", specPath, "--context", catalogDirectory, "--out", output]);
                Assert.That(result.ExitCode, Is.Zero, result.Output);
                var report = SpecJson.Read<AuthoringReport>(output + ".report.json");
                var versionDirectory = Path.Combine(Path.GetDirectoryName(report.ProjectFile!)!, "1.0.0.0");
                var refs = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(versionDirectory, "References.ref"));
                return refs.EditorReferences.ScriptEngineReferences.ToArray();
            }

            var webOnly = CreateAndRead("WebOnly", web.ApplicationId);
            Assert.That(webOnly.Any(path => path.Contains("Pixel.Automation.Web.Playwright.Components", StringComparison.Ordinal)), Is.True);
            Assert.That(webOnly.Any(path => path.Contains("Pixel.Automation.UIA.Components", StringComparison.Ordinal)), Is.False,
                "An unselected UIA application in the catalog must not contribute its provider references.");
            var windowsOnly = CreateAndRead("WindowsOnly", windowsId);
            Assert.That(windowsOnly.Any(path => path.Contains("Pixel.Automation.UIA.Components", StringComparison.Ordinal)), Is.True);
            Assert.That(windowsOnly.Any(path => path.Contains("Pixel.Automation.Web.Playwright.Components", StringComparison.Ordinal)), Is.False);
            var both = CreateAndRead("BothApplications", web.ApplicationId, windowsId);
            Assert.That(both.Any(path => path.Contains("Pixel.Automation.Web.Playwright.Components", StringComparison.Ordinal)), Is.True);
            Assert.That(both.Any(path => path.Contains("Pixel.Automation.UIA.Components", StringComparison.Ordinal)), Is.True);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Test]
    public void CliPlansAndAppliesNativeFixtureAndTestAppends()
    {
        const string version = "1.0.0.0";
        var root = Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..")),
            ".builds", "m2-a1-append-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var applications = Path.Combine(root, "Applications");
            Directory.CreateDirectory(applications);
            MaterializeRuntime(root);
            File.WriteAllText(Path.Combine(root, "appsettings.json"),
                """{"applicationSettings":{"applicationDirectory":"Applications","defaultEditorReferences":["refs/System.Runtime.dll"],"defaultCodeReferences":["refs/Pixel.Automation.Core.dll"],"defaultScriptReferences":["refs/System.Runtime.dll"]}}""");
            var context = Path.Combine(root, "catalog");
            var catalog = RunCli("catalog", ["--pixel-home", root, "--applications", applications, "--out", context]);
            Assert.That(catalog.ExitCode, Is.Zero, catalog.Output);
            var scaffoldSpec = new AutomationSpec
            {
                Name = "Append Verification", Namespace = "Pixel.Generated.AppendVerification",
                DataModels = new()
                {
                    ["ProcessDataModel.cs"] = "namespace Pixel.Generated.AppendVerification; public class ProcessDataModel {}",
                    ["Row.cs"] = "namespace Pixel.Generated.AppendVerification; public class Row { public int Amount { get; set; } }"
                }
            };
            var scaffoldInput = Path.Combine(root, "scaffold.json");
            SpecJson.Write(scaffoldInput, scaffoldSpec);
            var scaffold = Path.Combine(root, "scaffold");
            var created = RunCli("scaffold", ["--spec", scaffoldInput, "--context", context, "--out", scaffold]);
            Assert.That(created.ExitCode, Is.Zero, created.Output);
            var report = SpecJson.Read<AuthoringReport>(scaffold + ".report.json");
            var project = Path.GetDirectoryName(report.ProjectFile!)!;
            var versionDirectory = Path.Combine(project, version);
            var refsPath = Path.Combine(versionDirectory, "References.ref");
            var native = new NativeSerializer();

            var initial = Snapshot(project);
            var first = Request("fixture", "first", "first-source", "int offset = 10;",
                "if (Amount + offset != 11 && Amount + offset != 12) throw new System.Exception(\"Bad row\");");
            Append("new-fixture", first);
            var fixtureId = native.Deserialize<ProjectReferences>(refsPath).Fixtures.Single();
            var fixtureDirectory = Path.Combine(versionDirectory, "TestCases", fixtureId);
            var fixtureFile = Path.Combine(fixtureDirectory, fixtureId + ".fixture");
            var fixture = native.Deserialize<TestFixture>(fixtureFile);
            var firstId = fixture.TestCases.Single();
            var initialCaseMap = SpecJson.Read<Dictionary<string, System.Text.Json.JsonElement>>(Path.Combine(versionDirectory, "Temp", ".pixel-authoring-cases.json"));
            Assert.That(initialCaseMap.ContainsKey("first"), Is.True, "Append should persist the logical case binding used for future structured scenario comparisons.");
            Assert.That(initialCaseMap["first"].GetProperty("fixtureId").GetString(), Is.EqualTo(fixtureId));
            Assert.That(initialCaseMap["first"].GetProperty("testId").GetString(), Is.EqualTo(firstId));
            Assert.That(fixture.Order, Is.EqualTo(1));
            Assert.That(native.Deserialize<Pixel.Automation.Core.Entity>(Path.Combine(fixtureDirectory, fixtureId + ".proc")).Tag,
                Is.EqualTo(fixtureId));
            var afterFirst = Snapshot(project);
            foreach (var (path, hash) in initial.Where(entry => !entry.Key.EndsWith("References.ref", StringComparison.Ordinal) &&
                         !entry.Key.EndsWith("provenance.json", StringComparison.OrdinalIgnoreCase) &&
                !entry.Key.EndsWith(".pixel-authoring-cases.json", StringComparison.OrdinalIgnoreCase)))
                Assert.That(afterFirst[path], Is.EqualTo(hash), path);

            // Designer-created cases with no selected data source are valid members of
            // a project. They remain non-runnable while sourced cases can still verify
            // and accept subsequent authoring operations.
            var unassignedIds = new[] { Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), Guid.NewGuid().ToString() };
            foreach (var unassignedId in unassignedIds)
            {
                var caseDirectory = Path.Combine(fixtureDirectory, unassignedId);
                Directory.CreateDirectory(caseDirectory);
                var unassignedCase = new TestCase { FixtureId = fixtureId, TestCaseId = unassignedId,
                    DisplayName = "Unassigned " + unassignedId, Order = fixture.TestCases.Count + 1,
                    IsMuted = false, TestDataId = null,
                    ScriptFile = $"TestCases/{fixtureId}/{unassignedId}/{unassignedId}.csx" };
                fixture.TestCases.Add(unassignedId);
                native.Serialize(Path.Combine(caseDirectory, unassignedId + ".test"), unassignedCase);
                native.Serialize<Pixel.Automation.Core.Entity>(Path.Combine(caseDirectory, unassignedId + ".proc"),
                    new Pixel.Automation.Core.Entity(unassignedCase.DisplayName, unassignedId));
                File.WriteAllText(Path.Combine(caseDirectory, unassignedId + ".csx"), "");
            }
            var emptySourceCasePath = Path.Combine(fixtureDirectory, unassignedIds[1], unassignedIds[1] + ".test");
            var emptySourceCase = native.Deserialize<TestCase>(emptySourceCasePath);
            emptySourceCase.TestDataId = "";
            native.Serialize(emptySourceCasePath, emptySourceCase);
            native.Serialize(fixtureFile, fixture);
            var unassignedVerify = RunCli("verify", ["--project", project, "--context", context,
                "--out", Path.Combine(root, "verify-unassigned-and-sourced")]);
            Assert.That(unassignedVerify.ExitCode, Is.Zero, unassignedVerify.Output);
            Assert.That(SpecJson.Read<AuthoringReport>(Path.Combine(root, "verify-unassigned-and-sourced", "report.json")).ProjectState,
                Is.EqualTo("runnable"));

            var unassignedCasePath = Path.Combine(fixtureDirectory, unassignedIds[0], unassignedIds[0] + ".test");
            var unassignedCaseMetadata = native.Deserialize<TestCase>(unassignedCasePath);
            unassignedCaseMetadata.TestDataId = "not-registered-source";
            native.Serialize(unassignedCasePath, unassignedCaseMetadata);
            var unknownSource = RunCli("verify", ["--project", project, "--context", context,
                "--out", Path.Combine(root, "verify-unknown-source")]);
            Assert.That(unknownSource.ExitCode, Is.EqualTo(2), unknownSource.Output);
            Assert.That(unknownSource.Output, Does.Contain("SOURCE_NOT_IN_MANIFEST").And.Contain(unassignedIds[0])
                .And.Contain(fixtureId).And.Contain("not-registered-source"));
            unassignedCaseMetadata.TestDataId = null;
            native.Serialize(unassignedCasePath, unassignedCaseMetadata);

            var whitespaceCasePath = Path.Combine(fixtureDirectory, unassignedIds[1], unassignedIds[1] + ".test");
            var whitespaceCaseMetadata = native.Deserialize<TestCase>(whitespaceCasePath);
            whitespaceCaseMetadata.TestDataId = " \t ";
            native.Serialize(whitespaceCasePath, whitespaceCaseMetadata);
            var whitespaceSource = RunCli("verify", ["--project", project, "--context", context,
                "--out", Path.Combine(root, "verify-whitespace-source")]);
            Assert.That(whitespaceSource.ExitCode, Is.EqualTo(2), whitespaceSource.Output);
            Assert.That(whitespaceSource.Output, Does.Contain("SOURCE_NOT_IN_MANIFEST").And.Contain(unassignedIds[1]).And.Contain(fixtureId));
            whitespaceCaseMetadata.TestDataId = "";
            native.Serialize(whitespaceCasePath, whitespaceCaseMetadata);

            File.WriteAllText(Path.Combine(fixtureDirectory, unassignedIds[0], unassignedIds[0] + ".csx"),
                "if (Amount == 1) throw new System.Exception(\"row-dependent\");");
            var rowDependent = RunCli("verify", ["--project", project, "--context", context,
                "--out", Path.Combine(root, "verify-row-dependent-unassigned")]);
            Assert.That(rowDependent.ExitCode, Is.EqualTo(2), rowDependent.Output);
            Assert.That(rowDependent.Output, Does.Contain("SCRIPT_COMPILATION").And.Contain(unassignedIds[0]).And.Contain(fixtureId)
                .And.Contain("EmptyModel").And.Contain("compatible registered source").And.Contain("Amount").And.Contain("CS0103"));
            Assert.That(rowDependent.Output, Does.Not.Contain("UNASSIGNED_CASE_REQUIRES_DATA_SOURCE"));
            File.WriteAllText(Path.Combine(fixtureDirectory, unassignedIds[0], unassignedIds[0] + ".csx"), "int value = ;");
            var malformedScript = RunCli("verify", ["--project", project, "--context", context,
                "--out", Path.Combine(root, "verify-malformed-unassigned")]);
            Assert.That(malformedScript.ExitCode, Is.EqualTo(2), malformedScript.Output);
            Assert.That(malformedScript.Output, Does.Contain("SCRIPT_COMPILATION").And.Contain(unassignedIds[0]).And.Contain(fixtureId)
                .And.Contain("EmptyModel").And.Contain("Compiler error:").And.Contain("error CS"));
            Assert.That(malformedScript.Output, Does.Not.Contain("UNASSIGNED_CASE_REQUIRES_DATA_SOURCE"));
            File.WriteAllText(Path.Combine(fixtureDirectory, unassignedIds[0], unassignedIds[0] + ".csx"), "");

            var firstMetadataPath = Path.Combine(fixtureDirectory, firstId, firstId + ".test");
            var firstMetadata = native.Deserialize<TestCase>(firstMetadataPath);
            var registeredSourceId = firstMetadata.TestDataId;
            var firstProcessPath = Path.Combine(fixtureDirectory, firstId, firstId + ".proc");
            var registeredProcess = File.ReadAllBytes(firstProcessPath);
            firstMetadata.TestDataId = null;
            native.Serialize(firstMetadataPath, firstMetadata);
            native.Serialize<Pixel.Automation.Core.Entity>(firstProcessPath,
                new Pixel.Automation.Core.Entity(firstMetadata.DisplayName, firstId));
            var onlyUnassignedVerify = RunCli("verify", ["--project", project, "--context", context,
                "--out", Path.Combine(root, "verify-not-runnable")]);
            Assert.That(onlyUnassignedVerify.ExitCode, Is.Zero, onlyUnassignedVerify.Output);
            Assert.That(onlyUnassignedVerify.Output, Does.Contain("no eligible tests"));
            Assert.That(SpecJson.Read<AuthoringReport>(Path.Combine(root, "verify-not-runnable", "report.json")).ProjectState,
                Is.EqualTo("not-runnable"));
            firstMetadata.TestDataId = registeredSourceId;
            native.Serialize(firstMetadataPath, firstMetadata);
            File.WriteAllBytes(firstProcessPath, registeredProcess);

            // Simulate a native editor changing unrelated metadata and fixture initialization.
            fixture.Description = "Preserve this native edit";
            native.Serialize(fixtureFile, fixture);
            var firstPath = Path.Combine(fixtureDirectory, firstId, firstId + ".test");
            var firstNative = native.Deserialize<TestCase>(firstPath);
            firstNative.Order = 9;
            native.Serialize(firstPath, firstNative);
            File.WriteAllText(Path.Combine(versionDirectory, fixture.ScriptFile), "int offset = 10; int liveValue = 42;");

            var beforeSecond = Snapshot(project);
            var provenancePath = Path.Combine(versionDirectory, "Temp", "provenance.json");
            var provenanceCountBeforeSecond = SpecJson.Read<Dictionary<string, StepOrigin>>(provenancePath).Count;
            var second = Request("fixture", "second", "second-source", "",
                "if (liveValue != 42 || Amount < 1) throw new System.Exception(\"Live fixture setup missing\");");
            var secondPlan = Append("append-test", second, fixtureId);
            var updated = native.Deserialize<TestFixture>(fixtureFile);
            Assert.That(updated.Description, Is.EqualTo(fixture.Description));
            Assert.That(updated.TestCases, Has.Count.EqualTo(5));
            Assert.That(updated.TestCases[0], Is.EqualTo(firstId));
            var secondId = updated.TestCases.Single(id =>
                native.Deserialize<TestCase>(Path.Combine(fixtureDirectory, id, id + ".test")).DisplayName == "second");
            var secondNative = native.Deserialize<TestCase>(Path.Combine(fixtureDirectory, secondId, secondId + ".test"));
            Assert.That(secondNative.Order, Is.EqualTo(10));
            Assert.That(secondNative.FixtureId, Is.EqualTo(fixtureId));
            var caseMapAfterSecond = SpecJson.Read<Dictionary<string, System.Text.Json.JsonElement>>(Path.Combine(versionDirectory, "Temp", ".pixel-authoring-cases.json"));
            Assert.That(caseMapAfterSecond.ContainsKey("second"), Is.True);
            Assert.That(caseMapAfterSecond["second"].GetProperty("fixtureId").GetString(), Is.EqualTo(fixtureId));
            Assert.That(caseMapAfterSecond["second"].GetProperty("testId").GetString(), Is.EqualTo(secondId));
            Assert.That(secondPlan.Changes.Where(change => change.Operation == "update").Select(change => change.Path),
                Is.EquivalentTo(new[] { $"{version}/References.ref", $"{version}/TestCases/{fixtureId}/{fixtureId}.fixture", $"{version}/Temp/provenance.json", $"{version}/Temp/.pixel-authoring-cases.json" }));
            Assert.That(SpecJson.Read<Dictionary<string, StepOrigin>>(provenancePath).Count, Is.GreaterThan(provenanceCountBeforeSecond));
            var afterSecond = Snapshot(project);
            foreach (var (path, hash) in beforeSecond.Where(entry =>
                !entry.Key.EndsWith("References.ref", StringComparison.Ordinal) && !entry.Key.EndsWith(".fixture", StringComparison.Ordinal) &&
                !entry.Key.EndsWith("provenance.json", StringComparison.OrdinalIgnoreCase) &&
                !entry.Key.EndsWith(".pixel-authoring-cases.json", StringComparison.OrdinalIgnoreCase)))
                Assert.That(afterSecond[path], Is.EqualTo(hash), path);

            var revisionSpec = Path.Combine(root, "revision-probe.json");
            var revisionPlanPath = Path.Combine(root, "revision-probe-plan.json");
            SpecJson.Write(revisionSpec, Request("revision-probe-fixture", "revision-probe-case", "revision-probe-source", "",
                "if (Amount < 1) throw new System.Exception(\"Revision probe\");"));
            var revisionPlan = RunCli("project-plan", ["--project", project, "--version", version, "--spec", revisionSpec,
                "--context", context, "--out", revisionPlanPath]);
            Assert.That(revisionPlan.ExitCode, Is.Zero, revisionPlan.Output);
            var externalReport = Path.Combine(root, "inspection.json");
            var writtenReport = RunCli("project-inspect", ["--project", project, "--version", version, "--out", externalReport]);
            Assert.That(writtenReport.ExitCode, Is.Zero, writtenReport.Output);
            var inspectedByCli = SpecJson.Read<ProjectInspection>(externalReport);
            var plannedByCli = SpecJson.Read<ProjectAppendPlan>(revisionPlanPath);
            Assert.That(inspectedByCli.Version, Is.EqualTo(version));
            Assert.That(inspectedByCli.Revision, Is.EqualTo(plannedByCli.BaseRevision),
                "Inspection and planning must report the same revision for the same project version and file state.");

            updated.Order = 15;
            native.Serialize(fixtureFile, updated);
            var beforeThird = Snapshot(project);
            var third = new AutomationSpec
            {
                Fixtures = [new()
                {
                    Key = "new-fixture", Name = "New fixture",
                    Tests = [new() { Key = "third", Name = "Third", DataSource = "empty" }]
                }]
            };
            Append("second-fixture", third);
            var finalRefs = native.Deserialize<ProjectReferences>(refsPath);
            Assert.That(finalRefs.Fixtures, Has.Count.EqualTo(2));
            Assert.That(finalRefs.Fixtures[0], Is.EqualTo(fixtureId));
            var thirdFixture = finalRefs.Fixtures[1];
            Assert.That(native.Deserialize<TestFixture>(Path.Combine(versionDirectory, "TestCases", thirdFixture,
                thirdFixture + ".fixture")).Order, Is.EqualTo(16));
            Assert.That(finalRefs.TestDataSources.Select(group => group.GroupName),
                Is.EqualTo(new[] { "Group-1", "Generated" }));
            var afterThird = Snapshot(project);
            foreach (var (path, hash) in beforeThird.Where(entry => !entry.Key.EndsWith("References.ref", StringComparison.Ordinal) &&
                         !entry.Key.EndsWith(".pixel-authoring-cases.json", StringComparison.OrdinalIgnoreCase)))
                Assert.That(afterThird[path], Is.EqualTo(hash), path);

            var invalid = Request("bad-fixture", "bad-test", "bad-source", "", "ThisDoesNotCompile();");
            var invalidInput = Path.Combine(root, "bad.json");
            var invalidPlan = Path.Combine(root, "bad-plan.json");
            SpecJson.Write(invalidInput, invalid);
            var rejected = RunCli("project-plan", ["--project", project, "--version", version, "--spec", invalidInput,
                "--context", context, "--out", invalidPlan]);
            Assert.That(rejected.ExitCode, Is.EqualTo(2), rejected.Output);
            Assert.That(rejected.Output, Does.Contain("SCRIPT_COMPILATION"));
            Assert.That(File.Exists(invalidPlan), Is.False);
            Assert.That(Snapshot(project), Is.EqualTo(afterThird));

            // An approved plan still has to pass staged verification during apply.
            var applyInput = Path.Combine(root, "apply-validation.json");
            var applyPlan = Path.Combine(root, "apply-validation-plan.json");
            var applyOutput = Path.Combine(root, "apply-validation-result.json");
            SpecJson.Write(applyInput, Request("validation-fixture", "validation-test", "validation-source", "",
                "if (Amount < 1) throw new System.Exception(\"Invalid row\");"));
            string[] applyArgs = ["--project", project, "--version", version, "--spec", applyInput, "--context", context];
            var prepared = RunCli("project-plan", [.. applyArgs, "--out", applyPlan]);
            Assert.That(prepared.ExitCode, Is.Zero, prepared.Output);
            var runtimeAssembly = Path.Combine(root, "refs", "System.Runtime.dll");
            File.Delete(runtimeAssembly);
            var failedApply = RunCli("project-apply", [.. applyArgs, "--plan", applyPlan, "--out", applyOutput]);
            Assert.That(failedApply.ExitCode, Is.EqualTo(2), failedApply.Output);
            Assert.That(failedApply.Output, Does.Contain("DESIGNER_REFERENCE_MISSING"));
            Assert.That(File.Exists(applyOutput), Is.False);
            Assert.That(Snapshot(project), Is.EqualTo(afterThird));
            Assert.That(Directory.EnumerateDirectories(Path.GetDirectoryName(project)!, ".pixel-append-*"), Is.Empty);

            const string sharedApplicationId = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
            const string sharedControlId = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
            foreach (var caseId in new[] { firstId, secondId })
            {
                var processFile = Path.Combine(fixtureDirectory, caseId, caseId + ".proc");
                var process = native.Deserialize<Pixel.Automation.Core.Entity>(processFile);
                process.Components.Add(new WebControlEntity
                {
                    Name = "Shared control", ApplicationId = sharedApplicationId, ControlId = sharedControlId
                });
                native.Serialize<Pixel.Automation.Core.Entity>(processFile, process);
            }
            var sharedPin = new Version(3, 2);
            var fixtureProcessFile = Path.Combine(fixtureDirectory, fixtureId + ".proc");
            var fixtureProcess = native.Deserialize<Pixel.Automation.Core.Entity>(fixtureProcessFile);
            foreach (var scope in new Pixel.Automation.Core.Entity[]
            {
                fixtureProcess.GetFirstComponentOfType<Pixel.Automation.Core.Components.TestCase.OneTimeSetUpEntity>(Pixel.Automation.Core.Enums.SearchScope.Descendants),
                fixtureProcess.GetFirstComponentOfType<Pixel.Automation.Core.Components.TestCase.SetUpEntity>(Pixel.Automation.Core.Enums.SearchScope.Descendants),
                fixtureProcess.GetFirstComponentOfType<Pixel.Automation.Core.Components.TestCase.TearDownEntity>(Pixel.Automation.Core.Enums.SearchScope.Descendants),
                fixtureProcess.GetFirstComponentOfType<Pixel.Automation.Core.Components.TestCase.OneTimeTearDownEntity>(Pixel.Automation.Core.Enums.SearchScope.Descendants)
            })
                scope.Components.Add(new WebControlEntity { Name = "Lifecycle control", ApplicationId = sharedApplicationId, ControlId = sharedControlId });
            native.Serialize<Pixel.Automation.Core.Entity>(fixtureProcessFile, fixtureProcess);
            var projectReferences = native.Deserialize<ProjectReferences>(refsPath);
            projectReferences.ControlReferences.Add(new ControlReference(sharedApplicationId, sharedControlId, sharedPin));
            native.Serialize(refsPath, projectReferences);
            var beforeInspection = Snapshot(project);
            var protectedReport = RunCli("project-inspect", ["--project", project, "--version", version, "--out", refsPath]);
            Assert.That(protectedReport.ExitCode, Is.EqualTo(2), protectedReport.Output);
            Assert.That(protectedReport.Output, Does.Contain("REPORT_DESTINATION_INVALID"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeInspection));
            var inProjectReport = Path.Combine(project, "inspection-output.json");
            var rejectedInProjectReport = RunCli("project-inspect", ["--project", project, "--version", version, "--out", inProjectReport]);
            Assert.That(rejectedInProjectReport.ExitCode, Is.EqualTo(2), rejectedInProjectReport.Output);
            Assert.That(rejectedInProjectReport.Output, Does.Contain("REPORT_DESTINATION_INVALID"));
            Assert.That(File.Exists(inProjectReport), Is.False);
            Assert.That(Snapshot(project), Is.EqualTo(beforeInspection));
            Assert.That(File.Exists(externalReport), Is.True);
            var inspection = new ProjectInspectionService().Inspect(project, version);
            Assert.That(inspection.Revision, Is.EqualTo(new ProjectInspectionService().Inspect(project, version).Revision));
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).SetupOnce.Exists, Is.True);
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).SetupOnce.HasSteps, Is.True);
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).SetupPerRow.Exists, Is.True);
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).SetupPerRow.HasSteps, Is.True);
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).TeardownPerRow.Exists, Is.True);
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).TeardownPerRow.HasSteps, Is.True);
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).TeardownOnce.Exists, Is.True);
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).TeardownOnce.HasSteps, Is.True);
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).SetupOnce.Controls.Single().Version, Is.EqualTo(sharedPin.ToString()));
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).SetupPerRow.Controls.Single().Version, Is.EqualTo(sharedPin.ToString()));
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).TeardownPerRow.Controls.Single().Version, Is.EqualTo(sharedPin.ToString()));
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).TeardownOnce.Controls.Single().Version, Is.EqualTo(sharedPin.ToString()));
            Assert.That(inspection.Fixtures.Single(item => item.Id == fixtureId).Cases
                .SelectMany(item => item.Controls).Select(control => (control.ApplicationId, control.ControlId, control.Version)),
                Is.EqualTo(new[] { (sharedApplicationId, sharedControlId, sharedPin.ToString()), (sharedApplicationId, sharedControlId, sharedPin.ToString()) }));
            Assert.That(Snapshot(project), Is.EqualTo(beforeInspection), "Inspection must not change native project files.");
            var caseFile = Path.Combine(fixtureDirectory, firstId, firstId + ".test");
            var renamed = native.Deserialize<TestCase>(caseFile);
            renamed.DisplayName = "Renamed first case";
            native.Serialize(caseFile, renamed);
            var afterRename = new ProjectInspectionService().Inspect(project, version);
            Assert.That(afterRename.Fixtures.Single(item => item.Id == fixtureId).Cases
                .Single(item => item.Name == "Renamed first case").Id, Is.EqualTo(firstId));
            Assert.That(afterRename.Revision, Is.Not.EqualTo(inspection.Revision));
            projectReferences.ControlReferences[0].Version = new Version(4, 0);
            native.Serialize(refsPath, projectReferences);
            var afterPinChange = new ProjectInspectionService().Inspect(project, version);
            Assert.That(afterPinChange.Fixtures.Single(item => item.Id == fixtureId).Cases
                .Single(item => item.Id == firstId).Controls.Single().Version, Is.EqualTo("4.0"));
            Assert.That(afterPinChange.Fixtures.Single(item => item.Id == fixtureId).Cases
                .Single(item => item.Id == secondId).Controls.Single().Version, Is.EqualTo("4.0"));

            ProjectAppendPlan Append(string name, AutomationSpec request, string? existingFixture = null)
            {
                var before = Snapshot(project);
                var input = Path.Combine(root, name + ".json");
                var plan = Path.Combine(root, name + "-plan.json");
                SpecJson.Write(input, request);
                var args = new List<string> { "--project", project, "--version", version, "--spec", input, "--context", context };
                if (existingFixture != null) args.AddRange(["--fixture", existingFixture]);
                var planned = RunCli("project-plan", [.. args, "--out", plan]);
                Assert.That(planned.ExitCode, Is.Zero, planned.Output);
                Assert.That(Snapshot(project), Is.EqualTo(before));
                var applied = RunCli("project-apply", [.. args, "--plan", plan, "--out", Path.Combine(root, name + "-applied.json")]);
                Assert.That(applied.ExitCode, Is.Zero, applied.Output);
                return SpecJson.Read<ProjectAppendPlan>(plan);
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static AutomationSpec Request(string fixture, string test, string source, string initialization, string script) => new()
    {
        DataSources = [new()
        {
            Key = source, Name = source, RowType = "Pixel.Generated.AppendVerification.Row",
            Code = "using Pixel.Generated.AppendVerification; IEnumerable<Row> GetDataRows() { yield return new Row { Amount = 1 }; yield return new Row { Amount = 2 }; }"
        }],
        Fixtures = [new()
        {
            Key = fixture, Name = fixture, Initialization = initialization,
            Tests = [new()
            {
                Key = test, Name = test, DataSource = source,
                Steps = [new()
                {
                    Key = test + "-assert", Component = "Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent",
                    Scripts = new() { ["ScriptFile"] = script }
                }]
            }]
        }]
    };

    [Test]
    public void CliCreatesAndReusesValidNonRunnableScaffold()
    {
        var root = Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..")),
            ".builds", "m2-a2-scaffold-" + Guid.NewGuid().ToString("N"));
        try
        {
            var applications = Path.Combine(root, "Applications");
            Directory.CreateDirectory(applications);
            MaterializeRuntime(root);
            var settingsPath = Path.Combine(root, "appsettings.json");
            File.WriteAllText(settingsPath, "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\",\"defaultEditorReferences\":[\"refs/System.Runtime.dll\"],\"defaultCodeReferences\":[\"refs/Pixel.Automation.Core.dll\"],\"defaultScriptReferences\":[\"plugins/Pixel.Automation.Web.Playwright.Components/Pixel.Automation.Web.Playwright.Components.dll\",\"plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll\"]}}");
            var savedSettings = File.ReadAllText(settingsPath);
            var ensured = new ApplicationAuthoringService(applications).Ensure(
                new("billing", "playwright", "Billing Portal", "https://billing.test", "Chrome", ["Home"]));
            var catalogDirectory = Path.Combine(root, "catalog");
            var cataloged = RunCli("catalog", ["--pixel-home", root, "--applications", applications, "--out", catalogDirectory]);
            Assert.That(cataloged.ExitCode, Is.Zero, cataloged.Output);
            var catalogJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(catalogDirectory, "context.json")));
            Assert.That(catalogJson.RootElement.TryGetProperty("references", out _), Is.False,
                "Catalog context carries inventory provenance; project defaults are resolved at creation time.");
            var context = SpecJson.Read<AuthoringContext>(Path.Combine(catalogDirectory, "context.json"));
            Assert.That(context.Applications.Single().Id, Is.EqualTo(ensured.ApplicationId), "Use the real catalog's native application resource, not a hand-built context alias.");
            var spec = new AutomationSpec
            {
                Name = "Billing Portal Scaffold",
                Namespace = "Pixel.Generated.BillingScaffold",
                Version = "1.0.0.0",
                Applications = [ensured.ApplicationId],
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.BillingScaffold; public class ProcessDataModel { }" }
            };
            var contextDirectory = Path.Combine(root, "context");
            Directory.CreateDirectory(contextDirectory);
            SpecJson.Write(Path.Combine(contextDirectory, "context.json"), context);
            var specFile = Path.Combine(root, "scaffold.json");
            SpecJson.Write(specFile, spec);
            var destination = Path.Combine(root, "BillingPortalProject");

            var created = RunCli("scaffold", ["--spec", specFile, "--context", contextDirectory, "--out", destination]);
            Assert.That(created.ExitCode, Is.Zero, created.Output);
            var report = SpecJson.Read<AuthoringReport>(destination + ".report.json");
            Assert.That(report.ProjectState, Is.EqualTo("scaffold"));
            var projectFile = report.ProjectFile!;
            var projectDirectory = Path.GetDirectoryName(projectFile)!;
            var native = new NativeSerializer();
            var project = native.Deserialize<AutomationProject>(projectFile);
            var projectId = project.ProjectId;
            var versions = project.AvailableVersions.Select(v => v.ToString()).ToArray();
            var versionDirectory = Path.Combine(projectDirectory, versions.Single());
            var referencesPath = Path.Combine(versionDirectory, "References.ref");
            var savedReferences = File.ReadAllText(referencesPath);
            Assert.That(File.Exists(Path.Combine(versionDirectory, "Automation.proc")), Is.True);
            Assert.That(File.Exists(Path.Combine(versionDirectory, "References.ref")), Is.True);
            Assert.That(File.Exists(Path.Combine(versionDirectory, "Scripts", "InitializeEnvironment.csx")), Is.True);
            Assert.That(File.Exists(Path.Combine(versionDirectory, "DataModel", "ProcessDataModel.cs")), Is.True);
            var references = native.Deserialize<ProjectReferences>(Path.Combine(versionDirectory, "References.ref"));
            Assert.That(references.Fixtures, Is.Empty);
            var scaffoldInspection = new ProjectInspectionService().Inspect(projectDirectory, versions.Single());
            Assert.That(scaffoldInspection.Fixtures, Is.Empty, "A native scaffold with no fixtures should inspect as an empty fixture collection.");
            Assert.That(references.TestDataSources, Has.Count.EqualTo(1));
            Assert.That(references.TestDataSources[0].GroupName, Is.EqualTo("Group-1"));
            Assert.That(references.TestDataSources.SelectMany(group => group.Collection), Is.Empty);
            Assert.That(Directory.GetFiles(Path.Combine(versionDirectory, "TestData"), "*.dat"), Is.Empty);
            Assert.That(references.EditorReferences.CommonEditorReferences, Is.Not.Empty);
            Assert.That(references.EditorReferences.CodeEditorReferences, Does.Contain("refs/Pixel.Automation.Core.dll"));
            Assert.That(references.EditorReferences.ScriptEditorReferences, Does.Contain("plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll"));
            Assert.That(references.EditorReferences.ScriptEngineReferences, Does.Contain("plugins/Pixel.Automation.Web.Playwright.Components/Pixel.Automation.Web.Playwright.Components.dll"));
            Assert.That(references.EditorReferences.ScriptImports, Does.Contain("Microsoft.Playwright"));
            var rootEntity = native.Deserialize<Pixel.Automation.Core.Components.Entities.ProcessRootEntity>(
                Path.Combine(versionDirectory, "Automation.proc"));
            Assert.That(rootEntity.Components.OfType<Pixel.Automation.Core.Components.ApplicationPoolEntity>().ToArray(), Has.Length.EqualTo(1));
            Assert.That(rootEntity.Components.OfType<Pixel.Automation.Core.Components.ApplicationPoolEntity>().Single()
                .Components.OfType<WebApplicationEntity>().Select(application => application.ApplicationId), Is.EqualTo(new[] { ensured.ApplicationId }));
            Assert.That(rootEntity.Components.OfType<Pixel.Automation.Core.Components.TestCase.OneTimeSetUpEntity>().ToArray(), Has.Length.EqualTo(1));
            Assert.That(rootEntity.Components.OfType<Pixel.Automation.Core.Components.TestCase.OneTimeTearDownEntity>().ToArray(), Has.Length.EqualTo(1));

            var verifyDirectory = Path.Combine(root, "verify-scaffold");
            var verified = RunCli("verify", ["--project", projectDirectory, "--out", verifyDirectory]);
            Assert.That(verified.ExitCode, Is.Zero, verified.Output);
            Assert.That(verified.Output, Does.Contain("scaffold, not a runnable suite"));
            Assert.That(SpecJson.Read<AuthoringReport>(Path.Combine(verifyDirectory, "report.json")).ProjectState, Is.EqualTo("scaffold"));
            var verifiedWithoutCachedReferences = RunCli("verify", ["--project", projectDirectory, "--context", catalogDirectory,
                "--out", Path.Combine(root, "verify-no-reference-context")]);
            Assert.That(verifiedWithoutCachedReferences.ExitCode, Is.Zero, verifiedWithoutCachedReferences.Output);

            // Catalogs are reusable across reference-default changes. A legacy context's cached
            // references are ignored; creation reads the selected installation's current settings.
            var changedReference = Path.Combine(root, "refs", "ChangedRuntime.dll");
            File.Copy(Path.Combine(root, "refs", "System.Runtime.dll"), changedReference);
            File.WriteAllText(Path.Combine(root, "appsettings.json"),
                "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\",\"defaultEditorReferences\":[\"refs/ChangedRuntime.dll\"],\"defaultCodeReferences\":[\"refs/Pixel.Automation.Core.dll\"],\"defaultScriptReferences\":[\"plugins/Pixel.Automation.Web.Playwright.Components/Pixel.Automation.Web.Playwright.Components.dll\",\"plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll\"],\"whiteListedReferences\":[\"current-whitelist-value\",\"literal.namespace\"]}}");
            var legacyContextDirectory = Path.Combine(root, "legacy-context");
            Directory.CreateDirectory(legacyContextDirectory);
            var legacyContext = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(catalogDirectory, "context.json")))!.AsObject();
            legacyContext["references"] = System.Text.Json.Nodes.JsonNode.Parse(
                "{\"commonEditorReferences\":[\"refs/System.Runtime.dll\"],\"codeEditorReferences\":[\"stale-cached-reference.dll\"],\"scriptEditorReferences\":[],\"scriptEngineReferences\":[],\"scriptImports\":[],\"whiteListedReferences\":[\"stale-whitelist\"]}");
            File.WriteAllText(Path.Combine(legacyContextDirectory, "context.json"), legacyContext.ToJsonString());
            var priorProjectSnapshot = Snapshot(destination);
            var reuseWithNewDefaults = RunCli("scaffold", ["--spec", specFile, "--context", legacyContextDirectory, "--out", destination]);
            Assert.That(reuseWithNewDefaults.ExitCode, Is.EqualTo(2), reuseWithNewDefaults.Output);
            Assert.That(reuseWithNewDefaults.Output, Does.Contain("SCAFFOLD_REFERENCES_MISMATCH"));
            Assert.That(Snapshot(destination), Is.EqualTo(priorProjectSnapshot));
            var refreshedDefaultsDirectory = Path.Combine(root, "RefreshedDefaultsProject");
            var refreshedDefaults = RunCli("scaffold", ["--spec", specFile, "--context", catalogDirectory, "--out", refreshedDefaultsDirectory]);
            Assert.That(refreshedDefaults.ExitCode, Is.Zero, refreshedDefaults.Output);
            var refreshedReport = SpecJson.Read<AuthoringReport>(refreshedDefaultsDirectory + ".report.json");
            var refreshedReferences = native.Deserialize<ProjectReferences>(Path.Combine(
                Path.GetDirectoryName(refreshedReport.ProjectFile!)!, "1.0.0.0", "References.ref"));
            Assert.That(refreshedReferences.EditorReferences.CommonEditorReferences, Does.Contain("refs/ChangedRuntime.dll"));
            Assert.That(refreshedReferences.EditorReferences.CodeEditorReferences, Does.Not.Contain("stale-cached-reference.dll"));
            Assert.That(refreshedReferences.EditorReferences.WhiteListedReferences, Is.EqualTo(new[] { "current-whitelist-value", "literal.namespace" }));
            var legacyDefaultsDirectory = Path.Combine(root, "LegacyDefaultsProject");
            var legacyDefaults = RunCli("scaffold", ["--spec", specFile, "--context", legacyContextDirectory, "--out", legacyDefaultsDirectory]);
            Assert.That(legacyDefaults.ExitCode, Is.Zero, legacyDefaults.Output);
            var legacyReport = SpecJson.Read<AuthoringReport>(legacyDefaultsDirectory + ".report.json");
            var legacyReferences = native.Deserialize<ProjectReferences>(Path.Combine(
                Path.GetDirectoryName(legacyReport.ProjectFile!)!, "1.0.0.0", "References.ref"));
            Assert.That(legacyReferences.EditorReferences.CommonEditorReferences, Does.Contain("refs/ChangedRuntime.dll"));
            Assert.That(legacyReferences.EditorReferences.WhiteListedReferences, Is.EqualTo(new[] { "current-whitelist-value", "literal.namespace" }));
            var originalReferencesHash = Hash(referencesPath);
            var verifiedAfterSettingsChange = RunCli("verify", ["--project", projectDirectory, "--context", legacyContextDirectory,
                "--out", Path.Combine(root, "verify-original-after-settings-change")]);
            Assert.That(verifiedAfterSettingsChange.ExitCode, Is.Zero, verifiedAfterSettingsChange.Output);
            Assert.That(Hash(referencesPath), Is.EqualTo(originalReferencesHash), "Verification must preserve the existing project's saved references.");
            File.WriteAllText(settingsPath, savedSettings);

            var runnableSpec = AuthoringTests.Example();
            runnableSpec.Applications = [ensured.ApplicationId];
            var runnableDirectory = Path.Combine(root, "RunnableProject");
            var exported = new ProjectExporter().Export(runnableSpec, context, runnableDirectory);
            Assert.That(exported.Success, Is.True, string.Join(Environment.NewLine, exported.Diagnostics));
            var runnableProjectDirectory = Path.GetDirectoryName(exported.ProjectFile!)!;
            var runnableReferences = native.Deserialize<ProjectReferences>(Path.Combine(runnableProjectDirectory, "1.0.0.0", "References.ref"));
            Assert.That(runnableReferences.TestDataSources.Select(group => group.GroupName), Does.Contain("Group-1"));
            Assert.That(runnableReferences.EditorReferences.CommonEditorReferences, Does.Contain("refs/System.Runtime.dll"));
            var verifyRunnableDirectory = Path.Combine(root, "verify-runnable");
            var verifiedRunnable = RunCli("verify", ["--project", runnableProjectDirectory, "--out", verifyRunnableDirectory]);
            Assert.That(verifiedRunnable.ExitCode, Is.Zero, verifiedRunnable.Output);
            Assert.That(verifiedRunnable.Output, Does.Contain("registers 1 fixture(s)"));
            Assert.That(SpecJson.Read<AuthoringReport>(Path.Combine(verifyRunnableDirectory, "report.json")).ProjectState, Is.EqualTo("runnable"));

            var fixtureWithoutTests = new AutomationSpec
            {
                Name = "Fixture Without Tests", Namespace = "Pixel.Generated.NoTests", Version = "1.0.0.0",
                Applications = [ensured.ApplicationId],
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.NoTests; public class ProcessDataModel {}" },
                Fixtures = [new FixtureSpec { Key = "empty-fixture", Name = "Empty fixture" }]
            };
            var noTestsOut = Path.Combine(root, "FixtureWithoutTests");
            var noTestsExport = new ProjectExporter().Export(fixtureWithoutTests, context, noTestsOut);
            Assert.That(noTestsExport.Success, Is.True, string.Join(Environment.NewLine, noTestsExport.Diagnostics));
            Assert.That(noTestsExport.ProjectState, Is.EqualTo("not-runnable"));
            var noTestsProject = Path.GetDirectoryName(noTestsExport.ProjectFile!)!;
            var noTestsVerify = RunCli("verify", ["--project", noTestsProject, "--context", catalogDirectory, "--out", Path.Combine(root, "verify-no-tests")]);
            Assert.That(noTestsVerify.ExitCode, Is.Zero, noTestsVerify.Output);
            Assert.That(noTestsVerify.Output, Does.Contain("no eligible tests"));
            Assert.That(SpecJson.Read<AuthoringReport>(Path.Combine(root, "verify-no-tests", "report.json")).ProjectState, Is.EqualTo("not-runnable"));

            var repeated = RunCli("scaffold", ["--spec", specFile, "--context", contextDirectory, "--out", destination]);
            var projectHashesBeforeRepeat = Snapshot(destination);
            Assert.That(repeated.ExitCode, Is.Zero, repeated.Output);
            var reused = native.Deserialize<AutomationProject>(SpecJson.Read<AuthoringReport>(destination + ".report.json").ProjectFile!);
            Assert.That(reused.ProjectId, Is.EqualTo(projectId));
            Assert.That(reused.AvailableVersions.Select(v => v.ToString()), Is.EqualTo(versions));
            Assert.That(Directory.GetFiles(destination, "*.atm", SearchOption.AllDirectories), Has.Length.EqualTo(1));
            Assert.That(Snapshot(destination), Is.EqualTo(projectHashesBeforeRepeat));

            // Designer may seed its native Empty Data Source into Group-1. A pristine
            // Designer-generated default is compatible with scaffold reuse; edits are not.
            var designerSourceId = Guid.NewGuid().ToString();
            var designerSource = new TestDataSource
            {
                DataSourceId = designerSourceId,
                Name = "Empty Data Source",
                ScriptFile = $"TestData/{designerSourceId}.csx",
                DataSource = DataSource.Code,
                MetaData = new DataSourceConfiguration { TargetTypeName = "EmptyModel" }
            };
            var designerDataPath = Path.Combine(versionDirectory, "TestData", designerSourceId + ".dat");
            var designerScriptPath = Path.Combine(versionDirectory, "TestData", designerSourceId + ".csx");
            native.Serialize(designerDataPath, designerSource);
            File.WriteAllText(designerScriptPath, string.Join(Environment.NewLine,
                "using System;", "using System.Collections.Generic;", "using Pixel.Automation.Core.TestData;", "",
                "IEnumerable<EmptyModel> GetDataRows()", "{", "   yield return new EmptyModel();", "}"));
            var designerReferences = native.Deserialize<ProjectReferences>(Path.Combine(versionDirectory, "References.ref"));
            designerReferences.TestDataSources.Single(group => group.GroupName == "Group-1").Collection.Add(designerSourceId);
            native.Serialize(Path.Combine(versionDirectory, "References.ref"), designerReferences);
            var designerHashesBeforeRetry = Snapshot(destination); // Snapshot must precede the retry call.
            var designerRetry = RunCli("scaffold", ["--spec", specFile, "--context", contextDirectory, "--out", destination]);
            Assert.That(designerRetry.ExitCode, Is.Zero, designerRetry.Output);
            var designerReused = native.Deserialize<AutomationProject>(SpecJson.Read<AuthoringReport>(destination + ".report.json").ProjectFile!);
            Assert.That(designerReused.ProjectId, Is.EqualTo(projectId));
            Assert.That(designerReused.AvailableVersions.Select(v => v.ToString()), Is.EqualTo(versions));
            Assert.That(Snapshot(destination), Is.EqualTo(designerHashesBeforeRetry));
            var adjacentContextPath = Path.Combine(destination, "context.json");
            File.WriteAllText(adjacentContextPath, "{}");
            var discoveredContextVerify = RunCli("verify", ["--project", projectDirectory, "--out", Path.Combine(root, "verify-discovered-context")]);
            Assert.That(discoveredContextVerify.ExitCode, Is.Zero, discoveredContextVerify.Output);
            File.Delete(adjacentContextPath);
            var nativeDirectoryContextPath = Path.Combine(projectDirectory, "context.json");
            File.WriteAllText(nativeDirectoryContextPath, "{}");
            var nearestDiscoveredContextVerify = RunCli("verify", ["--project", projectDirectory, "--out", Path.Combine(root, "verify-nearest-context")]);
            Assert.That(nearestDiscoveredContextVerify.ExitCode, Is.Zero, nearestDiscoveredContextVerify.Output);
            File.Delete(nativeDirectoryContextPath);

            designerSource.MetaData = new CsvDataSourceConfiguration
            {
                TargetTypeName = "EmptyModel", TargetFile = "extra.csv"
            };
            native.Serialize(designerDataPath, designerSource);
            File.WriteAllText(Path.Combine(versionDirectory, "TestData", "extra.csv"), "extra");
            var modifiedMetadataHashes = Snapshot(destination);
            var modifiedMetadataRetry = RunCli("scaffold", ["--spec", specFile, "--context", contextDirectory, "--out", destination]);
            Assert.That(modifiedMetadataRetry.ExitCode, Is.EqualTo(2), modifiedMetadataRetry.Output);
            Assert.That(modifiedMetadataRetry.Output, Does.Contain("OUTPUT_EXISTS").And.Contain("Empty Data Source"));
            Assert.That(Snapshot(destination), Is.EqualTo(modifiedMetadataHashes));
            File.Delete(Path.Combine(versionDirectory, "TestData", "extra.csv"));
            designerSource.MetaData = new DataSourceConfiguration { TargetTypeName = "EmptyModel" };
            native.Serialize(designerDataPath, designerSource);

            var pristineDesignerScript = File.ReadAllText(designerScriptPath);
            File.AppendAllText(designerScriptPath, Environment.NewLine + "// user modification");
            var modifiedHashes = Snapshot(destination);
            var modifiedSourceRetry = RunCli("scaffold", ["--spec", specFile, "--context", contextDirectory, "--out", destination]);
            Assert.That(modifiedSourceRetry.ExitCode, Is.EqualTo(2), modifiedSourceRetry.Output);
            Assert.That(modifiedSourceRetry.Output, Does.Contain("OUTPUT_EXISTS").And.Contain("Empty Data Source"));
            Assert.That(Snapshot(destination), Is.EqualTo(modifiedHashes));
            File.WriteAllText(designerScriptPath, pristineDesignerScript);
            File.WriteAllText(Path.Combine(versionDirectory, "References.ref"), savedReferences);
            File.Delete(designerDataPath);
            File.Delete(designerScriptPath);

            var brokenReferences = native.Deserialize<ProjectReferences>(referencesPath);
            brokenReferences.EditorReferences.CodeEditorReferences.Clear();
            native.Serialize(referencesPath, brokenReferences);
            var brokenHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(referencesPath)));
            var rejectedReuse = RunCli("scaffold", ["--spec", specFile, "--context", contextDirectory, "--out", destination]);
            Assert.That(rejectedReuse.ExitCode, Is.EqualTo(2));
            Assert.That(rejectedReuse.Output, Does.Contain("SCAFFOLD_REFERENCES_MISMATCH"));
            Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(referencesPath))), Is.EqualTo(brokenHash));
            File.WriteAllText(referencesPath, savedReferences);

            var versionSpec = SpecJson.Read<AutomationSpec>(specFile);
            versionSpec.Version = "2.0.0.0";
            SpecJson.Write(specFile, versionSpec);
            var versionRejected = RunCli("scaffold", ["--spec", specFile, "--context", catalogDirectory, "--out", destination]);
            Assert.That(versionRejected.ExitCode, Is.EqualTo(2), versionRejected.Output);
            Assert.That(versionRejected.Output, Does.Contain("SCAFFOLD_VERSION_MISMATCH"));
            SpecJson.Write(specFile, spec);

            // The CLI report path is guarded before the exporter or any output write.
            var sentinel = Path.Combine(root, "report-sentinel.txt");
            File.WriteAllText(sentinel, "sentinel must stay unchanged");
            var sentinelHash = Hash(sentinel);
            var rejectedDestination = Path.Combine(root, "HardLinkRejected");
            var hardLinkReport = rejectedDestination + ".report.json";
            if (File.Exists(hardLinkReport)) File.Delete(hardLinkReport);
            Assert.That(CreateHardLink(hardLinkReport, sentinel, IntPtr.Zero), Is.True,
                $"Could not create the report hard-link regression (Win32 {Marshal.GetLastWin32Error()}).");
            var rejectedDataSpec = new AutomationSpec
            {
                Name = "Rejected Scaffold", Namespace = "Pixel.Generated.Rejected", Version = "1.0.0.0",
                Applications = [ensured.ApplicationId], Fixtures = [new FixtureSpec()],
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.Rejected; public class ProcessDataModel {}" }
            };
            SpecJson.Write(specFile, rejectedDataSpec);
            var hardLinkRejected = RunCli("scaffold", ["--spec", specFile, "--context", catalogDirectory, "--out", rejectedDestination]);
            Assert.That(hardLinkRejected.ExitCode, Is.EqualTo(2), hardLinkRejected.Output);
            Assert.That(hardLinkRejected.Output, Does.Contain("REPORT_DESTINATION_INVALID"));
            Assert.That(Hash(sentinel), Is.EqualTo(sentinelHash));
            Assert.That(Directory.Exists(rejectedDestination), Is.False);
            File.Delete(hardLinkReport);

            // Explicit non-default data, including the reserved key with invalid code, is not silently normalized away.
            rejectedDataSpec.Fixtures.Clear();
            rejectedDataSpec.DataSources = [new DataSourceSpec { Key = "empty", Name = "Injected", Code = "this is not valid C#" }];
            SpecJson.Write(specFile, rejectedDataSpec);
            var dataRejected = RunCli("scaffold", ["--spec", specFile, "--context", catalogDirectory, "--out", Path.Combine(root, "RejectData")]);
            Assert.That(dataRejected.ExitCode, Is.EqualTo(2), dataRejected.Output);
            Assert.That(dataRejected.Output, Does.Contain("SCAFFOLD_TEST_DATA").And.Contain("dataSources"));
            Assert.That(Directory.Exists(Path.Combine(root, "RejectData")), Is.False);

            var generatedPlanSpec = WorkflowPlanCompiler.Compile(new WorkflowPlan
            {
                SchemaVersion = 1, Name = "Plan Scaffold", Namespace = "Pixel.Generated.PlanScaffold",
                Version = "1.0.0.0", Applications = [ensured.ApplicationId]
            });
            Assert.That(generatedPlanSpec.DataSources.Single().Key, Is.EqualTo("empty"));
            Assert.That(generatedPlanSpec.DataModels.ContainsKey("ProcessDataModel.cs"), Is.True);
            var planSpecPath = Path.Combine(root, "plan-scaffold.json");
            SpecJson.Write(planSpecPath, generatedPlanSpec);
            var planScaffold = RunCli("scaffold", ["--spec", planSpecPath, "--context", catalogDirectory, "--out", Path.Combine(root, "PlanScaffold")]);
            Assert.That(planScaffold.ExitCode, Is.Zero, planScaffold.Output);
            var planReport = SpecJson.Read<AuthoringReport>(Path.Combine(root, "PlanScaffold.report.json"));
            var planRefsPath = Path.Combine(Path.GetDirectoryName(planReport.ProjectFile!)!, "1.0.0.0", "References.ref");
            Assert.That(native.Deserialize<ProjectReferences>(planRefsPath).TestDataSources.Select(group => group.GroupName), Is.EqualTo(new[] { "Group-1" }));
            Assert.That(native.Deserialize<ProjectReferences>(planRefsPath).TestDataSources.SelectMany(group => group.Collection), Is.Empty);

            var mixedModelSpec = new AutomationSpec
            {
                Name = "Mixed Model", Namespace = "Pixel.Generated.Mixed", Version = "1.0.0.0",
                Applications = [ensured.ApplicationId],
                DataModels = new() { ["Models.cs"] = "namespace Pixel.Generated.Mixed; public class ProcessDataModel {} public class ExampleRow {}" }
            };
            var mixedSpecPath = Path.Combine(root, "mixed-model.json");
            SpecJson.Write(mixedSpecPath, mixedModelSpec);
            var mixedModel = RunCli("scaffold", ["--spec", mixedSpecPath, "--context", catalogDirectory, "--out", Path.Combine(root, "MixedModel")]);
            Assert.That(mixedModel.ExitCode, Is.EqualTo(2), mixedModel.Output);
            Assert.That(mixedModel.Output, Does.Contain("SCAFFOLD_MODEL_LAYOUT").And.Contain("Models.cs"));

            // A missing reference named in the native manifest is rejected with its path.
            SpecJson.Write(specFile, spec);
            File.WriteAllText(settingsPath,
                "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\",\"defaultEditorReferences\":[\"refs/System.Runtime.dll\"],\"defaultCodeReferences\":[\"refs/Nonexistent-Designer-Dependency.dll\"],\"defaultScriptReferences\":[\"plugins/Pixel.Automation.Web.Playwright.Components/Pixel.Automation.Web.Playwright.Components.dll\"]}}");
            var missingRefOut = Path.Combine(root, "MissingReference");
            var missingReference = RunCli("scaffold", ["--spec", specFile, "--context", catalogDirectory, "--out", missingRefOut]);
            Assert.That(missingReference.ExitCode, Is.EqualTo(2), missingReference.Output);
            Assert.That(missingReference.Output, Does.Contain("MISSING_RUNTIME_REFERENCE").And.Contain("Nonexistent-Designer-Dependency.dll"));
            Assert.That(Directory.Exists(missingRefOut), Is.False);

            // Existing files with a .dll suffix must contain managed assembly metadata.
            File.WriteAllText(Path.Combine(root, "refs", "NotAnAssembly.dll"), "this is not a managed assembly");
            File.WriteAllText(settingsPath,
                "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\",\"defaultEditorReferences\":[\"refs/System.Runtime.dll\"],\"defaultCodeReferences\":[\"refs/NotAnAssembly.dll\"],\"defaultScriptReferences\":[\"plugins/Pixel.Automation.Web.Playwright.Components/Pixel.Automation.Web.Playwright.Components.dll\"]}}");
            var invalidReferenceOut = Path.Combine(root, "InvalidReferenceMetadata");
            var invalidReference = RunCli("scaffold", ["--spec", specFile, "--context", catalogDirectory, "--out", invalidReferenceOut]);
            Assert.That(invalidReference.ExitCode, Is.EqualTo(2), invalidReference.Output);
            Assert.That(invalidReference.Output, Does.Contain("DESIGNER_REFERENCE_INVALID").And.Contain("NotAnAssembly.dll"));
            Assert.That(Directory.Exists(invalidReferenceOut), Is.False);
            File.WriteAllText(settingsPath, savedSettings);

            // Same CLI verify path uses the selected runtime context from the saved authoring artifact.
            var brokenRuntimeRefs = native.Deserialize<ProjectReferences>(referencesPath);
            brokenRuntimeRefs.EditorReferences.CodeEditorReferences.Add("refs/Nonexistent-Designer-Dependency.dll");
            native.Serialize(referencesPath, brokenRuntimeRefs);
            var missingVerify = RunCli("verify", ["--project", projectDirectory, "--context", catalogDirectory, "--out", Path.Combine(root, "verify-missing-ref")]);
            Assert.That(missingVerify.ExitCode, Is.EqualTo(2), missingVerify.Output);
            Assert.That(missingVerify.Output, Does.Contain("DESIGNER_REFERENCE_MISSING").And.Contain("Nonexistent-Designer-Dependency.dll"));
            var unusableContext = Path.Combine(root, "does-not-exist-context");
            var missingVerifyContext = RunCli("verify", ["--project", projectDirectory, "--context", unusableContext, "--out", Path.Combine(root, "verify-invalid-context")]);
            Assert.That(missingVerifyContext.ExitCode, Is.EqualTo(2), missingVerifyContext.Output);
            Assert.That(missingVerifyContext.Output, Does.Contain("VERIFY_CONTEXT_INVALID").And.Contain("does-not-exist-context"));
            File.WriteAllText(referencesPath, savedReferences);

            brokenRuntimeRefs = native.Deserialize<ProjectReferences>(referencesPath);
            brokenRuntimeRefs.EditorReferences.CodeEditorReferences.Add("refs/NotAnAssembly.dll");
            native.Serialize(referencesPath, brokenRuntimeRefs);
            var invalidVerify = RunCli("verify", ["--project", projectDirectory, "--context", catalogDirectory, "--out", Path.Combine(root, "verify-invalid-ref")]);
            Assert.That(invalidVerify.ExitCode, Is.EqualTo(2), invalidVerify.Output);
            Assert.That(invalidVerify.Output, Does.Contain("DESIGNER_REFERENCE_INVALID").And.Contain("NotAnAssembly.dll"));
            File.WriteAllText(referencesPath, savedReferences);

            // The report sidecar must never overwrite the specification supplied to scaffold.
            var collisionDestination = Path.Combine(root, "SpecReportCollision");
            var collisionSpec = collisionDestination + ".report.json";
            File.Copy(specFile, collisionSpec, overwrite: true);
            var collisionHash = Hash(collisionSpec);
            var collision = RunCli("scaffold", ["--spec", collisionSpec, "--context", contextDirectory, "--out", collisionDestination]);
            Assert.That(collision.ExitCode, Is.EqualTo(2), collision.Output);
            Assert.That(collision.Output, Does.Contain("REPORT_DESTINATION_INVALID"));
            Assert.That(Hash(collisionSpec), Is.EqualTo(collisionHash));
            Assert.That(Directory.Exists(collisionDestination), Is.False);

            var extendedCollisionDestination = Path.Combine(root, "ExtendedSpecCollision");
            var extendedCollisionSpec = extendedCollisionDestination + ".report.json";
            File.Copy(specFile, extendedCollisionSpec, overwrite: true);
            var extendedCollisionHash = Hash(extendedCollisionSpec);
            var extendedSpecPath = @"\\?\" + extendedCollisionSpec;
            var extendedCollision = RunCli("scaffold", ["--spec", extendedSpecPath, "--context", contextDirectory, "--out", extendedCollisionDestination]);
            Assert.That(extendedCollision.ExitCode, Is.EqualTo(2), extendedCollision.Output);
            Assert.That(extendedCollision.Output, Does.Contain("REPORT_DESTINATION_INVALID"));
            Assert.That(Hash(extendedCollisionSpec), Is.EqualTo(extendedCollisionHash));
            Assert.That(Directory.Exists(extendedCollisionDestination), Is.False);

            var junctionTarget = Path.Combine(root, "JunctionTarget");
            var junctionAlias = Path.Combine(root, "JunctionAlias");
            Directory.CreateDirectory(junctionTarget);
            var junctionStart = new ProcessStartInfo("cmd.exe")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            junctionStart.ArgumentList.Add("/c");
            junctionStart.ArgumentList.Add("mklink");
            junctionStart.ArgumentList.Add("/J");
            junctionStart.ArgumentList.Add(junctionAlias);
            junctionStart.ArgumentList.Add(junctionTarget);
            using (var junctionProcess = Process.Start(junctionStart)!)
            {
                var junctionOutput = junctionProcess.StandardOutput.ReadToEndAsync();
                var junctionError = junctionProcess.StandardError.ReadToEndAsync();
                junctionProcess.WaitForExit();
                Assert.That(junctionProcess.ExitCode, Is.Zero, junctionOutput.Result + junctionError.Result);
            }
            var junctionDestination = Path.Combine(junctionTarget, "JunctionCollision");
            var junctionSpec = Path.Combine(junctionAlias, "JunctionCollision.report.json");
            File.Copy(specFile, junctionSpec, overwrite: true);
            var junctionSpecHash = Hash(Path.Combine(junctionTarget, "JunctionCollision.report.json"));
            var junctionCollision = RunCli("scaffold", ["--spec", junctionSpec, "--context", contextDirectory, "--out", junctionDestination]);
            Assert.That(junctionCollision.ExitCode, Is.EqualTo(2), junctionCollision.Output);
            Assert.That(junctionCollision.Output, Does.Contain("REPORT_DESTINATION_INVALID"));
            Assert.That(Hash(Path.Combine(junctionTarget, "JunctionCollision.report.json")), Is.EqualTo(junctionSpecHash));
            Assert.That(Directory.Exists(junctionDestination), Is.False);
            Directory.Delete(junctionAlias);

            // A trailing separator normalizes to the same destination and sibling report/staging names.
            var trailingDestination = Path.Combine(root, "TrailingSeparatorProject");
            var trailingRejectedSpec = SpecJson.Read<AutomationSpec>(specFile);
            trailingRejectedSpec.DataSources = [new DataSourceSpec { Key = "invalid", Name = "invalid", Code = "not valid C#" }];
            SpecJson.Write(specFile, trailingRejectedSpec);
            var trailingRejected = Path.Combine(root, "TrailingRejectedProject");
            var rejectedWithSeparator = RunCli("scaffold", ["--spec", specFile, "--context", contextDirectory, "--out", trailingRejected + Path.DirectorySeparatorChar]);
            Assert.That(rejectedWithSeparator.ExitCode, Is.EqualTo(2), rejectedWithSeparator.Output);
            Assert.That(Directory.Exists(trailingRejected), Is.False);
            Assert.That(File.Exists(Path.Combine(trailingRejected, ".report.json")), Is.False);
            SpecJson.Write(specFile, spec);
            var trailingCreate = RunCli("scaffold", ["--spec", specFile, "--context", contextDirectory, "--out", trailingDestination + Path.DirectorySeparatorChar]);
            Assert.That(trailingCreate.ExitCode, Is.Zero, trailingCreate.Output);
            var trailingReportPath = trailingDestination + ".report.json";
            var trailingReport = SpecJson.Read<AuthoringReport>(trailingReportPath);
            var trailingProject = native.Deserialize<AutomationProject>(trailingReport.ProjectFile!);
            var trailingSnapshot = Snapshot(trailingDestination);
            var trailingRetry = RunCli("scaffold", ["--spec", specFile, "--context", contextDirectory, "--out", trailingDestination]);
            Assert.That(trailingRetry.ExitCode, Is.Zero, trailingRetry.Output);
            var trailingReused = native.Deserialize<AutomationProject>(SpecJson.Read<AuthoringReport>(trailingReportPath).ProjectFile!);
            Assert.That(trailingReused.ProjectId, Is.EqualTo(trailingProject.ProjectId));
            Assert.That(trailingReused.AvailableVersions.Select(v => v.ToString()), Is.EqualTo(trailingProject.AvailableVersions.Select(v => v.ToString())));
            Assert.That(Snapshot(trailingDestination), Is.EqualTo(trailingSnapshot));

            var missingGroupRefs = native.Deserialize<ProjectReferences>(referencesPath);
            missingGroupRefs.TestDataSources.Clear();
            native.Serialize(referencesPath, missingGroupRefs);
            var missingGroupVerify = RunCli("verify", ["--project", projectDirectory, "--context", catalogDirectory, "--out", Path.Combine(root, "verify-missing-group")]);
            Assert.That(missingGroupVerify.ExitCode, Is.EqualTo(2), missingGroupVerify.Output);
            Assert.That(missingGroupVerify.Output, Does.Contain("TEST_DATA_GROUP_REQUIRED").And.Contain("Group-1"));
            File.WriteAllText(referencesPath, savedReferences);

            // Reuse rejects a changed native ProjectId and does not repair or rewrite it.
            var tampered = native.Deserialize<AutomationProject>(projectFile);
            tampered.ProjectId = "11111111-1111-1111-1111-111111111111";
            native.Serialize(projectFile, tampered);
            var tamperedHash = Hash(projectFile);
            var identityRejected = RunCli("scaffold", ["--spec", specFile, "--context", catalogDirectory, "--out", destination]);
            Assert.That(identityRejected.ExitCode, Is.EqualTo(2), identityRejected.Output);
            Assert.That(identityRejected.Output, Does.Contain("SCAFFOLD_IDENTITY_MISMATCH"));
            Assert.That(Hash(projectFile), Is.EqualTo(tamperedHash));
            var emptyFixtureId = Guid.NewGuid().ToString();
            var emptyFixtureDirectory = Path.Combine(versionDirectory, "TestCases", emptyFixtureId);
            Directory.CreateDirectory(emptyFixtureDirectory);
            var emptyFixture = new TestFixture { FixtureId = emptyFixtureId, DisplayName = "Manual empty fixture", Order = 1,
                IsMuted = false, ScriptFile = "TestCases/" + emptyFixtureId + "/" + emptyFixtureId + ".csx" };
            var emptyFixtureRoot = new Pixel.Automation.Core.Entity("Manual empty fixture", emptyFixtureId);
            var emptySetup = new Pixel.Automation.Core.Components.TestCase.OneTimeSetUpEntity();
            var scriptOnlySetup = new Pixel.Automation.Core.Components.TestCase.SetUpEntity();
            scriptOnlySetup.Components.Add(new Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent
            {
                ScriptFile = "TestCases/" + emptyFixtureId + "/fixture-step.csx"
            });
            File.WriteAllText(Path.Combine(emptyFixtureDirectory, "fixture-step.csx"), "int fixtureValue = 1;");
            emptyFixtureRoot.Components.Add(emptySetup);
            emptyFixtureRoot.Components.Add(scriptOnlySetup);
            native.Serialize(Path.Combine(emptyFixtureDirectory, emptyFixtureId + ".fixture"), emptyFixture);
            native.Serialize<Pixel.Automation.Core.Entity>(Path.Combine(emptyFixtureDirectory, emptyFixtureId + ".proc"), emptyFixtureRoot);
            references.Fixtures.Add(emptyFixtureId);
            native.Serialize(Path.Combine(versionDirectory, "References.ref"), references);
            var registeredFixtureInspection = new ProjectInspectionService().Inspect(projectDirectory, versions.Single());
            var registeredEmptyFixture = registeredFixtureInspection.Fixtures.Single(item => item.Id == emptyFixtureId);
            Assert.That(registeredEmptyFixture.Cases, Is.Empty);
            Assert.That(registeredEmptyFixture.SetupOnce.Exists, Is.True);
            Assert.That(registeredEmptyFixture.SetupOnce.HasSteps, Is.False);
            Assert.That(registeredEmptyFixture.SetupOnce.Controls, Is.Empty);
            Assert.That(registeredEmptyFixture.SetupPerRow.Exists, Is.True);
            Assert.That(registeredEmptyFixture.SetupPerRow.HasSteps, Is.True);
            Assert.That(registeredEmptyFixture.SetupPerRow.Controls, Is.Empty);
            Assert.That(registeredEmptyFixture.TeardownPerRow.Exists, Is.False);
            Assert.That(registeredEmptyFixture.TeardownPerRow.HasSteps, Is.False);
            Assert.That(registeredEmptyFixture.TeardownPerRow.Controls, Is.Empty);
            Assert.That(registeredEmptyFixture.TeardownOnce.Exists, Is.False);
            Assert.That(registeredEmptyFixture.TeardownOnce.HasSteps, Is.False);
            Assert.That(registeredEmptyFixture.TeardownOnce.Controls, Is.Empty);
            var manualCaseId = Guid.NewGuid().ToString();
            var manualCaseDirectory = Path.Combine(emptyFixtureDirectory, manualCaseId);
            Directory.CreateDirectory(manualCaseDirectory);
            var manualCase = new TestCase { FixtureId = emptyFixtureId, TestCaseId = manualCaseId,
                DisplayName = "Manual empty case", Order = 1, IsMuted = false, TestDataId = null,
                ScriptFile = "TestCases/" + emptyFixtureId + "/" + manualCaseId + "/" + manualCaseId + ".csx" };
            emptyFixture.TestCases.Add(manualCaseId);
            native.Serialize(Path.Combine(emptyFixtureDirectory, emptyFixtureId + ".fixture"), emptyFixture);
            native.Serialize(Path.Combine(manualCaseDirectory, manualCaseId + ".test"), manualCase);
            native.Serialize<Pixel.Automation.Core.Entity>(Path.Combine(manualCaseDirectory, manualCaseId + ".proc"),
                new Pixel.Automation.Core.Entity("Manual empty case", manualCaseId));
            var manualInspection = new ProjectInspectionService().Inspect(projectDirectory, versions.Single());
            var inspectedEmptyFixture = manualInspection.Fixtures.Single(item => item.Id == emptyFixtureId);
            Assert.That(inspectedEmptyFixture.SetupOnce.Exists, Is.True);
            Assert.That(inspectedEmptyFixture.SetupOnce.HasSteps, Is.False);
            Assert.That(inspectedEmptyFixture.SetupOnce.Controls, Is.Empty);
            Assert.That(inspectedEmptyFixture.SetupPerRow.Exists, Is.True);
            Assert.That(inspectedEmptyFixture.SetupPerRow.HasSteps, Is.True);
            Assert.That(inspectedEmptyFixture.SetupPerRow.Controls, Is.Empty);
            Assert.That(inspectedEmptyFixture.TeardownPerRow.Exists, Is.False);
            Assert.That(inspectedEmptyFixture.TeardownPerRow.HasSteps, Is.False);
            Assert.That(inspectedEmptyFixture.TeardownPerRow.Controls, Is.Empty);
            Assert.That(inspectedEmptyFixture.TeardownOnce.Exists, Is.False);
            Assert.That(inspectedEmptyFixture.TeardownOnce.HasSteps, Is.False);
            Assert.That(inspectedEmptyFixture.TeardownOnce.Controls, Is.Empty);
            Assert.That(inspectedEmptyFixture.Cases, Has.Count.EqualTo(1));
            Assert.That(inspectedEmptyFixture.Cases[0].Id, Is.EqualTo(manualCaseId));
            Assert.That(inspectedEmptyFixture.Cases[0].Name, Is.EqualTo("Manual empty case"));
            Assert.That(inspectedEmptyFixture.Cases[0].DataSourceId, Is.Null);
            Assert.That(inspectedEmptyFixture.Cases[0].Controls, Is.Empty);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static string Hash(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));

    private static SortedDictionary<string, string> Snapshot(string directory) => new(
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(
            file => Path.GetRelativePath(directory, file), Hash, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    private static bool CreateHardLink(string link, string existing, IntPtr securityAttributes) =>
        CreateHardLinkNative(link, existing, securityAttributes);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkNative(string fileName, string existingFileName, IntPtr securityAttributes);

    private static void MaterializeRuntime(string root)
    {
        void Copy(string source, string relative)
        {
            var target = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
        }
        Copy(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "System.Runtime.dll"), "refs/System.Runtime.dll");
        Copy(typeof(ApplicationDescription).Assembly.Location, "refs/Pixel.Automation.Core.dll");
        Copy(typeof(WebApplicationEntity).Assembly.Location, "plugins/Pixel.Automation.Web.Playwright.Components/Pixel.Automation.Web.Playwright.Components.dll");
        var playwright = Directory.GetFiles(AppContext.BaseDirectory, "Microsoft.Playwright.dll").First();
        Copy(playwright, "plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll");
        foreach (var assembly in new[] { "Pixel.Automation.IO.Components.dll", "Pixel.Automation.Scripting.Components.dll" })
            Copy(Directory.GetFiles(AppContext.BaseDirectory, assembly).First(), "runtime/" + assembly);
    }

    private static (int ExitCode, string Output) RunCli(string command, IEnumerable<string> options)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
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
