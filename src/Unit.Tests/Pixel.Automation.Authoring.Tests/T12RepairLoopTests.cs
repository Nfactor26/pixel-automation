using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Scripting.Components;
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring.Tests;

public sealed class T12RepairLoopTests
{
    [Test]
    public void CliRunIdentifiesScenarioKeysAndScopedUpdateReplaysFromCleanWorkspace()
    {
        var repo = FindRepoRoot();
        var verificationParent = Path.Combine(repo, ".builds", "t12-verification");
        var ownsParent = !Directory.Exists(verificationParent);
        Directory.CreateDirectory(verificationParent);
        var root = Path.Combine(verificationParent, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var runner = Path.Combine(repo, ".builds", "Debug", "Runner", "net10.0-windows");
            var sourceRunnerSettings = Path.Combine(runner, "appsettings.json");
            var sourceRunnerSettingsHash = Hash(sourceRunnerSettings);
            var cli = Path.Combine(repo, "src", "Pixel.Automation.Authoring.Cli", "bin", "Debug", "net10.0-windows", "Pixel.Automation.Authoring.Cli.dll");
            var context = Path.Combine(root, "context");
            var applicationDirectory = Path.Combine(runner, "Applications");
            Assert.That(Directory.Exists(applicationDirectory), Is.True, $"Expected the existing runner inventory at {applicationDirectory}");
            Run(repo, cli, "catalog", ["--pixel-home", runner, "--applications", applicationDirectory, "--out", context]).RequireSuccess();

            var directExportSpecPath = Path.Combine(root, "direct-export.json");
            var directExportSpec = Request("int observed = Amount + 1;", "if (observed != 1) throw new System.Exception(\"Assertion failed: direct export\");", includeFixtureLifecycle: true);
            directExportSpec.Name = "T12 Direct Export";
            directExportSpec.Namespace = "Pixel.Generated.T12DirectExport";
            directExportSpec.DataModels = new()
            {
                ["ProcessDataModel.cs"] = "namespace Pixel.Generated.T12DirectExport; public class ProcessDataModel {}",
                ["Row.cs"] = "namespace Pixel.Generated.T12DirectExport; public class Row { public int Amount { get; set; } }"
            };
            directExportSpec.DataSources.Single().RowType = "Pixel.Generated.T12DirectExport.Row";
            directExportSpec.ScenarioChecks = [new ScenarioCheck { Key = "direct-check", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            SpecJson.Write(directExportSpecPath, directExportSpec);
            var directExportOutput = Path.Combine(root, "direct-export-output");
            Run(repo, cli, "export", ["--spec", directExportSpecPath, "--context", context, "--out", directExportOutput]).RequireSuccess();
            var directExportReport = SpecJson.Read<AuthoringReport>(directExportOutput + ".report.json");
            var directProject = Path.GetDirectoryName(directExportReport.ProjectFile!)!;
            var directVersion = Path.Combine(directProject, "1.0.0.0");
            var directProvenancePath = Path.Combine(directVersion, "Temp", "provenance.json");
            Assert.That(File.Exists(directProvenancePath), Is.True, "Direct export must persist provenance in the native version.");
            var directCaseMapPath = Path.Combine(directVersion, "Temp", ".pixel-authoring-cases.json");
            Assert.That(File.Exists(directCaseMapPath), Is.True, "Direct export must persist structured check baselines in the native version.");
            using (var directCaseMap = JsonDocument.Parse(File.ReadAllText(directCaseMapPath)))
                Assert.That(directCaseMap.RootElement.GetProperty("case-one").GetProperty("scenarioChecks")[0].GetProperty("key").GetString(), Is.EqualTo("direct-check"));
            var directReferences = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(directVersion, "References.ref"));
            var directFixtureId = directReferences.Fixtures.Single();
            using var directFixtureDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(directVersion, "TestCases", directFixtureId, directFixtureId + ".fixture")));
            var directCaseId = directFixtureDocument.RootElement.GetProperty("TestCases")[0].GetString()!;

            var scopedSpec = SpecJson.Read<AutomationSpec>(directExportSpecPath);
            scopedSpec.Name = "Temporary provenance ownership";
            var scopedFixture = scopedSpec.Fixtures.Single();
            var second = SpecJson.Read<AutomationSpec>(directExportSpecPath).Fixtures.Single().Tests.Single();
            second.Key = "case-two";
            second.Name = "Check amount again";
            scopedFixture.Tests.Add(second);
            scopedFixture.OneTimeTeardown = [new StepSpec
            {
                Key = "teardown-probe", ScenarioStepKey = "fixture-cleanup",
                Component = typeof(ExecuteInlineScriptActorComponent).FullName!,
                Scripts = new() { ["ScriptFile"] = "throw new System.Exception(\"deliberate fixture teardown failure\");" }
            }];
            var scopedSpecFile = Path.Combine(root, "scoped-spec.json");
            var scopedOutput = Path.Combine(root, "scoped-output");
            SpecJson.Write(scopedSpecFile, scopedSpec);
            Run(repo, cli, "export", ["--spec", scopedSpecFile, "--context", context, "--out", scopedOutput]).RequireSuccess();
            var scopedProject = Path.GetDirectoryName(SpecJson.Read<AuthoringReport>(scopedOutput + ".report.json").ProjectFile!)!;
            const string scopedVersion = "1.0.0.0";
            var scopedVersionPath = Path.Combine(scopedProject, scopedVersion);
            var scopedFixtureId = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(scopedVersionPath, "References.ref")).Fixtures.Single();
            var scopedTemp = Path.Combine(scopedVersionPath, "Temp");
            var scopedBindings = SpecJson.Read<Dictionary<string, AuthoringCaseBinding>>(Path.Combine(scopedTemp, ".pixel-authoring-cases.json"));
            var scopedRun = RunLocal("scoped-run", scopedProject, runner, root, scopedFixtureId, null);
            Assert.That(scopedRun.ExitCode, Is.EqualTo(1), scopedRun.Output);
            var scopedMappings = scopedRun.Report.GetProperty("scenarioMappings").EnumerateArray().ToArray();
            Assert.That(scopedMappings.Where(m => m.GetProperty("scenarioStepKey").GetString() == "verify-amount")
                .Select(m => m.GetProperty("caseId").GetString()), Is.EquivalentTo(scopedBindings.Values.Select(b => b.TestId)));
            var fixtureMapping = scopedMappings.Single(m => m.GetProperty("scenarioStepKey").GetString() == "fixture-cleanup");
            Assert.That(fixtureMapping.GetProperty("fixtureId").GetString(), Is.EqualTo(scopedFixtureId));
            Assert.That(fixtureMapping.GetProperty("caseId").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(fixtureMapping.GetProperty("lifecyclePhase").GetString(), Is.EqualTo("fixtureTeardown"));
            Assert.That(Directory.EnumerateFiles(scopedOutput, "*.json", SearchOption.AllDirectories)
                .All(file => Path.GetDirectoryName(file) == scopedTemp), Is.True);

            File.Delete(Path.Combine(scopedTemp, "provenance.json"));
            File.Delete(Path.Combine(scopedTemp, ".pixel-authoring-cases.json"));
            var clearedRun = RunLocal("cleared-run", scopedProject, runner, root, scopedFixtureId, null);
            Assert.That(clearedRun.ExitCode, Is.EqualTo(1), clearedRun.Output);
            Assert.That(clearedRun.Report.GetProperty("diagnostics").ToString(), Does.Contain("Assertion failed: direct export"));
            Assert.That(clearedRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Count(m => m.GetProperty("status").GetString() == "unresolved"), Is.EqualTo(3));
            var scopedUpdate = Request("int observed = 1;", "if (observed != 1) throw new System.Exception(\"Assertion failed: direct export\");", includeDataSource: false);
            scopedUpdate.AcknowledgeMissingScenarioBaseline = true;
            SpecJson.Write(scopedSpecFile, scopedUpdate);
            var scopedUpdateArgs = new[] { "--project", scopedProject, "--version", scopedVersion, "--spec", scopedSpecFile,
                "--context", context, "--fixture", scopedFixtureId, "--test", scopedBindings["case-one"].TestId };
            var scopedPlanPath = Path.Combine(root, "scoped-update-plan.json");
            Run(repo, cli, "project-update-plan", scopedUpdateArgs.Concat(["--out", scopedPlanPath]).ToArray()).RequireSuccess();
            Assert.That(SpecJson.Read<ProjectAppendPlan>(scopedPlanPath).ScenarioReviewRequired, Is.True);
            var siblingId = scopedBindings["case-two"].TestId;
            var preserved = Directory.GetFiles(Path.Combine(scopedVersionPath, "TestCases", scopedFixtureId, siblingId))
                .Append(Path.Combine(scopedVersionPath, "References.ref")).ToDictionary(file => file, Hash);
            Run(repo, cli, "project-update-apply", scopedUpdateArgs.Concat(["--plan", scopedPlanPath, "--out", Path.Combine(root, "scoped-applied.json")]).ToArray()).RequireSuccess();
            Assert.That(preserved.All(pair => Hash(pair.Key) == pair.Value), Is.True);
            TestContext.Progress.WriteLine("Temporary metadata CLI proof: two case mappings, fixture teardown mapping, three unresolved native failures after cleanup, explicit-ID update preserved sibling and references.");

            // Migrate all supported legacy metadata locations as part of an update transaction.
            // A successful migration must remove the legacy source files so clearing Temp later
            // cannot resurrect an obsolete scenario mapping or assertion baseline.
            // Use a fresh two-case project so migration proves that records absent
            // from Temp fall back to the selected version's legacy metadata.
            var legacySeedSpec = SpecJson.Read<AutomationSpec>(directExportSpecPath);
            legacySeedSpec.Name = "T12 Legacy Metadata Migration";
            legacySeedSpec.Namespace = "Pixel.Generated.T12LegacyMigration";
            legacySeedSpec.DataModels = legacySeedSpec.DataModels.ToDictionary(pair => pair.Key,
                pair => pair.Value.Replace("Pixel.Generated.T12DirectExport", legacySeedSpec.Namespace, StringComparison.Ordinal));
            foreach (var source in legacySeedSpec.DataSources)
                source.RowType = source.RowType.Replace("Pixel.Generated.T12DirectExport", legacySeedSpec.Namespace, StringComparison.Ordinal);
            var legacySecondCase = SpecJson.Read<AutomationSpec>(directExportSpecPath).Fixtures.Single().Tests.Single();
            legacySecondCase.Key = "case-two";
            legacySecondCase.Name = "Second legacy case";
            legacySeedSpec.Fixtures.Single().Tests.Add(legacySecondCase);
            var legacySeedSpecPath = Path.Combine(root, "legacy-two-case-seed.json");
            SpecJson.Write(legacySeedSpecPath, legacySeedSpec);
            var legacySeedOutput = Path.Combine(root, "legacy-two-case-seed-output");
            Run(repo, cli, "export", ["--spec", legacySeedSpecPath, "--context", context, "--out", legacySeedOutput]).RequireSuccess();
            var legacyProject = Path.GetDirectoryName(SpecJson.Read<AuthoringReport>(legacySeedOutput + ".report.json").ProjectFile!)!;
            var legacyVersionPath = Path.Combine(legacyProject, "1.0.0.0");
            var legacyTempPath = Path.Combine(legacyVersionPath, "Temp");
            var legacyCaseMapPath = Path.Combine(legacyTempPath, ".pixel-authoring-cases.json");
            var legacyBindings = SpecJson.Read<Dictionary<string, AuthoringCaseBinding>>(legacyCaseMapPath);
            var legacyFixtureId = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(legacyVersionPath, "References.ref")).Fixtures.Single();
            var legacyCaseId = legacyBindings["case-one"].TestId;
            SpecJson.Write(Path.Combine(legacyProject, ".pixel-authoring-cases.json"), legacyBindings);
            SpecJson.Write(Path.Combine(legacyVersionPath, ".pixel-authoring-cases.json"), legacyBindings);
            File.Delete(legacyCaseMapPath);
            var legacyOrigins = SpecJson.Read<Dictionary<string, StepOrigin>>(Path.Combine(legacyTempPath, "provenance.json"));
            var legacyFixtureFile = Path.Combine(legacyVersionPath, "TestCases", legacyFixtureId, legacyFixtureId + ".fixture");
            var legacyNativeCaseIds = new NativeSerializer().Deserialize<TestFixture>(legacyFixtureFile).TestCases;
            Assert.That(legacyNativeCaseIds, Has.Count.EqualTo(2));
            var siblingCaseId = legacyNativeCaseIds.Single(id => id != legacyCaseId);
            var siblingOriginKey = legacyOrigins.Single(pair => pair.Key.StartsWith(siblingCaseId + "/", StringComparison.Ordinal) &&
                pair.Value.ScenarioStepKey == "verify-amount").Key;
            var firstCaseOriginKey = legacyOrigins.Single(pair => pair.Key.StartsWith(legacyCaseId + "/", StringComparison.Ordinal) &&
                pair.Value.ScenarioStepKey == "verify-amount").Key;
            var legacySecondVersion = Path.Combine(legacyProject, "2.0.0.0");
            CopyDirectory(legacyVersionPath, legacySecondVersion);
            var nativeProjectFile = Directory.GetFiles(legacyProject, "*.atm", SearchOption.TopDirectoryOnly).Single();
            var nativeProject = new NativeSerializer().Deserialize<AutomationProject>(nativeProjectFile);
            nativeProject.AvailableVersions.Add(new VersionInfo(new Version(2, 0, 0, 0)));
            new NativeSerializer().Serialize(nativeProjectFile, nativeProject);
            var versionTwoOrigins = legacyOrigins.ToDictionary(pair => "v2/" + pair.Key, pair => pair.Value with
            {
                ScenarioStepKey = pair.Value.ScenarioStepKey == null ? null : pair.Value.ScenarioStepKey + "-v2",
                Version = "2.0.0.0"
            });
            var rootOrigins = legacyOrigins.ToDictionary(pair => pair.Key, pair => pair.Value);
            // The sibling's valid v1 record is at project root. The conflicting
            // version-root record is tagged for v2 and must be filtered before
            // it can shadow the project-root record.
            rootOrigins[siblingOriginKey] = legacyOrigins[siblingOriginKey] with
                { ScenarioStepKey = "verify-amount-v1-root", Version = "1.0.0.0" };
            var versionRootOrigins = legacyOrigins.ToDictionary(pair => pair.Key, pair => pair.Value);
            versionRootOrigins[siblingOriginKey] = versionRootOrigins[siblingOriginKey] with
                { ScenarioStepKey = "wrong-version-sibling", Version = "2.0.0.0" };
            // Give the first case a distinct legacy value as well. The selected
            // Temp record must win over this eligible version-root record.
            versionRootOrigins[firstCaseOriginKey] = versionRootOrigins[firstCaseOriginKey] with
                { ScenarioStepKey = "version-root-first-case", Version = "1.0.0.0" };
            rootOrigins[firstCaseOriginKey] = rootOrigins[firstCaseOriginKey] with
                { ScenarioStepKey = "legacy-first-case" };
            foreach (var pair in versionTwoOrigins) rootOrigins[pair.Key] = pair.Value;
            SpecJson.Write(Path.Combine(legacyProject, "provenance.json"), rootOrigins);
            // Keep only the first case in Temp. Its value overrides both legacy
            // locations; case-two must be recovered from the project root.
            var firstCaseTempOrigins = legacyOrigins.Where(pair => pair.Key.StartsWith(legacyCaseId + "/", StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            SpecJson.Write(Path.Combine(legacyTempPath, "provenance.json"), firstCaseTempOrigins);
            File.Delete(Path.Combine(legacySecondVersion, "Temp", "provenance.json"));
            SpecJson.Write(Path.Combine(legacyVersionPath, "provenance.json"), versionRootOrigins);
            var legacyVersionTwoRun = RunLocal("legacy-v2-before-migration", legacyProject, runner, root, legacyFixtureId, legacyCaseId, "2.0.0.0");
            Assert.That(legacyVersionTwoRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Any(mapping => mapping.GetProperty("status").GetString() == "matched" &&
                    mapping.GetProperty("scenarioStepKey").GetString() == "verify-amount-v2"), Is.True,
                $"The untouched version must resolve its own root provenance before migration: {legacyVersionTwoRun.Report.GetProperty("scenarioMappings")}");
            var legacyBeforeUpdateRun = RunLocal("legacy-before-update-run", legacyProject, runner, root, legacyFixtureId, legacyCaseId);
            Assert.That(legacyBeforeUpdateRun.ExitCode, Is.EqualTo(1), legacyBeforeUpdateRun.Output);
            Assert.That(legacyBeforeUpdateRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Any(mapping => mapping.GetProperty("status").GetString() == "matched" &&
                    mapping.GetProperty("scenarioStepKey").GetString() == "verify-amount"), Is.True,
                "Temp must override the distinct selected-version version-root mapping.");
            var legacySiblingRun = RunLocal("legacy-sibling-before-migration", legacyProject, runner, root, legacyFixtureId, siblingCaseId);
            Assert.That(legacySiblingRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Any(mapping => mapping.GetProperty("status").GetString() == "matched" &&
                    mapping.GetProperty("scenarioStepKey").GetString() == "verify-amount-v1-root"), Is.True,
                "The sibling omitted from Temp must use the valid project-root v1 record, not the version-root v2 record.");

            var legacyUpdate = Request("int observed = Amount + 1;",
                "if (observed != 1) throw new System.Exception(\"Assertion failed: legacy migration\");", includeDataSource: false);
            legacyUpdate.AcknowledgeMissingScenarioBaseline = true;
            legacyUpdate.ScenarioChecks = [new ScenarioCheck { Key = "direct-check-v2", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            legacyUpdate.Fixtures[0].Tests[0].Steps.Single(step => step.Key == "assertion").ScenarioStepKey = "verify-amount-v2";
            legacyUpdate.Fixtures[0].Tests[0].Steps.Single(step => step.Key == "assertion").ScenarioCheckKeys = ["direct-check-v2"];
            var legacySpecPath = Path.Combine(root, "legacy-migration-update.json");
            SpecJson.Write(legacySpecPath, legacyUpdate);
            var legacyUpdateArgs = new[] { "--project", legacyProject, "--version", "1.0.0.0", "--spec", legacySpecPath,
                "--context", context, "--fixture", legacyFixtureId, "--test", legacyCaseId };
            var legacyPlanPath = Path.Combine(root, "legacy-migration-plan.json");
            Run(repo, cli, "project-update-plan", legacyUpdateArgs.Concat(["--out", legacyPlanPath]).ToArray()).RequireSuccess();
            var legacyPlan = SpecJson.Read<ProjectAppendPlan>(legacyPlanPath);
            Assert.That(legacyPlan.Changes.Where(change => change.Operation == "delete").Select(change => change.Path),
                Is.EquivalentTo(new[] { "1.0.0.0/.pixel-authoring-cases.json", "1.0.0.0/provenance.json" }));
            Run(repo, cli, "project-update-apply", legacyUpdateArgs.Concat(["--plan", legacyPlanPath,
                "--out", Path.Combine(root, "legacy-migration-applied.json")]).ToArray()).RequireSuccess();
            Assert.That(File.Exists(Path.Combine(legacyProject, ".pixel-authoring-cases.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(legacyProject, "provenance.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(legacyVersionPath, ".pixel-authoring-cases.json")), Is.False);
            Assert.That(File.Exists(Path.Combine(legacyVersionPath, "provenance.json")), Is.False);
            Assert.That(File.Exists(Path.Combine(legacyVersionPath, ".pixel-authoring-metadata-migrated")), Is.True);
            var migratedProvenancePath = Path.Combine(legacyTempPath, "provenance.json");
            var migratedOrigins = SpecJson.Read<Dictionary<string, StepOrigin>>(migratedProvenancePath);
            Assert.That(migratedOrigins.Values.Any(origin => origin.ScenarioStepKey == "verify-amount-v2"), Is.True);
            Assert.That(migratedOrigins.Any(pair => pair.Key.StartsWith(legacyCaseId + "/", StringComparison.Ordinal) &&
                pair.Value.ScenarioStepKey == "verify-amount"), Is.False,
                "Updating the selected case removes its superseded legacy scenario mapping.");
            Assert.That(migratedOrigins.TryGetValue(siblingOriginKey, out var migratedSibling) &&
                migratedSibling.ScenarioStepKey == "verify-amount-v1-root", Is.True,
                "Migration must preserve the valid legacy sibling mapping omitted from Temp.");

            var migratedSiblingRun = RunLocal("legacy-sibling-after-migration", legacyProject, runner, root, legacyFixtureId, siblingCaseId);
            Assert.That(migratedSiblingRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Any(mapping => mapping.GetProperty("status").GetString() == "matched" &&
                    mapping.GetProperty("scenarioStepKey").GetString() == "verify-amount-v1-root"), Is.True,
                "The sibling mapping must continue to resolve through run-local after v1 migration.");

            Directory.Delete(legacyTempPath, recursive: true);
            var legacyAfterClearRun = RunLocal("legacy-after-temp-clear-run", legacyProject, runner, root, legacyFixtureId, legacyCaseId);
            Assert.That(legacyAfterClearRun.ExitCode, Is.EqualTo(1), legacyAfterClearRun.Output);
            Assert.That(legacyAfterClearRun.Report.GetProperty("diagnostics").ToString(), Does.Contain("Assertion failed: legacy migration"));
            Assert.That(legacyAfterClearRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Any(mapping => mapping.GetProperty("status").GetString() == "matched"), Is.False,
                "With Temp cleared, no stale legacy mapping may return.");
            AssertUnresolvedMappingForFailure(legacyAfterClearRun.Report, legacyFixtureId, legacyCaseId);
            var legacySiblingAfterClearRun = RunLocal("legacy-sibling-after-temp-clear", legacyProject, runner, root, legacyFixtureId, siblingCaseId);
            Assert.That(legacySiblingAfterClearRun.ExitCode, Is.EqualTo(1), legacySiblingAfterClearRun.Output);
            Assert.That(legacySiblingAfterClearRun.Report.GetProperty("diagnostics").ToString(), Does.Contain("Assertion failed: direct export"));
            Assert.That(legacySiblingAfterClearRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Any(mapping => mapping.GetProperty("status").GetString() == "matched"), Is.False,
                "After clearing migrated v1 Temp, the sibling keeps its native failure but loses its scenario mapping.");
            AssertUnresolvedMappingForFailure(legacySiblingAfterClearRun.Report, legacyFixtureId, siblingCaseId);
            var untouchedVersionRun = RunLocal("legacy-v2-after-v1-temp-clear", legacyProject, runner, root, legacyFixtureId, legacyCaseId, "2.0.0.0");
            Assert.That(untouchedVersionRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Any(mapping => mapping.GetProperty("status").GetString() == "matched" &&
                    mapping.GetProperty("scenarioStepKey").GetString() == "verify-amount-v2"), Is.True,
                "Clearing migrated version 1 metadata must leave version 2 root provenance available.");

            var evidenceProject = Path.Combine(root, "legacy-with-supplied-check-baseline");
            CopyDirectory(legacyProject, evidenceProject);
            var evidenceSpec = Request("int observed = Amount + 1;",
                "if (observed != 2) throw new System.Exception(\"Assertion failed: supplied baseline\");", includeDataSource: false);
            evidenceSpec.ScenarioChecks = [new ScenarioCheck { Key = "direct-check", Observable = "observed", Comparison = "notEquals", Expected = JsonDocument.Parse("2").RootElement.Clone() }];
            evidenceSpec.PreviousScenarioChecks = [new ScenarioCheck { Key = "direct-check", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            evidenceSpec.Fixtures[0].Tests[0].Steps.Single(step => step.Key == "assertion").ScenarioCheckKeys = ["direct-check"];
            var evidenceSpecPath = Path.Combine(root, "supplied-baseline-update.json");
            SpecJson.Write(evidenceSpecPath, evidenceSpec);
            var evidenceArgs = new[] { "--project", evidenceProject, "--version", "1.0.0.0", "--spec", evidenceSpecPath,
                "--context", context, "--fixture", legacyFixtureId, "--test", legacyCaseId };
            var evidenceHashes = ProjectHashes(evidenceProject);
            evidenceSpec.PreviousScenarioChecks = [new ScenarioCheck { Key = "direct-check", Observable = "", Comparison = "typo", Expected = JsonDocument.Parse("true").RootElement.Clone() }];
            SpecJson.Write(evidenceSpecPath, evidenceSpec);
            var invalidBaseline = Run(repo, cli, "project-update-plan", evidenceArgs.Concat(["--out", Path.Combine(root, "invalid-prior-check-plan.json")]).ToArray());
            Assert.That(invalidBaseline.ExitCode, Is.EqualTo(2), invalidBaseline.Output);
            Assert.That(invalidBaseline.Output, Does.Contain("SCENARIO_BASELINE_INVALID"));
            Assert.That(invalidBaseline.Output, Does.Contain("previousScenarioChecks[0].comparison"));
            Assert.That(ProjectHashes(evidenceProject), Is.EqualTo(evidenceHashes));
            evidenceSpec.PreviousScenarioChecks = [new ScenarioCheck { Key = "direct-check", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            SpecJson.Write(evidenceSpecPath, evidenceSpec);
            var evidencePlanPath = Path.Combine(root, "supplied-baseline-plan.json");
            Run(repo, cli, "project-update-plan", evidenceArgs.Concat(["--out", evidencePlanPath]).ToArray()).RequireSuccess();
            var evidencePlan = SpecJson.Read<ProjectAppendPlan>(evidencePlanPath);
            Assert.That(evidencePlan.ScenarioBaselineUnavailable, Is.True);
            Assert.That(evidencePlan.ScenarioBaselineEvidenceSupplied, Is.True);
            Assert.That(evidencePlan.ScenarioEdits?.Select(edit => edit.Field).OrderBy(field => field), Is.EqualTo(new[] { "comparison", "expected" }));
            var evidenceTamperedPlan = Path.Combine(root, "supplied-baseline-tampered-plan.json");
            SpecJson.Write(evidenceTamperedPlan, evidencePlan with { ScenarioBaselineEvidenceSupplied = false });
            var invalidEvidenceApproval = Run(repo, cli, "project-update-apply", evidenceArgs.Concat(["--plan", evidenceTamperedPlan,
                "--out", Path.Combine(root, "supplied-baseline-tampered-report.json")]).ToArray());
            Assert.That(invalidEvidenceApproval.ExitCode, Is.EqualTo(2), invalidEvidenceApproval.Output);
            Assert.That(invalidEvidenceApproval.Output, Does.Contain("PROJECT_PLAN_MISMATCH"));
            Assert.That(ProjectHashes(evidenceProject), Is.EqualTo(evidenceHashes));
            Run(repo, cli, "project-update-apply", evidenceArgs.Concat(["--plan", evidencePlanPath,
                "--out", Path.Combine(root, "supplied-baseline-applied.json")]).ToArray()).RequireSuccess();
            TestContext.Progress.WriteLine("supplied prior check definitions validated; first update derived comparison and expected edits; invalid and altered approvals were rejected without writes");

            // Key additions/removals are part of the reviewed receipt, not recomputed
            // from the updated baseline when the same approval is replayed.
            var keyReceiptProject = Path.Combine(root, "check-key-receipt-project");
            CopyDirectory(evidenceProject, keyReceiptProject);
            var keyReceiptBindingsPath = Path.Combine(keyReceiptProject, "1.0.0.0", "Temp", ".pixel-authoring-cases.json");
            var keyReceiptBindings = SpecJson.Read<Dictionary<string, AuthoringCaseBinding>>(keyReceiptBindingsPath);
            var keyReceiptBinding = keyReceiptBindings.Values.Single();
            var storedChecks = keyReceiptBinding.ScenarioChecks ?? throw new AssertionException("Expected the stored structured check baseline.");
            var existingCheck = new ScenarioCheck
            {
                Key = storedChecks.Single().Key,
                Observable = storedChecks.Single().Observable,
                Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone()
            };
            var removedCheck = new ScenarioCheck { Key = "removed-key", Observable = "old", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() };
            keyReceiptBindings["case-one"] = keyReceiptBinding with { ScenarioChecks = [existingCheck, removedCheck] };
            SpecJson.Write(keyReceiptBindingsPath, keyReceiptBindings);
            var keyReceiptRequest = Request("int observed = Amount + 1;", "if (observed != 1) throw new System.Exception(\"Assertion failed: key receipt\");", includeDataSource: false);
            keyReceiptRequest.ScenarioChecks = [existingCheck, new ScenarioCheck { Key = "added-key", Observable = "new", Comparison = "equals", Expected = JsonDocument.Parse("2").RootElement.Clone() }];
            keyReceiptRequest.PreviousScenarioChecks = [existingCheck, removedCheck];
            var keyReceiptSpecPath = Path.Combine(root, "key-receipt-update.json");
            SpecJson.Write(keyReceiptSpecPath, keyReceiptRequest);
            var keyReceiptArgs = new[] { "--project", keyReceiptProject, "--version", "1.0.0.0", "--spec", keyReceiptSpecPath,
                "--context", context, "--fixture", legacyFixtureId, "--test", legacyCaseId };
            var keyReceiptPlanPath = Path.Combine(root, "key-receipt-plan.json");
            Run(repo, cli, "project-update-plan", keyReceiptArgs.Concat(["--out", keyReceiptPlanPath]).ToArray()).RequireSuccess();
            var keyReceiptPlan = SpecJson.Read<ProjectAppendPlan>(keyReceiptPlanPath);
            Assert.That(keyReceiptPlan.RemovedScenarioCheckKeys, Is.EqualTo(new[] { "removed-key" }));
            Assert.That(keyReceiptPlan.AddedScenarioCheckKeys, Is.EqualTo(new[] { "added-key" }));
            Run(repo, cli, "project-update-apply", keyReceiptArgs.Concat(["--plan", keyReceiptPlanPath,
                "--out", Path.Combine(root, "key-receipt-applied.json")]).ToArray()).RequireSuccess();
            var keyReceiptHashes = ProjectHashes(keyReceiptProject);
            var keyReceiptReplay = Run(repo, cli, "project-update-apply", keyReceiptArgs.Concat(["--plan", keyReceiptPlanPath,
                "--out", Path.Combine(root, "key-receipt-replayed.json")]).ToArray());
            Assert.That(keyReceiptReplay.ExitCode, Is.Zero, keyReceiptReplay.Output);
            Assert.That(SpecJson.Read<ProjectAppendPlan>(Path.Combine(root, "key-receipt-replayed.json")).Changes, Is.Empty);
            Assert.That(ProjectHashes(keyReceiptProject), Is.EqualTo(keyReceiptHashes));
            foreach (var (tamperedPlan, name) in new[]
            {
                (keyReceiptPlan with { RemovedScenarioCheckKeys = ["other-removed"] }, "removed"),
                (keyReceiptPlan with { AddedScenarioCheckKeys = ["other-added"] }, "added")
            })
            {
                var tamperedPath = Path.Combine(root, $"key-receipt-tampered-{name}.json");
                SpecJson.Write(tamperedPath, tamperedPlan);
                var rejected = Run(repo, cli, "project-update-apply", keyReceiptArgs.Concat(["--plan", tamperedPath,
                    "--out", Path.Combine(root, $"key-receipt-tampered-{name}-report.json")]).ToArray());
                Assert.That(rejected.ExitCode, Is.EqualTo(2), rejected.Output);
                Assert.That(rejected.Output, Does.Contain("PROJECT_PLAN_MISMATCH"));
                Assert.That(ProjectHashes(keyReceiptProject), Is.EqualTo(keyReceiptHashes));
            }
            TestContext.Progress.WriteLine("check-key approval receipt: removed/added keys persisted; exact replay wrote zero files; altered removed and added lists rejected with identical project hashes");

            var additionProject = Path.Combine(root, "check-addition-review-project");
            CopyDirectory(directProject, additionProject);
            // Start from the exact spec applied to evidenceProject so the control
            // plan changes only by adding a check; its existing check, assertion,
            // and component association remain identical.
            var additionRequest = SpecJson.Read<AutomationSpec>(evidenceSpecPath);
            var preservedAdditionCheck = additionRequest.ScenarioChecks!.Single();
            var additionSpecPath = Path.Combine(root, "check-addition-review.json");
            SpecJson.Write(additionSpecPath, additionRequest);
            var additionArgs = new[] { "--project", additionProject, "--version", "1.0.0.0", "--spec", additionSpecPath,
                "--context", context, "--fixture", directFixtureId, "--test", directCaseId };
            var additionSeedPlanPath = Path.Combine(root, "check-addition-review-seed-plan.json");
            Run(repo, cli, "project-update-plan", additionArgs.Concat(["--out", additionSeedPlanPath]).ToArray()).RequireSuccess();
            Run(repo, cli, "project-update-apply", additionArgs.Concat(["--plan", additionSeedPlanPath,
                "--out", Path.Combine(root, "check-addition-review-seed-applied.json")]).ToArray()).RequireSuccess();
            // The exact evidence request has now been applied. Drop only the
            // no-longer-needed previous-check evidence to plan against its stored
            // post-apply baseline, avoiding a replay of the original reviewed edit.
            additionRequest.PreviousScenarioChecks = null;
            SpecJson.Write(additionSpecPath, additionRequest);
            var noAdditionPlanPath = Path.Combine(root, "check-addition-review-no-addition-plan.json");
            Run(repo, cli, "project-update-plan", additionArgs.Concat(["--out", noAdditionPlanPath]).ToArray()).RequireSuccess();
            var noAdditionPlan = SpecJson.Read<ProjectAppendPlan>(noAdditionPlanPath);
            Assert.That(noAdditionPlan.ScenarioReviewRequired, Is.False,
                $"With the exact applied check and assertion unchanged, the baseline request needs no additional review: {JsonSerializer.Serialize(noAdditionPlan)}");
            Assert.That(noAdditionPlan.AddedScenarioCheckKeys ?? [], Is.Empty);
            Assert.That(noAdditionPlan.RemovedScenarioCheckKeys ?? [], Is.Empty);
            Assert.That(noAdditionPlan.ScenarioEdits ?? [], Is.Empty);

            additionRequest.ScenarioChecks =
            [
                preservedAdditionCheck,
                new ScenarioCheck { Key = "added-only", Observable = "status", Comparison = "equals", Expected = JsonDocument.Parse("\"ready\"").RootElement.Clone() }
            ];
            SpecJson.Write(additionSpecPath, additionRequest);
            var additionPlanPath = Path.Combine(root, "check-addition-review-plan.json");
            Run(repo, cli, "project-update-plan", additionArgs.Concat(["--out", additionPlanPath]).ToArray()).RequireSuccess();
            var additionPlan = SpecJson.Read<ProjectAppendPlan>(additionPlanPath);
            Assert.That(additionPlan.AddedScenarioCheckKeys, Is.EqualTo(new[] { "added-only" }));
            Assert.That(additionPlan.RemovedScenarioCheckKeys ?? [], Is.Empty);
            Assert.That(additionPlan.ScenarioEdits ?? [], Is.Empty);
            Assert.That(additionPlan.ScenarioReviewRequired, Is.True, "Adding a structured check requires QA review even when existing checks and scripts are unchanged.");
            var additionHashes = ProjectHashes(additionProject);
            var additionTamperedPath = Path.Combine(root, "check-addition-review-tampered.json");
            SpecJson.Write(additionTamperedPath, additionPlan with { ScenarioReviewRequired = false });
            var additionRejected = Run(repo, cli, "project-update-apply", additionArgs.Concat(["--plan", additionTamperedPath,
                "--out", Path.Combine(root, "check-addition-review-rejected.json")]).ToArray());
            Assert.That(additionRejected.ExitCode, Is.EqualTo(2), additionRejected.Output);
            Assert.That(additionRejected.Output, Does.Contain("PROJECT_PLAN_MISMATCH"));
            Assert.That(ProjectHashes(additionProject), Is.EqualTo(additionHashes));

            var legacyHashesBeforeReject = ProjectHashes(legacyProject);
            var priorEvidence = new List<ScenarioCheck>
            {
                new() { Key = "prior-key", Observable = "value", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }
            };
            var insufficientEvidence = new (string Name, List<ScenarioCheck>? Proposed, string[] Removed, string[] Added)[]
            {
                ("omitted-proposed", null, [], []),
                ("empty-proposed", [], ["prior-key"], []),
                ("disjoint-proposed", [new ScenarioCheck { Key = "disjoint-key", Observable = "value", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }], ["prior-key"], ["disjoint-key"])
            };
            foreach (var probe in insufficientEvidence)
            {
                legacyUpdate.AcknowledgeMissingScenarioBaseline = false;
                legacyUpdate.PreviousScenarioChecks = priorEvidence;
                legacyUpdate.ScenarioChecks = probe.Proposed;
                SpecJson.Write(legacySpecPath, legacyUpdate);
                var planPath = Path.Combine(root, $"{probe.Name}-plan.json");
                Run(repo, cli, "project-update-plan", legacyUpdateArgs.Concat(["--out", planPath]).ToArray()).RequireSuccess();
                var reviewed = SpecJson.Read<ProjectAppendPlan>(planPath);
                Assert.That(reviewed.ScenarioBaselineUnavailable, Is.True, probe.Name);
                Assert.That(reviewed.RemovedScenarioCheckKeys ?? [], Is.EqualTo(probe.Removed), probe.Name);
                Assert.That(reviewed.AddedScenarioCheckKeys ?? [], Is.EqualTo(probe.Added), probe.Name);
                var rejected = Run(repo, cli, "project-update-apply", legacyUpdateArgs.Concat(["--plan", planPath,
                    "--out", Path.Combine(root, $"{probe.Name}-rejected.json")]).ToArray());
                Assert.That(rejected.ExitCode, Is.EqualTo(2), rejected.Output);
                Assert.That(rejected.Output, Does.Contain("SCENARIO_BASELINE_ACK_REQUIRED"));
                Assert.That(ProjectHashes(legacyProject), Is.EqualTo(legacyHashesBeforeReject), probe.Name);
            }
            legacyUpdate.PreviousScenarioChecks = null;
            legacyUpdate.ScenarioChecks = [new ScenarioCheck { Key = "direct-check-v2", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            SpecJson.Write(legacySpecPath, legacyUpdate);
            var missingBaselinePlanPath = Path.Combine(root, "missing-baseline-plan.json");
            Run(repo, cli, "project-update-plan", legacyUpdateArgs.Concat(["--out", missingBaselinePlanPath]).ToArray()).RequireSuccess();
            var missingBaselineApply = Run(repo, cli, "project-update-apply", legacyUpdateArgs.Concat(["--plan", missingBaselinePlanPath,
                "--out", Path.Combine(root, "missing-baseline-rejected.json")]).ToArray());
            Assert.That(missingBaselineApply.ExitCode, Is.EqualTo(2), missingBaselineApply.Output);
            Assert.That(missingBaselineApply.Output, Does.Contain("SCENARIO_BASELINE_ACK_REQUIRED"));
            Assert.That(ProjectHashes(legacyProject), Is.EqualTo(legacyHashesBeforeReject),
                "An unacknowledged missing-baseline update must not write any project file.");

            legacyUpdate.AcknowledgeMissingScenarioBaseline = true;
            SpecJson.Write(legacySpecPath, legacyUpdate);
            var acknowledgedArgs = new[] { "--project", legacyProject, "--version", "1.0.0.0", "--spec", legacySpecPath,
                "--context", context, "--fixture", legacyFixtureId, "--test", legacyCaseId };
            var acknowledgedPlanPath = Path.Combine(root, "missing-baseline-acknowledged-plan.json");
            Run(repo, cli, "project-update-plan", acknowledgedArgs.Concat(["--out", acknowledgedPlanPath]).ToArray()).RequireSuccess();
            var acknowledgedPlan = SpecJson.Read<ProjectAppendPlan>(acknowledgedPlanPath);
            Assert.That(acknowledgedPlan.ScenarioBaselineUnavailable, Is.True);
            Assert.That(acknowledgedPlan.ScenarioBaselineAcknowledged, Is.True);
            var tamperedAcknowledgementPath = Path.Combine(root, "missing-baseline-tampered-plan.json");
            SpecJson.Write(tamperedAcknowledgementPath, acknowledgedPlan with { ScenarioBaselineAcknowledged = false });
            var tamperedAcknowledgement = Run(repo, cli, "project-update-apply", acknowledgedArgs.Concat(["--plan", tamperedAcknowledgementPath,
                "--out", Path.Combine(root, "missing-baseline-tampered.json")]).ToArray());
            Assert.That(tamperedAcknowledgement.ExitCode, Is.EqualTo(2), tamperedAcknowledgement.Output);
            Assert.That(tamperedAcknowledgement.Output, Does.Contain("PROJECT_PLAN_MISMATCH"));
            Assert.That(ProjectHashes(legacyProject), Is.EqualTo(legacyHashesBeforeReject),
                "Changing the acknowledgement after review must not write project files.");
            Run(repo, cli, "project-update-apply", acknowledgedArgs.Concat(["--plan", acknowledgedPlanPath,
                "--out", Path.Combine(root, "missing-baseline-acknowledged-applied.json")]).ToArray()).RequireSuccess();
            var postAcknowledgedOrigins = SpecJson.Read<Dictionary<string, StepOrigin>>(Path.Combine(legacyVersionPath, "Temp", "provenance.json"));
            Assert.That(postAcknowledgedOrigins.Values.Any(origin => origin.ScenarioStepKey == "verify-amount"), Is.False,
                "A later update must not reimport the stale shared root mapping after Temp was cleared.");
            var postAcknowledgedBindings = SpecJson.Read<Dictionary<string, AuthoringCaseBinding>>(Path.Combine(legacyVersionPath, "Temp", ".pixel-authoring-cases.json"));
            Assert.That(postAcknowledgedBindings["case-one"].ScenarioChecks?.Select(check => check.Key), Is.EqualTo(new[] { "direct-check-v2" }),
                "A later update must not reimport the legacy assertion baseline after Temp was cleared.");
            TestContext.Progress.WriteLine($"legacy migration: both root-backed versions mapped before migration; v1 apply removed version-root files but preserved shared root metadata; after clearing v1 Temp, v1 retained its native failure without mapping while v2 still mapped; replan marked the v1 baseline unavailable. Empty prior definitions and missing acknowledgment were rejected with unchanged hashes; explicit acknowledgment and validated prior definitions were covered separately.");

            // Exercise check-edit approval as the first update against a fresh
            // direct export, before any implementation or lifecycle mutation.
            var replaySpecPath = Path.Combine(root, "direct-check-replay-source.json");
            var replaySource = SpecJson.Read<AutomationSpec>(directExportSpecPath);
            replaySource.Name = "T12 Direct Check Replay";
            replaySource.Namespace = "Pixel.Generated.T12DirectCheckReplay";
            replaySource.Fixtures[0].OneTimeTeardown.Clear();
            replaySource.DataModels = new()
            {
                ["ProcessDataModel.cs"] = "namespace Pixel.Generated.T12DirectCheckReplay; public class ProcessDataModel {}",
                ["Row.cs"] = "namespace Pixel.Generated.T12DirectCheckReplay; public class Row { public int Amount { get; set; } }"
            };
            replaySource.DataSources.Single().RowType = "Pixel.Generated.T12DirectCheckReplay.Row";
            SpecJson.Write(replaySpecPath, replaySource);
            var replayOutput = Path.Combine(root, "direct-check-replay-output");
            Run(repo, cli, "export", ["--spec", replaySpecPath, "--context", context, "--out", replayOutput]).RequireSuccess();
            var replayProject = Path.GetDirectoryName(SpecJson.Read<AuthoringReport>(replayOutput + ".report.json").ProjectFile!)!;
            var replayVersion = Path.Combine(replayProject, "1.0.0.0");
            var replayReferences = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(replayVersion, "References.ref"));
            var replayFixtureId = replayReferences.Fixtures.Single();
            using var replayFixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(replayVersion, "TestCases", replayFixtureId, replayFixtureId + ".fixture")));
            var replayCaseId = replayFixture.RootElement.GetProperty("TestCases")[0].GetString()!;
            var replayRequestPath = Path.Combine(root, "direct-check-replay-request.json");
            var replayRequest = SpecJson.Read<AutomationSpec>(replaySpecPath);
            replayRequest.DataModels.Clear();
            replayRequest.ScenarioChecks = [new ScenarioCheck { Key = "direct-check", Observable = "observed", Comparison = "notEquals", Expected = JsonDocument.Parse("2").RootElement.Clone() }];
            replayRequest.ScenarioEdits =
            [
                new ScenarioEditSpec("direct-check", "comparison", JsonDocument.Parse("\"equals\"").RootElement.Clone(), JsonDocument.Parse("\"notEquals\"").RootElement.Clone(), "QA approved comparison change"),
                new ScenarioEditSpec("direct-check", "expected", JsonDocument.Parse("1").RootElement.Clone(), JsonDocument.Parse("2").RootElement.Clone(), "QA approved expected value change")
            ];
            SpecJson.Write(replayRequestPath, replayRequest);
            Assert.That(File.ReadAllText(replayRequestPath), Does.Not.Contain("previousScenarioChecks"));
            Assert.That(File.ReadAllText(replayRequestPath), Does.Not.Contain("acknowledgeMissingScenarioBaseline"));
            var replayArgs = new[] { "--project", replayProject, "--version", "1.0.0.0", "--spec", replayRequestPath, "--context", context, "--fixture", replayFixtureId, "--test", replayCaseId };
            var replayPlanPath = Path.Combine(root, "direct-check-replay-plan.json");
            Run(repo, cli, "project-update-plan", replayArgs.Concat(["--out", replayPlanPath]).ToArray()).RequireSuccess();
            var replayApproved = SpecJson.Read<ProjectAppendPlan>(replayPlanPath);
            Assert.That(replayApproved.ScenarioEdits?.Select(edit => edit.Field).OrderBy(field => field), Is.EqualTo(new[] { "comparison", "expected" }));
            var replayAppliedPath = Path.Combine(root, "direct-check-replay-applied.json");
            Run(repo, cli, "project-update-apply", replayArgs.Concat(["--plan", replayPlanPath, "--out", replayAppliedPath]).ToArray()).RequireSuccess();
            var replayHashes = ProjectHashes(replayProject);
            var replayAgainPath = Path.Combine(root, "direct-check-replay-again.json");
            Run(repo, cli, "project-update-apply", replayArgs.Concat(["--plan", replayPlanPath, "--out", replayAgainPath]).ToArray()).RequireSuccess();
            Assert.That(SpecJson.Read<ProjectAppendPlan>(replayAgainPath).Changes, Is.Empty);
            Assert.That(ProjectHashes(replayProject), Is.EqualTo(replayHashes), "Exact approved replay must make zero project writes.");
            foreach (var (tampered, index) in new[]
            {
                replayApproved with { ScenarioEdits = [] },
                replayApproved with { ScenarioReviewRequired = !replayApproved.ScenarioReviewRequired },
                replayApproved with { Changes = [replayApproved.Changes[0] with { Path = "1.0.0.0/other.file" }] }
            }.Select((plan, index) => (plan, index)))
            {
                var tamperedPath = Path.Combine(root, $"direct-check-replay-tampered-{index}.json");
                SpecJson.Write(tamperedPath, tampered);
                var rejected = Run(repo, cli, "project-update-apply", replayArgs.Concat(["--plan", tamperedPath, "--out", Path.Combine(root, $"direct-check-replay-tampered-report-{index}.json")]).ToArray());
                Assert.That(rejected.ExitCode, Is.EqualTo(2), rejected.Output);
                Assert.That(rejected.Output, Does.Contain("PROJECT_PLAN_MISMATCH"));
                Assert.That(ProjectHashes(replayProject), Is.EqualTo(replayHashes), "Tampered approval must leave every native project file unchanged.");
            }
            TestContext.Progress.WriteLine($"fresh direct-export check baseline: first update derived {JsonSerializer.Serialize(replayApproved.ScenarioEdits)}; exact replay changes=0; tampered approval variants rejected=2 with full project hashes unchanged");

            var directRun = RunLocal("direct-export-run", directProject, runner, root, directFixtureId, directCaseId);
            Assert.That(directRun.ExitCode, Is.EqualTo(1), directRun.Output);
            Assert.That(directRun.Report.GetProperty("outcome").GetString(), Is.EqualTo("assertionFailure"));
            Assert.That(directRun.Report.GetProperty("scenarioMappings").EnumerateArray().Any(item => item.GetProperty("scenarioStepKey").GetString() == "verify-amount" && item.GetProperty("status").GetString() == "matched"), Is.True, "Direct export failure must map before stale mapping removal is checked.");
            Assert.That(File.Exists(directRun.Report.GetProperty("evidencePaths").GetProperty("runnerResults").GetString()!), Is.True);
            var directOldKey = $"{directCaseId}/assertion";
            var directOrigins = SpecJson.Read<Dictionary<string, StepOrigin>>(directProvenancePath);
            var directComponentId = directOrigins.Values.Single(origin => origin.ScenarioStepKey == "verify-amount").ComponentId;
            var unrelatedId = directOrigins.Values.First(origin => origin.ComponentId != directComponentId).ComponentId;
            var componentEvidenceSpecPath = Path.Combine(root, "component-evidence.json");
            SpecJson.Write(componentEvidenceSpecPath, Request("int observed = Amount + 1;", $"throw new System.InvalidOperationException(\"ordinary component failure; unrelated {unrelatedId}\");", includeDataSource: false));
            var componentEvidenceArgs = new[] { "--project", directProject, "--version", "1.0.0.0", "--spec", componentEvidenceSpecPath, "--context", context, "--fixture", directFixtureId, "--test", directCaseId };
            var componentEvidencePlanPath = Path.Combine(root, "component-evidence-plan.json");
            Run(repo, cli, "project-update-plan", componentEvidenceArgs.Concat(["--out", componentEvidencePlanPath]).ToArray()).RequireSuccess();
            Run(repo, cli, "project-update-apply", componentEvidenceArgs.Concat(["--plan", componentEvidencePlanPath, "--out", Path.Combine(root, "component-evidence-applied.json")]).ToArray()).RequireSuccess();
            var fatalRunner = Path.Combine(root, "fatal-runner");
            CopyDirectory(runner, fatalRunner);
            var fatalSettingsPath = Path.Combine(fatalRunner, "appsettings.json");
            var fatalSettings = JsonNode.Parse(File.ReadAllText(fatalSettingsPath))!.AsObject();
            fatalSettings["Serilog"]!["MinimumLevel"] = "Fatal";
            File.WriteAllText(fatalSettingsPath, fatalSettings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            var componentRun = RunLocal("component-run", directProject, fatalRunner, root, directFixtureId, directCaseId);
            Assert.That(componentRun.ExitCode, Is.EqualTo(1), componentRun.Output);
            Assert.That(componentRun.Report.GetProperty("outcome").GetString(), Is.EqualTo("testFailure"));
            var matchedMapping = componentRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Single(item => item.TryGetProperty("scenarioStepKey", out var key) && key.GetString() == "verify-amount");
            Assert.That(matchedMapping.GetProperty("status").GetString(), Is.EqualTo("matched"));
            Assert.That(matchedMapping.GetProperty("nativeComponentId").GetString(), Is.EqualTo(directComponentId));
            Assert.That(matchedMapping.GetProperty("fixtureId").GetString(), Is.EqualTo(directFixtureId));
            Assert.That(matchedMapping.GetProperty("caseId").GetString(), Is.EqualTo(directCaseId));
            Assert.That(matchedMapping.GetProperty("lifecyclePhase").GetString(), Is.EqualTo("testExecution"));
            Assert.That(componentRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Count(item => item.GetProperty("nativeComponentId").GetString() == unrelatedId), Is.Zero,
                "An unrelated GUID in the exception text must not override the captured failing component.");
            Assert.That(componentRun.Report.GetProperty("diagnostics").ToString(), Does.Contain("ordinary component failure; unrelated"));

            var setupSpec = Request("int observed = 1;", "", includeDataSource: false);
            setupSpec.Name = "T12 setup component scope";
            setupSpec.Fixtures[0].Key = "setup-scope-fixture";
            setupSpec.Fixtures[0].Tests[0].Key = "setup-scope-case";
            setupSpec.Fixtures[0].Tests[0].DataSource = "empty";
            setupSpec.DataSources = AutomationSpecDefaults.EnsureDefaultEmptyDataSource(null);
            setupSpec.DataSources.Clear();
            setupSpec.Fixtures[0].Setup =
            [
                new StepSpec { Key = "setup-success", Component = typeof(ExecuteInlineScriptActorComponent).FullName!, Scripts = new() { ["ScriptFile"] = "System.Diagnostics.Debug.WriteLine(\"setup actor completed\");" } },
                new StepSpec { Key = "setup-failure", ScenarioStepKey = "setup-component-failure", Component = typeof(Pixel.Automation.Core.Components.Loops.WhileLoopEntity).FullName!, Scripts = new() { ["ScriptFile"] = "throw new System.InvalidOperationException(\"setup component boundary failure\"); return false;" } }
            ];
            var setupSpecPath = Path.Combine(root, "setup-component-failure.json");
            SpecJson.Write(setupSpecPath, setupSpec);
            var setupAppendArgs = new[] { "--project", directProject, "--version", "1.0.0.0", "--spec", setupSpecPath, "--context", context };
            var setupAppendPlan = Path.Combine(root, "setup-component-plan.json");
            Run(repo, cli, "project-plan", setupAppendArgs.Concat(["--out", setupAppendPlan]).ToArray()).RequireSuccess();
            Run(repo, cli, "project-apply", setupAppendArgs.Concat(["--plan", setupAppendPlan, "--out", Path.Combine(root, "setup-component-applied.json")]).ToArray()).RequireSuccess();
            var afterSetupReferences = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(directVersion, "References.ref"));
            var setupFixtureId = afterSetupReferences.Fixtures.Single(id => id != directFixtureId);
            using var setupFixtureDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(directVersion, "TestCases", setupFixtureId, setupFixtureId + ".fixture")));
            var setupCaseId = setupFixtureDoc.RootElement.GetProperty("TestCases")[0].GetString()!;
            var setupRun = RunLocal("setup-component-run", directProject, fatalRunner, root, setupFixtureId, setupCaseId);
            Assert.That(setupRun.ExitCode, Is.EqualTo(1), setupRun.Output);
            Assert.That(setupRun.Report.GetProperty("outcome").GetString(), Is.EqualTo("setupFailure"));
            var setupNativePath = setupRun.Report.GetProperty("evidencePaths").GetProperty("runnerResults").GetString()!;
            using var setupNative = JsonDocument.Parse(File.ReadAllText(setupNativePath));
            TestContext.Progress.WriteLine($"setup lifecycle failures={setupNative.RootElement.GetProperty("lifecycleFailures")}");
            var setupMapping = setupRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Single(item => item.TryGetProperty("scenarioStepKey", out var key) && key.GetString() == "setup-component-failure");
            Assert.That(setupMapping.GetProperty("lifecyclePhase").GetString(), Is.EqualTo("testSetup"));
            Assert.That(setupMapping.GetProperty("nativeComponentId").GetString(), Is.Not.Empty);
            Assert.That(setupMapping.GetProperty("fixtureId").GetString(), Is.EqualTo(setupFixtureId));
            Assert.That(setupMapping.GetProperty("caseId").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(setupRun.Report.GetProperty("diagnostics").ToString(), Does.Contain("setup component boundary failure"));
            Assert.That(setupNative.RootElement.GetProperty("lifecycleFailures").EnumerateArray()
                .Any(failure => failure.GetProperty("componentId").GetString() == setupMapping.GetProperty("nativeComponentId").GetString() &&
                    failure.GetProperty("phase").GetString() == "testSetup" &&
                    failure.GetProperty("fixtureId").GetString() == setupFixtureId &&
                    failure.GetProperty("caseId").GetString() == setupCaseId), Is.True);
            var setupReportFailure = setupRun.Report.GetProperty("lifecycleFailures").EnumerateArray()
                .Single(failure => failure.GetProperty("componentId").GetString() == setupMapping.GetProperty("nativeComponentId").GetString());
            Assert.That(setupReportFailure.GetProperty("fixtureId").GetString(), Is.EqualTo(setupFixtureId));
            Assert.That(setupReportFailure.GetProperty("caseId").GetString(), Is.EqualTo(setupCaseId));

            var handledExceptionSpec = Request("int observed = 1;", "", includeDataSource: false);
            handledExceptionSpec.Name = "T12 Handled Component Failure";
            handledExceptionSpec.Fixtures[0].Key = "handled-fixture";
            handledExceptionSpec.Fixtures[0].Tests[0].Key = "handled-case";
            handledExceptionSpec.Fixtures[0].Tests[0].DataSource = "empty";
            handledExceptionSpec.Fixtures[0].Tests[0].Steps =
            [
                new StepSpec
                {
                    Key = "handled-sequence",
                    Component = typeof(Pixel.Automation.Core.Components.Sequences.TryCatchSequence).FullName!,
                    Slots = new()
                    {
                        ["Try"] = [new StepSpec
                        {
                            Key = "throw-inside-try",
                            Component = typeof(ExecuteInlineScriptActorComponent).FullName!,
                            Scripts = new() { ["ScriptFile"] = "throw new System.InvalidOperationException(\"handled by TryCatchSequence\");" }
                        }],
                        ["Catch"] = [new StepSpec
                        {
                            Key = "handle-try-failure",
                            Component = typeof(ExecuteInlineScriptActorComponent).FullName!,
                            Scripts = new() { ["ScriptFile"] = "System.Diagnostics.Debug.WriteLine(\"caught\");" }
                        }]
                    }
                }
            ];
            var handledSpecPath = Path.Combine(root, "handled-component-failure.json");
            SpecJson.Write(handledSpecPath, handledExceptionSpec);
            var handledArgs = new[] { "--project", directProject, "--version", "1.0.0.0", "--spec", handledSpecPath, "--context", context };
            var handledPlanPath = Path.Combine(root, "handled-component-plan.json");
            Run(repo, cli, "project-plan", handledArgs.Concat(["--out", handledPlanPath]).ToArray()).RequireSuccess();
            Run(repo, cli, "project-apply", handledArgs.Concat(["--plan", handledPlanPath, "--out", Path.Combine(root, "handled-component-applied.json")]).ToArray()).RequireSuccess();
            var handledFixtureId = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(directVersion, "References.ref"))
                .Fixtures.Single(id => id != directFixtureId && id != setupFixtureId);
            using var handledFixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directVersion, "TestCases", handledFixtureId, handledFixtureId + ".fixture")));
            var handledCaseId = handledFixture.RootElement.GetProperty("TestCases")[0].GetString()!;
            var handledRun = RunLocal("handled-component-run", directProject, runner, root, handledFixtureId, handledCaseId);
            Assert.That(handledRun.ExitCode, Is.Zero, handledRun.Output);
            Assert.That(handledRun.Report.GetProperty("outcome").GetString(), Is.EqualTo("passed"));
            Assert.That(handledRun.Report.GetProperty("rows").EnumerateArray().All(row => row.GetProperty("outcome").GetString() == "passed"), Is.True);
            using (var handledNative = JsonDocument.Parse(File.ReadAllText(handledRun.Report.GetProperty("evidencePaths").GetProperty("runnerResults").GetString()!)))
                Assert.That(handledNative.RootElement.GetProperty("lifecycleFailures").GetArrayLength(), Is.Zero,
                    "An exception handled by TryCatchSequence must not be persisted as an unhandled lifecycle failure.");

            var environmentFailureSpec = Request("int observed = 1;", "", includeDataSource: false);
            environmentFailureSpec.Name = "T12 Environment Scope";
            environmentFailureSpec.Namespace = "Pixel.Generated.T12EnvironmentScope";
            environmentFailureSpec.DataModels = new()
            {
                ["ProcessDataModel.cs"] = "namespace Pixel.Generated.T12EnvironmentScope; public class ProcessDataModel {}"
            };
            environmentFailureSpec.Fixtures[0].Key = "environment-scope-fixture";
            environmentFailureSpec.Fixtures[0].Tests[0].Key = "environment-scope-case";
            environmentFailureSpec.Fixtures[0].Tests[0].DataSource = "empty";
            environmentFailureSpec.Setup = [new StepSpec
            {
                Key = "environment-setup-failure", Component = typeof(ExecuteInlineScriptActorComponent).FullName!,
                Scripts = new() { ["ScriptFile"] = "throw new System.InvalidOperationException(\"environment setup scope probe\");" }
            }];
            var environmentSpecPath = Path.Combine(root, "environment-scope.json");
            SpecJson.Write(environmentSpecPath, environmentFailureSpec);
            var environmentOutput = Path.Combine(root, "environment-scope-project");
            Run(repo, cli, "export", ["--spec", environmentSpecPath, "--context", context, "--out", environmentOutput]).RequireSuccess();
            var environmentExport = SpecJson.Read<AuthoringReport>(environmentOutput + ".report.json");
            var environmentProject = Path.GetDirectoryName(environmentExport.ProjectFile!)!;
            var environmentRefs = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(environmentProject, "1.0.0.0", "References.ref"));
            var environmentFixtureId = environmentRefs.Fixtures.Single();
            using var environmentFixtureDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(environmentProject, "1.0.0.0", "TestCases", environmentFixtureId, environmentFixtureId + ".fixture")));
            var environmentCaseId = environmentFixtureDoc.RootElement.GetProperty("TestCases")[0].GetString()!;
            var environmentRun = RunLocal("environment-scope-run", environmentProject, runner, root, environmentFixtureId, environmentCaseId);
            var environmentFailure = environmentRun.Report.GetProperty("lifecycleFailures").EnumerateArray()
                .Single(failure => failure.GetProperty("phase").GetString() == "environmentSetup");
            Assert.That(environmentFailure.GetProperty("fixtureId").ValueKind, Is.EqualTo(JsonValueKind.Null),
                "Environment lifecycle records must not inherit the selected fixture.");
            Assert.That(environmentFailure.GetProperty("caseId").ValueKind, Is.EqualTo(JsonValueKind.Null),
                "Environment lifecycle records must not inherit a selected case.");
            using (var environmentNative = JsonDocument.Parse(File.ReadAllText(environmentRun.Report.GetProperty("evidencePaths").GetProperty("runnerResults").GetString()!)))
            {
                var nativeEnvironmentFailure = environmentNative.RootElement.GetProperty("lifecycleFailures").EnumerateArray()
                    .Single(failure => failure.GetProperty("phase").GetString() == "environmentSetup");
                Assert.That(nativeEnvironmentFailure.GetProperty("fixtureId").ValueKind, Is.EqualTo(JsonValueKind.Null));
                Assert.That(nativeEnvironmentFailure.GetProperty("caseId").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }

            var fixtureSetupSpec = Request("int observed = 1;", "", includeDataSource: false);
            fixtureSetupSpec.Name = "T12 Fixture Failure Scope";
            fixtureSetupSpec.Fixtures[0].Key = "fixture-failure-scope";
            fixtureSetupSpec.Fixtures[0].Tests[0].Key = "fixture-failure-case";
            fixtureSetupSpec.Fixtures[0].Tests[0].DataSource = "empty";
            fixtureSetupSpec.Fixtures[0].OneTimeSetup = [new StepSpec
            {
                Key = "fixture-setup-failure", ScenarioStepKey = "fixture-setup-boundary",
                Component = typeof(ExecuteInlineScriptActorComponent).FullName!,
                Scripts = new() { ["ScriptFile"] = "throw new System.InvalidOperationException(\"fixture setup scope probe\");" }
            }];
            var fixtureSetupSpecPath = Path.Combine(root, "fixture-setup-scope.json");
            SpecJson.Write(fixtureSetupSpecPath, fixtureSetupSpec);
            var fixtureSetupArgs = new[] { "--project", directProject, "--version", "1.0.0.0", "--spec", fixtureSetupSpecPath, "--context", context };
            var fixtureSetupPlanPath = Path.Combine(root, "fixture-setup-scope-plan.json");
            Run(repo, cli, "project-plan", fixtureSetupArgs.Concat(["--out", fixtureSetupPlanPath]).ToArray()).RequireSuccess();
            Run(repo, cli, "project-apply", fixtureSetupArgs.Concat(["--plan", fixtureSetupPlanPath, "--out", Path.Combine(root, "fixture-setup-scope-applied.json")]).ToArray()).RequireSuccess();
            var fixtureSetupFixtureId = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(directVersion, "References.ref"))
                .Fixtures.Single(id => id != directFixtureId && id != setupFixtureId && id != handledFixtureId);
            using var fixtureSetupDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(directVersion, "TestCases", fixtureSetupFixtureId, fixtureSetupFixtureId + ".fixture")));
            var fixtureSetupCaseId = fixtureSetupDoc.RootElement.GetProperty("TestCases")[0].GetString()!;
            var fixtureSetupRun = RunLocal("fixture-setup-scope-run", directProject, runner, root, fixtureSetupFixtureId, fixtureSetupCaseId);
            Assert.That(fixtureSetupRun.ExitCode, Is.EqualTo(1), fixtureSetupRun.Output);
            Assert.That(fixtureSetupRun.Report.GetProperty("outcome").GetString(), Is.EqualTo("setupFailure"));
            var fixtureSetupFailure = fixtureSetupRun.Report.GetProperty("lifecycleFailures").EnumerateArray()
                .Single(failure => failure.GetProperty("phase").GetString() == "fixtureSetup");
            Assert.That(fixtureSetupFailure.GetProperty("fixtureId").GetString(), Is.EqualTo(fixtureSetupFixtureId));
            Assert.That(fixtureSetupFailure.GetProperty("caseId").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(fixtureSetupFailure.GetProperty("message").GetString(), Does.Contain("fixture setup scope probe"));
            using (var fixtureSetupNative = JsonDocument.Parse(File.ReadAllText(fixtureSetupRun.Report.GetProperty("evidencePaths").GetProperty("runnerResults").GetString()!)))
            {
                var nativeFixtureFailure = fixtureSetupNative.RootElement.GetProperty("lifecycleFailures").EnumerateArray()
                    .Single(failure => failure.GetProperty("phase").GetString() == "fixtureSetup");
                Assert.That(nativeFixtureFailure.GetProperty("fixtureId").GetString(), Is.EqualTo(fixtureSetupFixtureId));
                Assert.That(nativeFixtureFailure.GetProperty("caseId").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }

            var directUpdateSpecPath = Path.Combine(root, "direct-update.json");
            var directUpdateSpec = SpecJson.Read<AutomationSpec>(directExportSpecPath);
            directUpdateSpec.ScenarioChecks = [new ScenarioCheck { Key = "direct-check", Observable = "observed", Comparison = "notEquals", Expected = JsonDocument.Parse("2").RootElement.Clone() }];
            directUpdateSpec.DataModels.Clear();
            directUpdateSpec.Fixtures[0].OneTimeTeardown.Clear();
            SpecJson.Write(directUpdateSpecPath, directUpdateSpec);
            var directUpdateArgs = new[] { "--project", directProject, "--version", "1.0.0.0", "--spec", directUpdateSpecPath, "--context", context, "--fixture", directFixtureId, "--test", directCaseId };
            var directUpdatePlan = Path.Combine(root, "direct-update-plan.json");
            Run(repo, cli, "project-update-plan", directUpdateArgs.Concat(["--out", directUpdatePlan]).ToArray()).RequireSuccess();
            var directPlan = SpecJson.Read<ProjectAppendPlan>(directUpdatePlan);
            Assert.That(directPlan.ScenarioReviewRequired, Is.True);
            var directScenarioEdits = directPlan.ScenarioEdits ?? throw new AssertionException("Expected check edits from the direct-export baseline.");
            Assert.That(directScenarioEdits.Select(edit => edit.Field).OrderBy(field => field), Is.EqualTo(new[] { "comparison", "expected" }));
            var expectedEdit = directScenarioEdits.Single(edit => edit.Field == "expected");
            var comparisonEdit = directScenarioEdits.Single(edit => edit.Field == "comparison");
            Assert.That(expectedEdit.CurrentValue.ToString(), Is.EqualTo("1"));
            Assert.That(expectedEdit.ProposedValue.ToString(), Is.EqualTo("2"));
            Assert.That(comparisonEdit.CurrentValue.GetString(), Is.EqualTo("equals"));
            Assert.That(comparisonEdit.ProposedValue.GetString(), Is.EqualTo("notEquals"));
            Run(repo, cli, "project-update-apply", directUpdateArgs.Concat(["--plan", directUpdatePlan, "--out", Path.Combine(root, "direct-update-applied.json")]).ToArray()).RequireSuccess();
            var directReplayPath = Path.Combine(root, "direct-update-replay.json");
            var hashesBeforeReplay = ProjectHashes(directProject);
            Run(repo, cli, "project-update-apply", directUpdateArgs.Concat(["--plan", directUpdatePlan, "--out", directReplayPath]).ToArray()).RequireSuccess();
            Assert.That(SpecJson.Read<ProjectAppendPlan>(directReplayPath).Changes, Is.Empty,
                "Replaying an identical approved scenario update must be a zero-write operation.");
            Assert.That(ProjectHashes(directProject), Is.EqualTo(hashesBeforeReplay),
                "Replaying an already-applied plan must preserve all native project file hashes.");
            var directHashesBeforeTamper = ProjectHashes(directProject);
            foreach (var (tampered, index) in new[]
            {
                directPlan with { ScenarioEdits = [] },
                directPlan with { ScenarioReviewRequired = false }
            }.Select((plan, index) => (plan, index)))
            {
                var tamperedPath = Path.Combine(root, $"direct-tampered-{index}.json");
                SpecJson.Write(tamperedPath, tampered);
                var rejected = Run(repo, cli, "project-update-apply", directUpdateArgs.Concat(["--plan", tamperedPath, "--out", Path.Combine(root, $"direct-tampered-report-{index}.json")]).ToArray());
                Assert.That(rejected.ExitCode, Is.EqualTo(2), rejected.Output);
                Assert.That(rejected.Output, Does.Contain("PROJECT_PLAN_MISMATCH"));
                Assert.That(ProjectHashes(directProject), Is.EqualTo(directHashesBeforeTamper));
            }
            var directSecondUpdate = SpecJson.Read<AutomationSpec>(directUpdateSpecPath);
            directSecondUpdate.Fixtures[0].Tests[0].Steps.Clear();
            directSecondUpdate.Fixtures[0].OneTimeTeardown.Clear();
            directSecondUpdate.DataSources.Clear();
            directSecondUpdate.DataModels.Clear();
            directSecondUpdate.Fixtures[0].Tests[0].DataSource = "";
            SpecJson.Write(directUpdateSpecPath, directSecondUpdate);
            directUpdateArgs = ["--project", directProject, "--version", "1.0.0.0", "--spec", directUpdateSpecPath, "--context", context, "--fixture", directFixtureId, "--test", directCaseId];
            directUpdatePlan = Path.Combine(root, "direct-update-remove-step-plan.json");
            Run(repo, cli, "project-update-plan", directUpdateArgs.Concat(["--out", directUpdatePlan]).ToArray()).RequireSuccess();
            Run(repo, cli, "project-update-apply", directUpdateArgs.Concat(["--plan", directUpdatePlan, "--out", Path.Combine(root, "direct-update-remove-step-applied.json")]).ToArray()).RequireSuccess();
            var directUpdatedProvenance = SpecJson.Read<Dictionary<string, StepOrigin>>(directProvenancePath);
            Assert.That(directUpdatedProvenance.ContainsKey(directOldKey), Is.False, "Replacing an exported case must remove the old provenance key.");
            Assert.That(directUpdatedProvenance.Keys.Any(key => key.StartsWith(directCaseId + "/", StringComparison.Ordinal)), Is.False,
                "Removing all provenance-bearing steps must clear mappings for that case.");

            var scaffoldSpecPath = Path.Combine(root, "scaffold.json");
            SpecJson.Write(scaffoldSpecPath, new AutomationSpec
            {
                Name = "T12 Repair Proof", Namespace = "Pixel.Generated.T12Repair",
                DataModels = new()
                {
                    ["ProcessDataModel.cs"] = "namespace Pixel.Generated.T12Repair; public class ProcessDataModel {}",
                    ["Row.cs"] = "namespace Pixel.Generated.T12Repair; public class Row { public int Amount { get; set; } }"
                }
            });
            var projectOutput = Path.Combine(root, "project-output");
            Run(repo, cli, "scaffold", ["--spec", scaffoldSpecPath, "--context", context, "--out", projectOutput]).RequireSuccess();
            var projectReport = SpecJson.Read<AuthoringReport>(projectOutput + ".report.json");
            var project = Path.GetDirectoryName(projectReport.ProjectFile!)!;
            var version = "1.0.0.0";

            var appendSpecPath = Path.Combine(root, "append.json");
            var initialSpec = Request("int observed = Amount + 1;", "if (observed != 1) throw new System.Exception(\"Assertion failed: amount is incorrect\");", includeFixtureLifecycle: true, includeSecondCase: true);
            initialSpec.ScenarioChecks = [new ScenarioCheck { Key = "amount-is-one", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            SpecJson.Write(appendSpecPath, initialSpec);
            var appendPlanPath = Path.Combine(root, "append-plan.json");
            var appendArgs = new[] { "--project", project, "--version", version, "--spec", appendSpecPath, "--context", context };
            Run(repo, cli, "project-plan", appendArgs.Concat(["--out", appendPlanPath]).ToArray()).RequireSuccess();
            Run(repo, cli, "project-apply", appendArgs.Concat(["--plan", appendPlanPath, "--out", Path.Combine(root, "append-applied.json")]).ToArray()).RequireSuccess();
            var references = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(project, version, "References.ref"));
            var fixtureId = references.Fixtures.Single();
            using var fixtureDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, version, "TestCases", fixtureId, fixtureId + ".fixture")));
            var caseId = fixtureDocument.RootElement.GetProperty("TestCases")[0].GetString()!;

            var versionProvenance = SpecJson.Read<Dictionary<string, StepOrigin>>(Path.Combine(project, version, "Temp", "provenance.json"));
            var assertionIdentity = ResolveAssertionIdentity(project, version, fixtureId, caseId);
            var nativeComponentId = assertionIdentity.ComponentId;
            var originalAssertionScriptHash = Hash(assertionIdentity.ScriptPath);
            var originalAssertionScriptBytes = assertionIdentity.ScriptBytes;
            var brokenRun = RunLocal("broken-run", project, runner, root, fixtureId, caseId);
            AssertAssertionIdentity(project, version, fixtureId, caseId, assertionIdentity, "after broken run");
            Assert.That(brokenRun.ExitCode, Is.EqualTo(1), brokenRun.Output);
            Assert.That(brokenRun.Report.GetProperty("outcome").GetString(), Is.EqualTo("assertionFailure"));
            Assert.That(brokenRun.Report.GetProperty("diagnostics").ToString(), Does.Contain("Assertion failed: amount is incorrect"));
            var mappings = brokenRun.Report.GetProperty("scenarioMappings").EnumerateArray().ToArray();
            var mapping = mappings.Single(item => item.TryGetProperty("scenarioStepKey", out var key) && key.GetString() == "verify-amount");
            Assert.That(mapping.GetProperty("scenarioStepKey").GetString(), Is.EqualTo("verify-amount"));
            Assert.That(mapping.GetProperty("scenarioCheckKeys")[0].GetString(), Is.EqualTo("amount-is-one"));
            Assert.That(mapping.GetProperty("status").GetString(), Is.EqualTo("matched"));
            Assert.That(mapping.GetProperty("nativeComponentId").GetString(), Is.EqualTo(nativeComponentId));
            var brokenNativeResult = brokenRun.Report.GetProperty("evidencePaths").GetProperty("runnerResults").GetString()!;
            Assert.That(File.Exists(brokenNativeResult), Is.True, $"Native result evidence should exist at {brokenNativeResult}");

            var ambiguousProvenance = new Dictionary<string, StepOrigin>(versionProvenance, StringComparer.Ordinal)
            {
                [$"{caseId}/ambiguous-evidence"] = versionProvenance.Values.Single(origin => origin.ComponentId == nativeComponentId) with
                {
                    ScenarioStepKey = "ambiguous-evidence"
                }
            };
            SpecJson.Write(Path.Combine(project, version, "Temp", "provenance.json"), ambiguousProvenance);
            var ambiguousRun = RunLocal("ambiguous-evidence-run", project, runner, root, fixtureId, caseId);
            Assert.That(ambiguousRun.ExitCode, Is.EqualTo(1), ambiguousRun.Output);
            var ambiguousMappings = ambiguousRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Where(item => item.GetProperty("nativeComponentId").GetString() == nativeComponentId).ToArray();
            Assert.That(ambiguousMappings, Has.Length.EqualTo(1));
            Assert.That(ambiguousMappings[0].GetProperty("status").GetString(), Is.EqualTo("unresolved"));
            Assert.That(ambiguousMappings[0].GetProperty("fixtureId").GetString(), Is.EqualTo(fixtureId));
            Assert.That(ambiguousMappings[0].GetProperty("caseId").GetString(), Is.EqualTo(caseId));
            SpecJson.Write(Path.Combine(project, version, "Temp", "provenance.json"), versionProvenance);

            var repairedSpecPath = Path.Combine(root, "repair.json");
            SpecJson.Write(repairedSpecPath, Request("int observed = Amount;", "if (observed != 1) throw new System.Exception(\"Assertion failed: amount is incorrect\");", includeDataSource: false));
            var updateArgs = new[] { "--project", project, "--version", version, "--spec", repairedSpecPath, "--context", context, "--fixture", fixtureId, "--test", caseId };
            var updatePlanPath = Path.Combine(root, "repair-plan.json");
            Run(repo, cli, "project-update-plan", updateArgs.Concat(["--out", updatePlanPath]).ToArray()).RequireSuccess();
            var updatePlan = SpecJson.Read<ProjectAppendPlan>(updatePlanPath);
            Assert.That(updatePlan.ScenarioReviewRequired, Is.False,
                "An unchanged opaque assertion must not require scenario review for an implementation-only repair.");
            Assert.That(updatePlan.Changes.Select(change => change.Path), Has.Some.Contains($"{fixtureId}/{caseId}/{caseId}.proc"));
            foreach (var change in updatePlan.Changes)
            {
                var relative = change.Path.Replace('\\', '/');
                Assert.That(relative.StartsWith($"{version}/TestCases/{fixtureId}/{caseId}/", StringComparison.Ordinal) ||
                            relative.StartsWith($"{version}/Scripts/", StringComparison.Ordinal) ||
                            relative == $"{version}/Temp/.pixel-authoring-cases.json" || relative == $"{version}/References.ref" ||
                            relative == $"{version}/Temp/provenance.json", Is.True,
                    $"Repair plan escaped the selected case implementation: {change.Path}");
            }
            Run(repo, cli, "project-update-apply", updateArgs.Concat(["--plan", updatePlanPath, "--out", Path.Combine(root, "repair-applied.json")]).ToArray()).RequireSuccess();
            AssertAssertionIdentity(project, version, fixtureId, caseId, assertionIdentity, "after implementation repair");
            var repairedProvenance = SpecJson.Read<Dictionary<string, StepOrigin>>(Path.Combine(project, version, "Temp", "provenance.json"));
            Assert.That(repairedProvenance.Keys, Does.Contain($"{caseId}/assertion"), "Implementation-only repair must preserve the assertion mapping.");
            Assert.That(repairedProvenance.Values.Single(origin => origin.ScenarioStepKey == "verify-amount").ComponentId, Is.EqualTo(nativeComponentId));

            var repairedRun = RunLocal("repaired-run", project, runner, root, fixtureId, caseId);
            AssertAssertionIdentity(project, version, fixtureId, caseId, assertionIdentity, "after clean replay");
            Assert.That(repairedRun.ExitCode, Is.Zero, repairedRun.Output);
            Assert.That(repairedRun.Report.GetProperty("outcome").GetString(), Is.EqualTo("passed"));
            Assert.That(repairedRun.Report.GetProperty("rows").GetArrayLength(), Is.EqualTo(1));
            Assert.That(Hash(ResolveAssertionIdentity(project, version, fixtureId, caseId).ScriptPath), Is.EqualTo(originalAssertionScriptHash), "Implementation-only repair must leave the assertion script bytes unchanged.");

            using var updatedFixtureDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, version, "TestCases", fixtureId, fixtureId + ".fixture")));
            var secondCaseId = updatedFixtureDocument.RootElement.GetProperty("TestCases")[1].GetString()!;
            var fixtureRun = RunLocal("fixture-second-case-run", project, runner, root, fixtureId, null);
            Assert.That(fixtureRun.ExitCode, Is.EqualTo(1), fixtureRun.Output);
            var fixtureRows = fixtureRun.Report.GetProperty("rows").EnumerateArray().ToArray();
            Assert.That(fixtureRows, Has.Length.EqualTo(2));
            Assert.That(fixtureRows.Count(row => row.GetProperty("outcome").GetString() == "passed"), Is.EqualTo(1));
            Assert.That(fixtureRows.Count(row => row.GetProperty("outcome").GetString() == "failed"), Is.EqualTo(1));
            var secondCaseMapping = fixtureRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Single(item => item.TryGetProperty("caseId", out var id) && id.GetString() == secondCaseId);
            Assert.That(secondCaseMapping.GetProperty("fixtureId").GetString(), Is.EqualTo(fixtureId));
            Assert.That(secondCaseMapping.GetProperty("lifecyclePhase").GetString(), Is.EqualTo("testExecution"));
            Assert.That(secondCaseMapping.GetProperty("nativeComponentId").GetString(),
                Is.EqualTo(SpecJson.Read<Dictionary<string, StepOrigin>>(Path.Combine(project, version, "Temp", "provenance.json"))
                    .Values.Single(origin => origin.ScenarioStepKey == "second-case-failure").ComponentId));
            Assert.That(fixtureRun.Report.GetProperty("diagnostics").ToString(), Does.Contain("second case component failure"));

            var scenarioEditSpecPath = Path.Combine(root, "scenario-edit.json");
            var scenarioEdit = Request("int observed = Amount;", "if (observed != 1) throw new System.Exception(\"Assertion failed: amount is incorrect\");", includeDataSource: false);
            scenarioEdit.ScenarioChecks = [new ScenarioCheck { Key = "amount-is-one", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("2").RootElement.Clone() }];
            SpecJson.Write(scenarioEditSpecPath, scenarioEdit);
            var scenarioEditPlanPath = Path.Combine(root, "scenario-edit-plan.json");
            var scenarioEditArgs = new[] { "--project", project, "--version", version, "--spec", scenarioEditSpecPath, "--context", context, "--fixture", fixtureId, "--test", caseId };
            Run(repo, cli, "project-update-plan", scenarioEditArgs.Concat(["--out", scenarioEditPlanPath]).ToArray()).RequireSuccess();
            var scenarioEditPlan = SpecJson.Read<ProjectAppendPlan>(scenarioEditPlanPath);
            Assert.That(scenarioEditPlan.ScenarioEdits, Has.Count.EqualTo(1));
            Assert.That(scenarioEditPlan.ScenarioReviewRequired, Is.True, "The actual structured change is derived, and the opaque assertion remains reviewable.");
            Assert.That(scenarioEditPlan.ScenarioEdits![0].ScenarioCheckKey, Is.EqualTo("amount-is-one"));
            Assert.That(scenarioEditPlan.ScenarioEdits[0].Field, Is.EqualTo("expected"));
            Assert.That(scenarioEditPlan.ScenarioEdits[0].CurrentValue.GetInt32(), Is.EqualTo(1));
            Assert.That(scenarioEditPlan.ScenarioEdits[0].ProposedValue.GetInt32(), Is.EqualTo(2));

            var comparisonSpec = Request("int observed = Amount;", "if (observed != 1) throw new System.Exception(\"Assertion failed: amount is incorrect\");", includeDataSource: false);
            comparisonSpec.ScenarioChecks = [new ScenarioCheck { Key = "amount-is-one", Observable = "observed", Comparison = "notEquals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            var comparisonSpecPath = Path.Combine(root, "comparison-edit.json");
            SpecJson.Write(comparisonSpecPath, comparisonSpec);
            var comparisonArgs = new[] { "--project", project, "--version", version, "--spec", comparisonSpecPath, "--context", context, "--fixture", fixtureId, "--test", caseId };
            var comparisonPlanPath = Path.Combine(root, "comparison-edit-plan.json");
            Run(repo, cli, "project-update-plan", comparisonArgs.Concat(["--out", comparisonPlanPath]).ToArray()).RequireSuccess();
            var comparisonPlan = SpecJson.Read<ProjectAppendPlan>(comparisonPlanPath);
            Assert.That(comparisonPlan.ScenarioEdits, Has.Count.EqualTo(1));
            Assert.That(comparisonPlan.ScenarioEdits![0].Field, Is.EqualTo("comparison"));
            Assert.That(comparisonPlan.ScenarioEdits[0].CurrentValue.GetString(), Is.EqualTo("equals"));
            Assert.That(comparisonPlan.ScenarioEdits[0].ProposedValue.GetString(), Is.EqualTo("notEquals"));

            var opaqueChangeSpec = Request("int observed = Amount;", "if (observed < 1) throw new System.Exception(\"Assertion semantics changed\");", includeDataSource: false);
            opaqueChangeSpec.ScenarioChecks = [new ScenarioCheck { Key = "amount-is-one", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            var opaqueChangePath = Path.Combine(root, "opaque-change.json");
            SpecJson.Write(opaqueChangePath, opaqueChangeSpec);
            var opaqueChangeArgs = new[] { "--project", project, "--version", version, "--spec", opaqueChangePath, "--context", context, "--fixture", fixtureId, "--test", caseId };
            var opaqueChangePlanPath = Path.Combine(root, "opaque-change-plan.json");
            Run(repo, cli, "project-update-plan", opaqueChangeArgs.Concat(["--out", opaqueChangePlanPath]).ToArray()).RequireSuccess();
            var opaqueChangePlan = SpecJson.Read<ProjectAppendPlan>(opaqueChangePlanPath);
            Assert.That(opaqueChangePlan.ScenarioReviewRequired, Is.True, "An opaque assertion script change must be surfaced for QA review.");
            Assert.That(opaqueChangePlan.ScenarioEdits, Is.Empty, "The library must not claim to understand opaque assertion semantics.");

            var droppedChecksSpec = Request("int observed = Amount;", "if (observed != 1) throw new System.Exception(\"Assertion failed: amount is incorrect\");", includeDataSource: false);
            droppedChecksSpec.ScenarioChecks = [];
            var droppedChecksPath = Path.Combine(root, "dropped-checks.json");
            SpecJson.Write(droppedChecksPath, droppedChecksSpec);
            string[] droppedArgs = ["--project", project, "--version", version, "--spec", droppedChecksPath, "--context", context, "--fixture", fixtureId, "--test", caseId];
            var droppedPlanPath = Path.Combine(root, "dropped-checks-plan.json");
            Run(repo, cli, "project-update-plan", droppedArgs.Concat(["--out", droppedPlanPath]).ToArray()).RequireSuccess();
            Assert.That(SpecJson.Read<ProjectAppendPlan>(droppedPlanPath).ScenarioReviewRequired, Is.True,
                "Dropping prior check keys must remain review-required while assertion scripts are opaque.");

            var droppedAssociationSpec = Request("int observed = Amount;", "if (observed != 1) throw new System.Exception(\"Assertion failed: amount is incorrect\");", includeDataSource: false);
            droppedAssociationSpec.ScenarioChecks = [new ScenarioCheck { Key = "amount-is-one", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            droppedAssociationSpec.Fixtures[0].Tests[0].Steps.Single(step => step.Key == "assertion").ScenarioCheckKeys = [];
            var droppedAssociationPath = Path.Combine(root, "dropped-check-association.json");
            SpecJson.Write(droppedAssociationPath, droppedAssociationSpec);
            var droppedAssociationArgs = new[] { "--project", project, "--version", version, "--spec", droppedAssociationPath, "--context", context, "--fixture", fixtureId, "--test", caseId };
            var droppedAssociationPlanPath = Path.Combine(root, "dropped-check-association-plan.json");
            Run(repo, cli, "project-update-plan", droppedAssociationArgs.Concat(["--out", droppedAssociationPlanPath]).ToArray()).RequireSuccess();
            Assert.That(SpecJson.Read<ProjectAppendPlan>(droppedAssociationPlanPath).ScenarioReviewRequired, Is.True,
                "Removing an opaque script's prior check association must require review.");

            var noOpDeclaration = Request("int observed = Amount;", "if (observed != 1) throw new System.Exception(\"Assertion failed: amount is incorrect\");", includeDataSource: false);
            noOpDeclaration.ScenarioChecks = [new ScenarioCheck { Key = "amount-is-one", Observable = "observed", Comparison = "equals", Expected = JsonDocument.Parse("1").RootElement.Clone() }];
            noOpDeclaration.ScenarioEdits = [new ScenarioEditSpec("amount-is-one", "expected", JsonDocument.Parse("1").RootElement.Clone(), JsonDocument.Parse("1").RootElement.Clone(), "no-op declaration")];
            var noOpPath = Path.Combine(root, "noop-declaration.json");
            SpecJson.Write(noOpPath, noOpDeclaration);
            string[] noOpArgs = ["--project", project, "--version", version, "--spec", noOpPath, "--context", context, "--fixture", fixtureId, "--test", caseId, "--out", Path.Combine(root, "noop-plan.json")];
            var noOpResult = Run(repo, cli, "project-update-plan", noOpArgs);
            Assert.That(noOpResult.ExitCode, Is.EqualTo(2), noOpResult.Output);
            Assert.That(noOpResult.Output, Does.Contain("SCENARIO_EDIT_MISMATCH"));

            var protectedFile = Path.Combine(project, version, "TestCases", fixtureId, caseId, caseId + ".proc");
            var beforeRejectedApply = Hash(protectedFile);
            var tamperedPlans = new[]
            {
                scenarioEditPlan with { ScenarioEdits = [] },
                scenarioEditPlan with { ScenarioReviewRequired = false }
            };
            foreach (var (tamperedPlan, index) in tamperedPlans.Select((plan, index) => (plan, index)))
            {
                var tamperedPlanPath = Path.Combine(root, $"scenario-edit-tampered-plan-{index}.json");
                SpecJson.Write(tamperedPlanPath, tamperedPlan);
                var rejectedEdit = Run(repo, cli, "project-update-apply", scenarioEditArgs.Concat(["--plan", tamperedPlanPath, "--out", Path.Combine(root, $"scenario-edit-rejected-{index}.json")]).ToArray());
                Assert.That(rejectedEdit.ExitCode, Is.EqualTo(2), rejectedEdit.Output);
                Assert.That(rejectedEdit.Output, Does.Contain("PROJECT_PLAN_MISMATCH"));
                Assert.That(Hash(protectedFile), Is.EqualTo(beforeRejectedApply), "Tampering with scenario edits or the review flag must not write the project.");
            }

            SpecJson.Write(repairedSpecPath, Request("int observed = Amount + 2;", "if (observed != 1) throw new System.Exception(\"Assertion failed: amount is incorrect\");", includeDataSource: false));
            var wrongPlanPath = Path.Combine(root, "wrong-outcome-plan.json");
            Run(repo, cli, "project-update-plan", updateArgs.Concat(["--out", wrongPlanPath]).ToArray()).RequireSuccess();
            Run(repo, cli, "project-update-apply", updateArgs.Concat(["--plan", wrongPlanPath, "--out", Path.Combine(root, "wrong-outcome-applied.json")]).ToArray()).RequireSuccess();
            AssertAssertionIdentity(project, version, fixtureId, caseId, assertionIdentity, "after wrong-outcome implementation update");
            var wrongRun = RunLocal("wrong-outcome-run", project, runner, root, fixtureId, caseId);
            AssertAssertionIdentity(project, version, fixtureId, caseId, assertionIdentity, "after wrong observed value run");
            Assert.That(wrongRun.ExitCode, Is.EqualTo(1), wrongRun.Output);
            Assert.That(wrongRun.Report.GetProperty("outcome").GetString(), Is.EqualTo("assertionFailure"));
            Assert.That(wrongRun.Report.GetProperty("diagnostics").ToString(), Does.Contain("Assertion failed: amount is incorrect"));
            var wrongNativeResult = wrongRun.Report.GetProperty("evidencePaths").GetProperty("runnerResults").GetString()!;
            var teardownMarker = Path.Combine(Path.GetDirectoryName(wrongNativeResult)!, "..", "T12-teardown-marker.txt");
            Assert.That(File.Exists(teardownMarker), Is.True, $"Fixture teardown marker should be present at {teardownMarker}");
            var wrongRunMapping = wrongRun.Report.GetProperty("scenarioMappings").EnumerateArray()
                .Single(item => item.TryGetProperty("scenarioStepKey", out var key) && key.GetString() == "verify-amount");
            Assert.That(wrongRunMapping.GetProperty("nativeComponentId").GetString(), Is.EqualTo(nativeComponentId));
            Assert.That(wrongRunMapping.GetProperty("scenarioCheckKeys")[0].GetString(), Is.EqualTo("amount-is-one"));
            Assert.That(wrongRun.Report.GetProperty("fixtureTeardownObserved").GetBoolean(), Is.True);
            Assert.That(Hash(sourceRunnerSettings), Is.EqualTo(sourceRunnerSettingsHash), "Fatal logging must be configured on the scratch runner copy only.");
            TestContext.Progress.WriteLine($"T12 scratch={root}; project={project}; version={version}; fixture={fixtureId}; case={caseId}");
            TestContext.Progress.WriteLine($"direct export exit={directRun.ExitCode}; report={directRun.ReportPath}; mapping={directRun.Report.GetProperty("scenarioMappings")}; native version provenance={directProvenancePath}; removed all case mappings including {directOldKey}");
            TestContext.Progress.WriteLine($"broken exit={brokenRun.ExitCode}; report={brokenRun.ReportPath}; outcome={brokenRun.Report.GetProperty("outcome").GetString()}; diagnostics={brokenRun.Report.GetProperty("diagnostics")}; mapping={mapping}");
            TestContext.Progress.WriteLine($"ambiguous evidence exit={ambiguousRun.ExitCode}; report={ambiguousRun.ReportPath}; mappings={JsonSerializer.Serialize(ambiguousMappings)}");
            TestContext.Progress.WriteLine($"Fatal component evidence exit={componentRun.ExitCode}; report={componentRun.ReportPath}; outcome={componentRun.Report.GetProperty("outcome").GetString()}; mapping={matchedMapping}; unrelatedDiagnosticGuid={unrelatedId}");
            TestContext.Progress.WriteLine($"repaired exit={repairedRun.ExitCode}; report={repairedRun.ReportPath}; outcome={repairedRun.Report.GetProperty("outcome").GetString()}; rows={repairedRun.Report.GetProperty("rows").GetArrayLength()}");
            TestContext.Progress.WriteLine($"fixture case-two exit={fixtureRun.ExitCode}; report={fixtureRun.ReportPath}; outcome={fixtureRun.Report.GetProperty("outcome").GetString()}; rows={JsonSerializer.Serialize(fixtureRows)}; mapping={secondCaseMapping}");
            TestContext.Progress.WriteLine($"wrong outcome exit={wrongRun.ExitCode}; report={wrongRun.ReportPath}; outcome={wrongRun.Report.GetProperty("outcome").GetString()}; teardown={wrongRun.Report.GetProperty("fixtureTeardownObserved").GetBoolean()}; diagnostics={wrongRun.Report.GetProperty("diagnostics")}");
            TestContext.Progress.WriteLine($"explicit scenario edit: {JsonSerializer.Serialize(scenarioEditPlan.ScenarioEdits)}");
            TestContext.Progress.WriteLine($"setup failure exit={setupRun.ExitCode}; outcome={setupRun.Report.GetProperty("outcome").GetString()}; mapping={setupMapping}; native={setupNativePath}; lifecycle={setupNative.RootElement.GetProperty("lifecycleFailures")}");
            TestContext.Progress.WriteLine($"handled TryCatch CLI exit={handledRun.ExitCode}; outcome={handledRun.Report.GetProperty("outcome").GetString()}; rows={handledRun.Report.GetProperty("rows")}; native lifecycleFailures=0");
            TestContext.Progress.WriteLine($"environment scope exit={environmentRun.ExitCode}; report failure={environmentFailure}; native failure has null fixtureId and caseId");
            TestContext.Progress.WriteLine($"fixture setup scope exit={fixtureSetupRun.ExitCode}; outcome={fixtureSetupRun.Report.GetProperty("outcome").GetString()}; failure={fixtureSetupFailure}");
            TestContext.Progress.WriteLine($"direct export structured update edits={JsonSerializer.Serialize(directPlan.ScenarioEdits)}; replay changes={SpecJson.Read<ProjectAppendPlan>(directReplayPath).Changes.Count}; tampered approval variants rejected=2 with unchanged project hashes");
            TestContext.Progress.WriteLine($"scenario comparison edit={JsonSerializer.Serialize(comparisonPlan.ScenarioEdits)}; dropped-check review={SpecJson.Read<ProjectAppendPlan>(droppedPlanPath).ScenarioReviewRequired}; no-op declaration exit={noOpResult.ExitCode} code=SCENARIO_EDIT_MISMATCH; tampered approval writes=none");
            TestContext.Progress.WriteLine($"assertion identity preserved: key=assertion component={nativeComponentId} sha256={originalAssertionScriptHash}; marker={teardownMarker}");
            TestContext.Progress.WriteLine($"broken native result={brokenNativeResult}");
        }
        finally
        {
            var fullRoot = Path.GetFullPath(root);
            var buildRoot = Path.GetFullPath(Path.Combine(repo, ".builds")) + Path.DirectorySeparatorChar;
            if (!fullRoot.StartsWith(buildRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Refusing to delete T12 scratch outside .builds: '{fullRoot}'.");
            if (Directory.Exists(fullRoot)) Directory.Delete(fullRoot, recursive: true);
            if (ownsParent && Directory.Exists(verificationParent) && !Directory.EnumerateFileSystemEntries(verificationParent).Any())
                Directory.Delete(verificationParent);
        }

    }

    private static AutomationSpec Request(string implementationScript, string assertionScript, bool includeFixtureLifecycle = false, bool includeDataSource = true, string assertionStepKey = "assertion", bool includeSecondCase = false)
    {
        var test = new TestSpec
        {
            Key = "case-one", Name = "Check amount", DataSource = includeDataSource ? "rows" : "",
            Steps = [
                new StepSpec { Key = "implementation", Component = typeof(ExecuteInlineScriptActorComponent).FullName!, Scripts = new() { ["ScriptFile"] = implementationScript } },
                new StepSpec { Key = assertionStepKey, ScenarioStepKey = "verify-amount", ScenarioCheckKeys = ["amount-is-one"], Component = typeof(ExecuteInlineScriptActorComponent).FullName!, Scripts = new() { ["ScriptFile"] = assertionScript } }
            ]
        };
        var fixture = new FixtureSpec
        {
            Key = "edit-fixture", Name = "Edit Fixture", Tests = includeSecondCase ? [test, new TestSpec
            {
                Key = "case-two", Name = "Second case component failure", DataSource = includeDataSource ? "rows" : "",
                Steps = [new StepSpec { Key = "second-case-failure", ScenarioStepKey = "second-case-failure", Component = typeof(ExecuteInlineScriptActorComponent).FullName!, Scripts = new() { ["ScriptFile"] = "throw new System.InvalidOperationException(\"second case component failure\");" } }]
            }] : [test]
        };
        if (includeFixtureLifecycle)
            fixture.OneTimeTeardown = [new StepSpec { Key = "teardown-marker", Component = typeof(ExecuteInlineScriptActorComponent).FullName!, Scripts = new() { ["ScriptFile"] = "System.IO.File.WriteAllText(\"T12-teardown-marker.txt\", \"closed\");" } }];
        return new AutomationSpec
        {
            DataSources = includeDataSource ? [new DataSourceSpec { Key = "rows", Name = "Rows", RowType = "Pixel.Generated.T12Repair.Row", Code = "System.Collections.Generic.IEnumerable<Row> GetDataRows() { yield return new Row { Amount = 1 }; }" }] : [],
            Fixtures = [fixture]
        };
    }

    private static CommandResult Run(string repo, string cli, string command, string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = repo };
        start.ArgumentList.Add(cli);
        start.ArgumentList.Add(command);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new CommandResult(process.ExitCode, stdout.Result + stderr.Result);
    }

    private static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    private sealed record AssertionIdentity(string PlanKey, string ScenarioStepKey, string ComponentId, string ScriptPath, byte[] ScriptBytes);

    private static AssertionIdentity ResolveAssertionIdentity(string project, string version, string fixtureId, string caseId)
    {
        var provenance = SpecJson.Read<Dictionary<string, StepOrigin>>(Path.Combine(project, version, "Temp", "provenance.json"));
        var origins = provenance.Where(pair => pair.Key.StartsWith(caseId + "/", StringComparison.Ordinal) &&
                pair.Value.ScenarioStepKey == "verify-amount" && pair.Value.ScenarioCheckKeys?.Contains("amount-is-one") == true)
            .ToArray();
        Assert.That(origins, Has.Length.EqualTo(1), "The current native case must identify one assertion step and check.");
        var (key, origin) = origins[0];
        var scriptPath = AssertionScriptPath(project, version, fixtureId, caseId, origin.ComponentId);
        return new AssertionIdentity(key, origin.ScenarioStepKey!, origin.ComponentId, scriptPath, File.ReadAllBytes(scriptPath));
    }

    private static void AssertAssertionIdentity(string project, string version, string fixtureId, string caseId,
        AssertionIdentity expected, string stage)
    {
        var actual = ResolveAssertionIdentity(project, version, fixtureId, caseId);
        Assert.Multiple(() =>
        {
            Assert.That(actual.PlanKey, Is.EqualTo(expected.PlanKey), $"Assertion key changed {stage}.");
            Assert.That(actual.ScenarioStepKey, Is.EqualTo(expected.ScenarioStepKey), $"Scenario assertion key changed {stage}.");
            Assert.That(actual.ComponentId, Is.EqualTo(expected.ComponentId), $"Assertion component ID changed {stage}.");
            Assert.That(actual.ScriptBytes, Is.EqualTo(expected.ScriptBytes), $"Assertion script bytes changed {stage}.");
        });
    }

    private static SortedDictionary<string, string> ProjectHashes(string project)
    {
        var hashes = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(project, "*", SearchOption.AllDirectories))
            hashes.Add(Path.GetRelativePath(project, file).Replace('\\', '/'), Hash(file));
        return hashes;
    }

    private static void AssertUnresolvedMappingForFailure(JsonElement report, string fixtureId, string caseId)
    {
        var failure = report.GetProperty("lifecycleFailures").EnumerateArray().Single(item =>
            item.GetProperty("fixtureId").GetString() == fixtureId &&
            item.GetProperty("caseId").GetString() == caseId);
        var componentId = failure.GetProperty("componentId").GetString();
        Assert.That(componentId, Is.Not.Null.And.Not.Empty, "The structured failure must retain its native component ID.");
        var mapping = report.GetProperty("scenarioMappings").EnumerateArray().Single(item =>
            item.GetProperty("fixtureId").GetString() == fixtureId &&
            item.GetProperty("caseId").GetString() == caseId &&
            item.GetProperty("nativeComponentId").GetString() == componentId);
        Assert.That(mapping.GetProperty("status").GetString(), Is.EqualTo("unresolved"));
        Assert.That(mapping.GetProperty("lifecyclePhase").GetString(),
            Is.EqualTo(failure.GetProperty("phase").GetString()));
    }

    private static string AssertionScriptPath(string project, string version, string fixtureId, string caseId, string componentId)
    {
        var procPath = Path.Combine(project, version, "TestCases", fixtureId, caseId, caseId + ".proc");
        using var document = JsonDocument.Parse(File.ReadAllText(procPath));
        JsonElement? Find(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (element.TryGetProperty("Id", out var id) && id.ValueKind == JsonValueKind.String &&
                    id.GetString()?.Equals(componentId, StringComparison.OrdinalIgnoreCase) == true)
                    return element.Clone();
                foreach (var property in element.EnumerateObject())
                {
                    var found = Find(property.Value);
                    if (found.HasValue) return found;
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray())
                {
                    var found = Find(item);
                    if (found.HasValue) return found;
                }
            return null;
        }
        var component = Find(document.RootElement) ?? throw new AssertionException($"Component {componentId} was not found in {procPath}.");
        if (!component.TryGetProperty("ScriptFile", out var script) || script.ValueKind != JsonValueKind.String)
            throw new AssertionException($"Component {componentId} has no ScriptFile in {procPath}.");
        var path = Path.GetFullPath(Path.Combine(project, version, script.GetString()!.Replace('/', Path.DirectorySeparatorChar)));
        Assert.That(File.Exists(path), Is.True, $"Expected native script file {path}");
        return path;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var directory in Directory.EnumerateDirectories(source))
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }

    private static RunResult RunLocal(string name, string project, string runner, string root, string fixtureId, string? caseId, string version = "1.0.0.0")
    {
        var workspace = Path.Combine(root, name);
        var reportPath = Path.Combine(workspace, "result.json");
        var repo = FindRepoRoot();
        var cli = Path.Combine(repo, "src", "Pixel.Automation.Authoring.Cli", "bin", "Debug", "net10.0-windows", "Pixel.Automation.Authoring.Cli.dll");
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = repo };
        var arguments = new List<string> { cli, "run-local", "--project", project, "--version", version, "--fixture", fixtureId };
        if (!string.IsNullOrWhiteSpace(caseId)) arguments.AddRange(["--case", caseId]);
        arguments.AddRange(["--runner", runner, "--workspace", workspace, "--out", reportPath]);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (!File.Exists(reportPath))
            throw new AssertionException($"run-local did not publish its report (exit {process.ExitCode}): {stdout.Result}{stderr.Result}");
        var report = JsonDocument.Parse(File.ReadAllText(reportPath)).RootElement.Clone();
        var nativeResult = report.GetProperty("evidencePaths").GetProperty("runnerResults").GetString()!;
        var marker = Path.Combine(Path.GetDirectoryName(nativeResult)!, "..", "T12-teardown-marker.txt");
        var enriched = new Dictionary<string, object?>
        {
            ["outcome"] = report.GetProperty("outcome").GetString(),
            ["version"] = report.GetProperty("version").GetString(),
            ["diagnostics"] = report.GetProperty("diagnostics").EnumerateArray().Select(value => value.GetString()).ToArray(),
            ["scenarioMappings"] = report.GetProperty("scenarioMappings").EnumerateArray().Select(value => (object)value.Clone()).ToArray(),
            ["lifecycleFailures"] = report.GetProperty("lifecycleFailures").EnumerateArray().Select(value => (object)value.Clone()).ToArray(),
            ["rows"] = report.GetProperty("rows").EnumerateArray().Select(value => (object)value.Clone()).ToArray(),
            ["fixtureTeardownObserved"] = report.GetProperty("fixtureTeardownObserved").GetBoolean() || File.Exists(marker),
            ["evidencePaths"] = report.GetProperty("evidencePaths").Clone()
        };
        return new(process.ExitCode, stdout.Result + stderr.Result, JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(enriched)), reportPath);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Pixel.Automation.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not find Pixel.Automation.sln.");
    }

    private sealed record RunResult(int ExitCode, string Output, JsonElement Report, string ReportPath)
    {
        public void RequireSuccess() => Assert.That(ExitCode, Is.Zero, Output);
    }
    private sealed record CommandResult(int ExitCode, string Output)
    {
        public void RequireSuccess() => Assert.That(ExitCode, Is.Zero, Output);
    }
}
