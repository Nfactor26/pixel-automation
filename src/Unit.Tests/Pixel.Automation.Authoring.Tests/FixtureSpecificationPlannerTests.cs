using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Web.Playwright.Components;

namespace Pixel.Automation.Authoring.Tests;

[TestFixture]
public sealed class FixtureSpecificationPlannerTests
{
    [Test]
    public void PlansCaseInSavedFixtureDeterministicallyAndRejectsMismatchedKeysAndSources()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m2-d1-case-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Case Plan Project", Namespace = "Pixel.Generated.CasePlan", Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.CasePlan; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var project = Path.GetDirectoryName(scaffold.ProjectFile!)!;
            var fixtureMarkdown = File.ReadAllText(Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-fixture.enriched.md"));
            var fixtureNative = new AutomationSpec
            {
                Name = "Case Plan Project", Namespace = "Pixel.Generated.CasePlan", Version = "1.0.0.0",
                DataSources = [
                    new DataSourceSpec { Key = "stock-rows", Name = "Stock Search Rows", RowType = "Pixel.Generated.CasePlan.ProcessDataModel",
                        Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }" },
                    new DataSourceSpec { Key = "alternate-rows", Name = "Alternate Rows", RowType = "Pixel.Generated.CasePlan.ProcessDataModel",
                        Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }" }
                ],
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [] }]
            };
            var fixturePlanner = new FixtureSpecificationPlanner();
            var fixturePlan = fixturePlanner.Plan(project, "1.0.0.0", fixtureMarkdown, fixtureNative, context);
            fixturePlanner.Apply(project, "1.0.0.0", fixtureMarkdown, fixtureNative, context, fixturePlan);
            var before = Snapshot(project);
            var fixtureId = fixturePlan.FixtureId;
            var inspectedSources = new ProjectInspectionService().Inspect(project, "1.0.0.0").DataSources;
            var defaultSource = inspectedSources.Single(source => source.Name == "Stock Search Rows");
            var alternateSource = inspectedSources.Single(source => source.Name == "Alternate Rows");
            var sourceId = defaultSource.Id;
            var caseMarkdown = File.ReadAllText(Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-case.enriched.md"));
            caseMarkdown = caseMarkdown.Replace("11111111-1111-4111-8111-111111111111", fixtureId, StringComparison.Ordinal)
                .Replace("Stock Search Rows (`22222222-2222-4222-8222-222222222222`)", $"{defaultSource.Name} (`{sourceId}`)", StringComparison.Ordinal);
            var differentlyCasedSourceId = sourceId.ToUpperInvariant();
            caseMarkdown = caseMarkdown.Replace(sourceId, differentlyCasedSourceId, StringComparison.Ordinal);
            var caseInput = new AutomationSpec
            {
                Name = "Case Plan Project", Namespace = "Pixel.Generated.CasePlan", Version = "1.0.0.0",
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec { Key = "verify-stock-search", Name = "", DataSource = sourceId, Steps = [] }] }]
            };
            var planner = new FixtureSpecificationPlanner();
            string? stagedSourceId = null;
            string? stagedDisplayName = null;
            var first = planner.PlanCaseAndObserveStaging(project, "1.0.0.0", fixtureId, caseMarkdown, caseInput, context, stagedProject =>
            {
                var stagedTestFile = Directory.GetFiles(stagedProject, "*.test", SearchOption.AllDirectories).Single();
                using var stagedTest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(stagedTestFile));
                stagedSourceId = stagedTest.RootElement.GetProperty("TestDataId").GetString();
                stagedDisplayName = stagedTest.RootElement.GetProperty("DisplayName").GetString();
            });
            var repeated = new FixtureSpecificationPlanner().PlanCase(project, "1.0.0.0", fixtureId, caseMarkdown, caseInput, context);
            Assert.That(repeated with { NativeChanges = first.NativeChanges }, Is.EqualTo(first));
            Assert.That(repeated.NativeChanges, Is.EqualTo(first.NativeChanges));
            Assert.That(Guid.TryParseExact(first.CaseId, "D", out _), Is.True);
            Assert.That(first.NativeChanges.Any(change => change.Path == $"1.0.0.0/TestCases/{fixtureId}/{first.CaseId}/{first.CaseId}.test" && change.Operation == "add"), Is.True);
            Assert.That(stagedSourceId, Is.EqualTo(sourceId));
            Assert.That(stagedDisplayName, Is.EqualTo(MarkdownDraftReader.ReadEnriched(caseMarkdown).Title));
            var reverseCaseMarkdown = caseMarkdown.Replace(differentlyCasedSourceId, sourceId, StringComparison.Ordinal);
            var reverseCaseInput = new AutomationSpec { Name = caseInput.Name, Namespace = caseInput.Namespace, Version = caseInput.Version,
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec { Key = "verify-stock-search", Name = "", DataSource = differentlyCasedSourceId, Steps = [] }] }] };
            string? reverseStagedSourceId = null;
            var reversePlan = planner.PlanCaseAndObserveStaging(project, "1.0.0.0", fixtureId, reverseCaseMarkdown, reverseCaseInput, context, stagedProject =>
            {
                var stagedTestFile = Directory.GetFiles(stagedProject, "*.test", SearchOption.AllDirectories).Single();
                using var stagedTest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(stagedTestFile));
                reverseStagedSourceId = stagedTest.RootElement.GetProperty("TestDataId").GetString();
            });
            Assert.That(reverseStagedSourceId, Is.EqualTo(sourceId));
            Assert.That(reversePlan.CaseId, Is.EqualTo(first.CaseId));
            Assert.That(Snapshot(project), Is.EqualTo(before));
            Assert.That(first.NativeChanges.Count(change => change.Operation == "add" && change.Path == first.EditableMarkdownPath), Is.EqualTo(1));
            Assert.That(first.NativeChanges.Count(change => change.Operation == "add" && change.Path == first.AppliedSnapshotPath), Is.EqualTo(1));
            Assert.That(first.EditableMarkdownPath, Is.EqualTo($"1.0.0.0/Specifications/Fixtures/{fixtureId}/Cases/{first.CaseId}/editable.md"));
            Assert.That(Snapshot(project), Is.EqualTo(before));

            var wrongFixture = new AutomationSpec { Name = caseInput.Name, Namespace = caseInput.Namespace, Version = caseInput.Version,
                Fixtures = [new FixtureSpec { Key = "wrong-fixture", Tests = [new TestSpec { Key = "verify-stock-search" }] }] };
            var fixtureMismatch = Assert.Throws<AuthoringException>(() => planner.PlanCase(project, "1.0.0.0", fixtureId, caseMarkdown, wrongFixture, context));
            Assert.That(fixtureMismatch!.Diagnostic.Code, Is.EqualTo("SPEC_FIXTURE_KEY_MISMATCH"));
            var wrongCase = new AutomationSpec { Name = caseInput.Name, Namespace = caseInput.Namespace, Version = caseInput.Version,
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec { Key = "wrong-case" }] }] };
            var caseMismatch = Assert.Throws<AuthoringException>(() => planner.PlanCase(project, "1.0.0.0", fixtureId, caseMarkdown, wrongCase, context));
            Assert.That(caseMismatch!.Diagnostic.Code, Is.EqualTo("SPEC_CASE_KEY_MISMATCH"));
            var wrongSourceMarkdown = caseMarkdown.Replace(differentlyCasedSourceId, "99999999-9999-4999-8999-999999999999", StringComparison.Ordinal);
            var wrongSourceInput = new AutomationSpec { Name = caseInput.Name, Namespace = caseInput.Namespace, Version = caseInput.Version,
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec { Key = "verify-stock-search", DataSource = "99999999-9999-4999-8999-999999999999" }] }] };
            var sourceError = Assert.Throws<AuthoringException>(() => planner.PlanCase(project, "1.0.0.0", fixtureId, wrongSourceMarkdown, wrongSourceInput, context));
            Assert.That(sourceError!.Diagnostic.Code, Is.EqualTo("DATA_SOURCE_NOT_FOUND"));
            var validOtherSource = new AutomationSpec { Name = caseInput.Name, Namespace = caseInput.Namespace, Version = caseInput.Version,
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec { Key = "verify-stock-search", DataSource = alternateSource.Id, Steps = [] }] }] };
            var sourceMismatch = Assert.Throws<AuthoringException>(() => planner.PlanCase(project, "1.0.0.0", fixtureId, caseMarkdown, validOtherSource, context));
            Assert.That(sourceMismatch!.Diagnostic.Code, Is.EqualTo("SPEC_DATA_SOURCE_MISMATCH"));
            var omittedSourceMarkdown = caseMarkdown.Replace($"Data source: {defaultSource.Name} (`{differentlyCasedSourceId}`)", "", StringComparison.Ordinal);
            var omittedSource = Assert.Throws<AuthoringException>(() => planner.PlanCase(project, "1.0.0.0", fixtureId, omittedSourceMarkdown, caseInput, context));
            Assert.That(omittedSource!.Diagnostic.Code, Is.EqualTo("SPEC_DATA_SOURCE_REQUIRED"));
            var noSourceMarkdown = caseMarkdown.Replace($"Data source: {defaultSource.Name} (`{differentlyCasedSourceId}`)", "Data source: None", StringComparison.Ordinal);
            var noSource = Assert.Throws<AuthoringException>(() => planner.PlanCase(project, "1.0.0.0", fixtureId, noSourceMarkdown, caseInput, context));
            Assert.That(noSource!.Diagnostic.Code, Is.EqualTo("SPEC_DATA_SOURCE_REQUIRED"));
            var additionalSource = new AutomationSpec { Name = caseInput.Name, Namespace = caseInput.Namespace, Version = caseInput.Version,
                DataSources = [new DataSourceSpec { Key = "new-rows", Name = "New Rows", RowType = "Pixel.Generated.CasePlan.ProcessDataModel",
                    Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }" }],
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec { Key = "verify-stock-search", DataSource = sourceId, Steps = [] }] }] };
            var sourceCreation = Assert.Throws<AuthoringException>(() => planner.PlanCase(project, "1.0.0.0", fixtureId, caseMarkdown, additionalSource, context));
            Assert.That(sourceCreation!.Diagnostic.Code, Is.EqualTo("CASE_DATA_SOURCE_CREATION_UNSUPPORTED"));
            var changedSourceAppend = new AutomationSpec
            {
                Name = caseInput.Name, Namespace = caseInput.Namespace, Version = caseInput.Version,
                DataSources = [new DataSourceSpec { Key = "stock-rows", Name = "Stock Search Rows Changed", RowType = "Pixel.Generated.CasePlan.ProcessDataModel",
                    Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }" }],
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec { Key = "collision-case", DataSource = "stock-rows", Steps = [] }] }]
            };
            var collision = Assert.Throws<AuthoringException>(() => new ProjectAppendService().Plan(project, "1.0.0.0", fixtureId, changedSourceAppend, context));
            Assert.That(collision!.Diagnostic.Code, Is.EqualTo("APPEND_COLLISION"));
            Assert.That(Snapshot(project), Is.EqualTo(before));
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False);
    }

    [Test]
    public void PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m2-e1-case-attachment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            var application = new ApplicationAuthoringService(Path.Combine(scratch, "Applications"))
                .Ensure(new ApplicationEnsureRequest("stock-portal", "playwright", "Stock Portal", "https://example.test/",
                    "Chrome", ["Search"]));
            var applicationId = application.ApplicationId;
            var controlIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid().ToString("D")).ToArray();
            var applicationDescription = new Pixel.Automation.RunTime.Serialization.JsonSerializer()
                .Deserialize<Pixel.Automation.Core.Models.ApplicationDescription>(application.ApplicationFile);
            var searchScreen = applicationDescription.Screens.Single(screen => screen.ScreenName == "Search");
            var captureSerializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
            for (var index = 0; index < controlIds.Length; index++)
            {
                var identity = new WebControlIdentity { ApplicationId = applicationId, Name = $"Stock control {index}", Identifier = $"#control-{index}" };
                var description = new Pixel.Automation.Core.Controls.ControlDescription(identity)
                {
                    ApplicationId = applicationId, ControlId = controlIds[index], ControlName = $"Stock control {index}", Version = Version.Parse("9.8.7")
                };
                var capturePath = Path.Combine(scratch, "Applications", applicationId, "Controls", controlIds[index], "9.8.7", controlIds[index] + ".dat");
                Directory.CreateDirectory(Path.GetDirectoryName(capturePath)!);
                captureSerializer.Serialize(capturePath, description);
                searchScreen.AvailableControls.Add(controlIds[index]);
            }
            captureSerializer.Serialize(application.ApplicationFile, applicationDescription);
            context = AuthoringContext.Discover(scratch, Path.Combine(scratch, "Applications"));
            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Case Attachment Project", Namespace = "Pixel.Generated.CaseAttachment", Version = "1.0.0.0",
                Applications = [applicationId],
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.CaseAttachment; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var project = Path.GetDirectoryName(scaffold.ProjectFile!)!;
            var fixturePlanner = new FixtureSpecificationPlanner();
            var fixtureMarkdownPath = Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-fixture.enriched.md");
            var fixtureMarkdown = File.ReadAllText(fixtureMarkdownPath);
            var rowSource = new DataSourceSpec
            {
                Key = "stock-rows", Name = "Stock Search Rows", RowType = "Pixel.Generated.CaseAttachment.ProcessDataModel",
                Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }"
            };
            var firstFixtureInput = new AutomationSpec
            {
                Name = "Case Attachment Project", Namespace = "Pixel.Generated.CaseAttachment", Version = "1.0.0.0",
                Applications = [applicationId], DataSources = [rowSource], Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [] }]
            };
            var firstFixturePlan = fixturePlanner.Plan(project, "1.0.0.0", fixtureMarkdown, firstFixtureInput, context, fixtureMarkdownPath);
            fixturePlanner.Apply(project, "1.0.0.0", fixtureMarkdown, firstFixtureInput, context, firstFixturePlan, fixtureMarkdownPath);
            var source = new ProjectInspectionService().Inspect(project, "1.0.0.0").DataSources.Single();

            var otherFixtureMarkdown = fixtureMarkdown.Replace("stock-search", "other-fixture", StringComparison.Ordinal);
            var otherFixtureInput = new AutomationSpec
            {
                Name = "Case Attachment Project", Namespace = "Pixel.Generated.CaseAttachment", Version = "1.0.0.0",
                Applications = [applicationId],
                Fixtures = [new FixtureSpec { Key = "other-fixture", Tests = [] }]
            };
            var otherFixturePlan = fixturePlanner.Plan(project, "1.0.0.0", otherFixtureMarkdown, otherFixtureInput, context, fixtureMarkdownPath);
            fixturePlanner.Apply(project, "1.0.0.0", otherFixtureMarkdown, otherFixtureInput, context, otherFixturePlan, fixtureMarkdownPath);

            var nativeSerializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
            var versionRoot = Path.Combine(project, "1.0.0.0");
            var fixtureFile = Path.Combine(versionRoot, "TestCases", firstFixturePlan.FixtureId, firstFixturePlan.FixtureId + ".fixture");
            var fixture = nativeSerializer.Deserialize<Pixel.Automation.Core.TestData.TestFixture>(fixtureFile);
            var emptyCaseId = Guid.NewGuid().ToString("D");
            var populatedCaseId = Guid.NewGuid().ToString("D");
            var initializedCaseId = Guid.NewGuid().ToString("D");
            var freshCaseId = Guid.NewGuid().ToString("D");
            void AddManualCase(string caseId, bool populated, string initialization = "")
            {
                var caseDirectory = Path.Combine(versionRoot, "TestCases", firstFixturePlan.FixtureId, caseId);
                Directory.CreateDirectory(caseDirectory);
                fixture.TestCases.Add(caseId);
                nativeSerializer.Serialize(Path.Combine(caseDirectory, caseId + ".test"), new Pixel.Automation.Core.TestData.TestCase
                {
                    FixtureId = firstFixturePlan.FixtureId, TestCaseId = caseId,
                    DisplayName = populated ? "Manual populated case" : caseId == initializedCaseId ? "Manual initialized case" : "Manual empty case", Order = fixture.TestCases.Count,
                    IsMuted = false, TestDataId = source.Id,
                    ScriptFile = $"TestCases/{firstFixturePlan.FixtureId}/{caseId}/{caseId}.csx"
                });
                File.WriteAllText(Path.Combine(caseDirectory, caseId + ".csx"), initialization);
                var displayName = populated ? "Manual populated case" : caseId == initializedCaseId ? "Manual initialized case" : "Manual empty case";
                var entity = new Pixel.Automation.Core.Entity(displayName, caseId);
                if (populated) entity.Components.Add(new Pixel.Automation.Core.Entity("Existing step", Guid.NewGuid().ToString("D")));
                nativeSerializer.Serialize(Path.Combine(caseDirectory, caseId + ".proc"), entity);
            }
            AddManualCase(emptyCaseId, populated: false);
            AddManualCase(populatedCaseId, populated: true);
            AddManualCase(initializedCaseId, populated: false, "int existingInitialization = 1;");
            AddManualCase(freshCaseId, populated: false);
            nativeSerializer.Serialize(fixtureFile, fixture);
            var referencesPath = Path.Combine(versionRoot, "References.ref");
            var references = nativeSerializer.Deserialize<Pixel.Automation.Core.Models.ProjectReferences>(referencesPath);
            references.ControlReferences.Add(new Pixel.Automation.Core.Models.ControlReference(
                applicationId, controlIds[0], Version.Parse("9.8.7")));
            nativeSerializer.Serialize(referencesPath, references);
            var baselineCheck = new ScenarioCheck
            {
                Key = "saved-empty-case-check", Observable = "search status", Comparison = "equals",
                Expected = JsonDocument.Parse("\"ready\"").RootElement.Clone()
            };
            SpecJson.Write(Path.Combine(versionRoot, "Temp", ".pixel-authoring-cases.json"),
                new Dictionary<string, object>
                {
                    ["verify-stock-search"] = new
                    {
                        fixtureId = firstFixturePlan.FixtureId, testId = emptyCaseId, requestHash = "manual-baseline",
                        appliedBase = "", nativeRevision = "", scenarioChecks = new[] { baselineCheck }
                    }
                });

            var caseMarkdownSource = Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-case.enriched.md");
            var caseMarkdown = File.ReadAllText(caseMarkdownSource)
                .Replace("11111111-1111-4111-8111-111111111111", firstFixturePlan.FixtureId, StringComparison.Ordinal)
                .Replace("Stock Search Rows (`22222222-2222-4222-8222-222222222222`)",
                    $"{source.Name} (`{source.Id}`)", StringComparison.Ordinal)
                .Replace("33333333-3333-4333-8333-333333333333", applicationId, StringComparison.Ordinal);
            var nativeIdText = $", illustrative native ID: `{firstFixturePlan.FixtureId}`";
            caseMarkdown = caseMarkdown.Replace(nativeIdText, "", StringComparison.Ordinal);
            var bindingTableStart = caseMarkdown.IndexOf("| Logical key | Label | Used by step keys | Native control ID |", StringComparison.Ordinal);
            Assert.That(bindingTableStart, Is.GreaterThanOrEqualTo(0));
            caseMarkdown = caseMarkdown[..bindingTableStart] +
                "| Logical key | Label | Used by step keys | Native control ID |\n" +
                "| --- | --- | --- | --- |\n" +
                $"| submit-button | Search button | submit-search | `{controlIds[0]}` |\n" +
                $"| first-result-ticker | Ticker in the first result | check-ticker | `{controlIds[1]}` |\n" +
                $"| first-result-link | First result link | open-result | `{controlIds[2]}` |\n";
            var parsed = MarkdownDraftReader.ReadEnriched(caseMarkdown, caseMarkdownSource);
            var controlAliases = context.Controls.ToDictionary(control => control.Id, control => control.Alias, StringComparer.OrdinalIgnoreCase);
            WorkflowPlan CreateWorkflowPlan(string firstScenarioStepKey = "submit-search", bool omitScenarioStepKeys = false,
                string testKey = "verify-stock-search") => new()
            {
                Name = "Case Attachment Project", Namespace = "Pixel.Generated.CaseAttachment", Version = "1.0.0.0",
                Applications = [applicationId],
                Fixtures = [new WorkflowFixturePlan { Key = "stock-search", Tests = [new WorkflowTestPlan
                {
                    Key = testKey, Name = "", DataSource = source.Id, Sequences = [new SequencePlan
                    {
                        Key = "stock-search-actions", Name = "Stock Search actions",
                        Application = applicationId, Actions =
                        [
                            new WorkflowActionPlan { Key = omitScenarioStepKeys ? "submit-search" : "implementation-submit", ScenarioStepKey = omitScenarioStepKeys ? null : firstScenarioStepKey, Component = typeof(ClickActorComponent).FullName!, Control = controlAliases[controlIds[0]] },
                            new WorkflowActionPlan { Key = omitScenarioStepKeys ? "check-ticker" : "implementation-check", ScenarioStepKey = omitScenarioStepKeys ? null : "check-ticker", Component = typeof(ClickActorComponent).FullName!, Control = controlAliases[controlIds[1]] },
                            new WorkflowActionPlan { Key = omitScenarioStepKeys ? "open-result" : "implementation-open", ScenarioStepKey = omitScenarioStepKeys ? null : "open-result", Component = typeof(ClickActorComponent).FullName!, Control = controlAliases[controlIds[2]] }
                        ]
                    }]
                }] }]
            };
            AutomationSpec CompileCaseWorkflow(string scenarioStepKey = "submit-search", bool omitScenarioStepKeys = false,
                string testKey = "verify-stock-search")
            {
                var compiled = WorkflowPlanCompiler.Compile(CreateWorkflowPlan(scenarioStepKey, omitScenarioStepKeys, testKey));
                compiled.DataModels.Clear(); // The staged project already owns ProcessDataModel.
                return compiled;
            }
            var nativeCaseInput = CompileCaseWorkflow();
            var planner = new FixtureSpecificationPlanner();
            var attachmentMarkdownRoot = Path.Combine(project, "1.0.0.0", "Specifications", "Fixtures", firstFixturePlan.FixtureId,
                "Cases", emptyCaseId);
            Directory.CreateDirectory(attachmentMarkdownRoot);
            var originalEditable = Path.Combine(attachmentMarkdownRoot, "editable.md");
            var originalApplied = Path.Combine(attachmentMarkdownRoot, "applied.md");
            File.WriteAllText(originalEditable, "prior editable document");
            File.WriteAllText(originalApplied, "prior applied document");
            var before = Snapshot(project);
            var plan = planner.PlanAttachCase(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                caseMarkdown, nativeCaseInput, context, caseMarkdownSource);
            Assert.That(plan.NativePlan.ScenarioBaselineUnavailable, Is.False);
            Assert.That(plan.NativePlan.ScenarioBaselineAcknowledged, Is.False,
                "The saved check baseline makes the derived acknowledgement unnecessary even though request normalization is unchanged.");

            Assert.That(plan.FixtureId, Is.EqualTo(firstFixturePlan.FixtureId));
            Assert.That(plan.CaseId, Is.EqualTo(emptyCaseId));
            Assert.That(plan.ExistingCaseName, Is.EqualTo("Manual empty case"));
            Assert.That(plan.ProposedCaseName, Is.EqualTo("Manual empty case"));
            Assert.That(plan.RenameRequested, Is.False);
            Assert.That(plan.ProposedWorkflow.Key, Is.EqualTo("verify-stock-search"));
            Assert.That(plan.ProposedWorkflow.Name, Is.EqualTo("Manual empty case"));
            Assert.That(plan.ProposedWorkflow.DataSource, Is.EqualTo(source.Id));
            var compiledActions = plan.ProposedWorkflow.Steps.Single().Slots["Children"];
            Assert.That(compiledActions, Has.Count.EqualTo(3));
            Assert.That(compiledActions.Select(step => step.Key), Is.EqualTo(new[]
                { "implementation-submit", "implementation-check", "implementation-open" }));
            Assert.That(compiledActions.Select(step => step.ScenarioStepKey), Is.EqualTo(new[]
                { "submit-search", "check-ticker", "open-result" }));
            Assert.That(plan.SelectedDataSource.Id, Is.EqualTo(source.Id));
            Assert.That(plan.ResolvedControlPins, Has.Count.EqualTo(3));
            Assert.That(plan.ResolvedControlPins.All(pin => pin.ProposedVersion == "9.8.7"), Is.True);
            Assert.That(plan.ResolvedControlPins.Single(pin => pin.ControlId == controlIds[0]).Disposition, Is.EqualTo("existing"));
            Assert.That(plan.ResolvedControlPins.Single(pin => pin.ControlId == controlIds[0]).ExistingVersion, Is.EqualTo("9.8.7"));
            Assert.That(plan.ResolvedControlPins.Single(pin => pin.ControlId == controlIds[1]).Disposition, Is.EqualTo("add"));
            Assert.That(plan.ResolvedControlPins.Single(pin => pin.ControlId == controlIds[1]).ExistingVersion, Is.Null);
            Assert.That(plan.ResolvedControlPins.Single(pin => pin.ControlId == controlIds[2]).Disposition, Is.EqualTo("add"));
            Assert.That(plan.ProposedNativeWrites.Any(change => change.Path.EndsWith($"/{emptyCaseId}.proc", StringComparison.Ordinal) && change.Operation == "update"), Is.True);
            Assert.That(plan.ProposedMarkdownWrites.Select(change => change.Operation), Is.All.EqualTo("update"));
            Assert.That(plan.EditableMarkdownPath, Is.EqualTo($"1.0.0.0/Specifications/Fixtures/{firstFixturePlan.FixtureId}/Cases/{emptyCaseId}/editable.md"));
            Assert.That(plan.AppliedSnapshotPath, Is.EqualTo($"1.0.0.0/Specifications/Fixtures/{firstFixturePlan.FixtureId}/Cases/{emptyCaseId}/applied.md"));
            Assert.That(Snapshot(project), Is.EqualTo(before), "A valid attachment plan must leave the project unchanged.");

            nativeCaseInput.Fixtures[0].Tests[0].Name = "Manually renamed case";
            var renamePlan = planner.PlanAttachCase(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                caseMarkdown, nativeCaseInput, context, caseMarkdownSource);
            Assert.That(renamePlan.ExistingCaseName, Is.EqualTo("Manual empty case"));
            Assert.That(renamePlan.ProposedCaseName, Is.EqualTo("Manually renamed case"));
            Assert.That(renamePlan.RenameRequested, Is.True);
            Assert.That(renamePlan.ProposedWorkflow.Name, Is.EqualTo("Manually renamed case"));
            Assert.That(Snapshot(project), Is.EqualTo(before), "A rename proposal must leave the project unchanged.");
            nativeCaseInput.Fixtures[0].Tests[0].Name = "";

            var fallbackInput = CompileCaseWorkflow(omitScenarioStepKeys: true);
            var fallbackPlan = planner.PlanAttachCase(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                caseMarkdown, fallbackInput, context, caseMarkdownSource);
            Assert.That(fallbackPlan.ProposedWorkflow.Steps.Single().Slots["Children"].All(step => step.ScenarioStepKey is null), Is.True);
            Assert.That(Snapshot(project), Is.EqualTo(before), "Step-key fallback planning must leave the project unchanged.");

            var wrongFixture = Assert.Throws<AuthoringException>(() => planner.PlanAttachCase(project, "1.0.0.0",
                otherFixturePlan.FixtureId, emptyCaseId, caseMarkdown, nativeCaseInput, context, caseMarkdownSource));
            Assert.That(wrongFixture!.Diagnostic.Code, Is.EqualTo("CASE_FIXTURE_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(before), "A wrong-fixture plan must leave the project unchanged.");

            var populated = Assert.Throws<AuthoringException>(() => planner.PlanAttachCase(project, "1.0.0.0",
                firstFixturePlan.FixtureId, populatedCaseId, caseMarkdown, nativeCaseInput, context, caseMarkdownSource));
            Assert.That(populated!.Diagnostic.Code, Is.EqualTo("CASE_NOT_EMPTY"));
            Assert.That(Snapshot(project), Is.EqualTo(before), "A populated-case rejection must leave the project unchanged.");

            var initialized = Assert.Throws<AuthoringException>(() => planner.PlanAttachCase(project, "1.0.0.0",
                firstFixturePlan.FixtureId, initializedCaseId, caseMarkdown, nativeCaseInput, context, caseMarkdownSource));
            Assert.That(initialized!.Diagnostic.Code, Is.EqualTo("CASE_NOT_EMPTY"));
            Assert.That(Snapshot(project), Is.EqualTo(before), "An initialization-only rejection must leave the project unchanged.");

            var mismatchedMarkdown = caseMarkdown.Replace(controlIds[2], controlIds[3], StringComparison.Ordinal);
            var mismatchedBinding = Assert.Throws<AuthoringException>(() => planner.PlanAttachCase(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, mismatchedMarkdown, nativeCaseInput, context, caseMarkdownSource));
            Assert.That(mismatchedBinding!.Diagnostic.Code, Is.EqualTo("CASE_CONTROL_BINDING_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(before), "A mismatched binding rejection must leave the project unchanged.");

            var wrongScenarioInput = CompileCaseWorkflow("check-ticker");
            var validControlIds = compiledActions.Select(step => context.Control(step.Control!).Id).Order(StringComparer.Ordinal).ToArray();
            var wrongControlIds = wrongScenarioInput.Fixtures[0].Tests[0].Steps[0].Slots["Children"]
                .Select(step => context.Control(step.Control!).Id).Order(StringComparer.Ordinal).ToArray();
            Assert.That(wrongControlIds, Is.EqualTo(validControlIds), "The incorrect association must keep the same stable control IDs.");
            var wrongAssociation = Assert.Throws<AuthoringException>(() => planner.PlanAttachCase(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, caseMarkdown, wrongScenarioInput, context, caseMarkdownSource));
            Assert.That(wrongAssociation!.Diagnostic.Code, Is.EqualTo("CASE_CONTROL_BINDING_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(before), "An incorrect scenario-step association must leave the project unchanged.");

            var approved = planner.PlanAttachCase(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                caseMarkdown, nativeCaseInput, context, caseMarkdownSource);
            var altered = Assert.Throws<AuthoringException>(() => planner.ApplyAttachCase(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, caseMarkdown, nativeCaseInput, context,
                approved with { MarkdownDigest = "altered" }, caseMarkdownSource));
            Assert.That(altered!.Diagnostic.Code, Is.EqualTo("CASE_ATTACHMENT_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(before), "An altered approval must preserve the project.");
            Assert.That(File.Exists(Path.Combine(project, approved.EditableMarkdownPath.Replace('/', Path.DirectorySeparatorChar))), Is.True);
            Assert.That(File.Exists(Path.Combine(project, approved.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar))), Is.True);
            Assert.That(File.ReadAllText(originalEditable), Is.EqualTo("prior editable document"));
            Assert.That(File.ReadAllText(originalApplied), Is.EqualTo("prior applied document"));

            var unrelated = Path.Combine(versionRoot, "Temp", "approval-staleness-probe.txt");
            File.WriteAllText(unrelated, "changed after planning");
            var staleBefore = Snapshot(project);
            var stale = Assert.Throws<AuthoringException>(() => planner.ApplyAttachCase(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, caseMarkdown, nativeCaseInput, context, approved, caseMarkdownSource));
            Assert.That(stale!.Diagnostic.Code, Is.EqualTo("CASE_ATTACHMENT_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(staleBefore), "A stale approval must preserve the current project state.");
            Assert.That(File.ReadAllText(originalEditable), Is.EqualTo("prior editable document"));
            Assert.That(File.ReadAllText(originalApplied), Is.EqualTo("prior applied document"));
            File.Delete(unrelated);

            var caseProcessPath = Path.Combine(versionRoot, "TestCases", firstFixturePlan.FixtureId,
                emptyCaseId, emptyCaseId + ".proc");
            var priorProcessHash = SHA256.HashData(File.ReadAllBytes(caseProcessPath));
            var observedAllAttachmentWrites = false;
            var interrupted = Assert.Throws<AuthoringException>(() => planner.ApplyAttachCaseWithPublicationHook(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, caseMarkdown, nativeCaseInput, context, approved,
                _ =>
                {
                    var processChanged = !CryptographicOperations.FixedTimeEquals(priorProcessHash,
                        SHA256.HashData(File.ReadAllBytes(caseProcessPath)));
                    var bothDocumentsChanged = File.ReadAllText(originalEditable) == caseMarkdown &&
                        File.ReadAllText(originalApplied) == caseMarkdown;
                    if (processChanged && bothDocumentsChanged)
                    {
                        observedAllAttachmentWrites = true;
                        throw new IOException("Injected attachment interruption after case process and both Markdown writes");
                    }
                }, caseMarkdownSource));
            Assert.That(interrupted!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"), interrupted.Message);
            Assert.That(observedAllAttachmentWrites, Is.True,
                "The injected interruption must happen only after the case .proc and both Markdown documents have changed.");
            Assert.That(Snapshot(project), Is.EqualTo(before), "An interrupted attachment must roll back native and Markdown writes.");
            Assert.That(SHA256.HashData(File.ReadAllBytes(caseProcessPath)), Is.EqualTo(priorProcessHash));
            Assert.That(File.ReadAllText(originalEditable), Is.EqualTo("prior editable document"));
            Assert.That(File.ReadAllText(originalApplied), Is.EqualTo("prior applied document"));

            var applied = planner.ApplyAttachCase(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                caseMarkdown, nativeCaseInput, context, approved, caseMarkdownSource);
            Assert.That(applied.CaseId, Is.EqualTo(emptyCaseId), "Applying an attachment must retain the manually created native case ID.");
            var readback = new SpecificationStore().ReadCase(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId);
            Assert.That(readback.EditableDocument!.SourceText, Is.EqualTo(caseMarkdown));
            Assert.That(readback.AppliedSnapshot!.SourceText, Is.EqualTo(caseMarkdown));
            var appliedInspection = new ProjectInspectionService().Inspect(project, "1.0.0.0");
            var appliedCase = appliedInspection.Fixtures.Single(item => item.Id == firstFixturePlan.FixtureId)
                .Cases.Single(item => item.Id == emptyCaseId);
            Assert.That(appliedCase.FixtureId, Is.EqualTo(firstFixturePlan.FixtureId));
            Assert.That(appliedCase.DataSourceId, Is.EqualTo(source.Id));
            Assert.That(Snapshot(project), Is.Not.EqualTo(before), "Successful apply must publish the approved attachment.");

            var freshMarkdown = caseMarkdown.Replace("verify-stock-search", "verify-stock-search-fresh", StringComparison.Ordinal);
            var freshInput = CompileCaseWorkflow(testKey: "verify-stock-search-fresh");
            var freshPlan = planner.PlanAttachCase(project, "1.0.0.0", firstFixturePlan.FixtureId, freshCaseId,
                freshMarkdown, freshInput, context, caseMarkdownSource);
            var freshEditable = Path.Combine(project, freshPlan.EditableMarkdownPath.Replace('/', Path.DirectorySeparatorChar));
            var freshApplied = Path.Combine(project, freshPlan.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar));
            Assert.That(File.Exists(freshEditable), Is.False);
            Assert.That(File.Exists(freshApplied), Is.False);
            var freshApply = planner.ApplyAttachCase(project, "1.0.0.0", firstFixturePlan.FixtureId, freshCaseId,
                freshMarkdown, freshInput, context, freshPlan, caseMarkdownSource);
            Assert.That(freshApply.CaseId, Is.EqualTo(freshCaseId));
            Assert.That(new SpecificationStore().ReadCase(project, "1.0.0.0", firstFixturePlan.FixtureId, freshCaseId)
                .EditableDocument!.SourceText, Is.EqualTo(freshMarkdown));
            Assert.That(File.ReadAllText(freshApplied), Is.EqualTo(freshMarkdown));
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False, "The invocation-owned E: scratch directory must be removed.");
    }

    [Test]
    public void AppliesApprovedCaseToExistingFixtureAndRollsBackInterruptedPublication()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m2-d2-apply-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Case Apply Project", Namespace = "Pixel.Generated.CaseApply", Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.CaseApply; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var project = Path.GetDirectoryName(scaffold.ProjectFile!)!;
            var fixtureMarkdown = File.ReadAllText(Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-fixture.enriched.md"));
            var nativeFixture = new AutomationSpec
            {
                Name = "Case Apply Project", Namespace = "Pixel.Generated.CaseApply", Version = "1.0.0.0",
                DataSources = [new DataSourceSpec { Key = "rows", Name = "Rows", RowType = "Pixel.Generated.CaseApply.ProcessDataModel",
                    Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }" }],
                Fixtures = [new FixtureSpec { Key = "stock-search", Name = "", Tests = [] }]
            };
            var fixtureService = new FixtureSpecificationPlanner();
            var fixturePlan = fixtureService.Plan(project, "1.0.0.0", fixtureMarkdown, nativeFixture, context);
            fixtureService.Apply(project, "1.0.0.0", fixtureMarkdown, nativeFixture, context, fixturePlan);
            var source = new ProjectInspectionService().Inspect(project, "1.0.0.0").DataSources.Single(item => item.Name == "Rows");
            var fixtureId = fixturePlan.FixtureId;
            var markdown = File.ReadAllText(Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-case.enriched.md"))
                .Replace("11111111-1111-4111-8111-111111111111", fixtureId, StringComparison.Ordinal)
                .Replace("Stock Search Rows (`22222222-2222-4222-8222-222222222222`)", $"Rows (`{source.Id}`)", StringComparison.Ordinal);
            markdown = markdown.Replace(fixtureId, fixtureId.ToUpperInvariant(), StringComparison.Ordinal);
            var nativeCase = CreateCaseInput("verify-stock-search", source.Id);
            var planner = new FixtureSpecificationPlanner();
            var beforePlan = Snapshot(project);
            var approved = planner.PlanCase(project, "1.0.0.0", fixtureId, markdown, nativeCase, context);
            var baseline = beforePlan;
            Assert.That(Snapshot(project), Is.EqualTo(beforePlan), "Case planning must not alter the project.");
            Assert.That(approved.NativeChanges.Count(change => change.Path == approved.EditableMarkdownPath && change.Operation == "add"), Is.EqualTo(1));
            Assert.That(approved.NativeChanges.Count(change => change.Path == approved.AppliedSnapshotPath && change.Operation == "add"), Is.EqualTo(1));

            var alteredApproval = approved with { NativeChanges = approved.NativeChanges.Select((change, index) => index == 0
                ? change with { Operation = change.Operation == "add" ? "update" : "add" } : change).ToArray() };
            var altered = Assert.Throws<AuthoringException>(() => new FixtureSpecificationPlanner().ApplyCase(
                project, "1.0.0.0", fixtureId, markdown, nativeCase, context, alteredApproval));
            Assert.That(altered!.Diagnostic.Code, Is.EqualTo("CASE_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(baseline));

            var malformedApproval = approved with { NativeChanges = [.. approved.NativeChanges, null!] };
            var malformedPublishCalls = 0;
            var malformed = Assert.Throws<AuthoringException>(() => new FixtureSpecificationPlanner().ApplyCaseWithPublicationHook(
                project, "1.0.0.0", fixtureId, markdown, nativeCase, context, malformedApproval, _ => malformedPublishCalls++));
            Assert.That(malformed!.Diagnostic.Code, Is.EqualTo("CASE_PLAN_MISMATCH"));
            Assert.That(malformedPublishCalls, Is.Zero);
            Assert.That(Snapshot(project), Is.EqualTo(baseline));

            var staleMarker = Path.Combine(project, "1.0.0.0", "stale-after-case-plan.marker");
            File.WriteAllText(staleMarker, "changed after approval");
            var afterStaleEdit = Snapshot(project);
            var stale = Assert.Throws<AuthoringException>(() => new FixtureSpecificationPlanner().ApplyCase(
                project, "1.0.0.0", fixtureId, markdown, nativeCase, context, approved));
            Assert.That(stale!.Diagnostic.Code, Is.EqualTo("STALE_REVISION"));
            Assert.That(Snapshot(project), Is.EqualTo(afterStaleEdit));
            File.Delete(staleMarker);
            Assert.That(Snapshot(project), Is.EqualTo(baseline));

            var occupiedPath = Path.Combine(project, approved.EditableMarkdownPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(occupiedPath)!);
            const string sentinel = "existing case specification";
            File.WriteAllText(occupiedPath, sentinel);
            var beforeCollision = Snapshot(project);
            var occupiedPlan = new FixtureSpecificationPlanner().PlanCase(project, "1.0.0.0", fixtureId, markdown, nativeCase, context);
            var publishCalls = 0;
            var occupied = Assert.Throws<AuthoringException>(() => new FixtureSpecificationPlanner().ApplyCaseWithPublicationHook(
                project, "1.0.0.0", fixtureId, markdown, nativeCase, context, occupiedPlan, _ => publishCalls++));
            Assert.That(occupied!.Diagnostic.Code, Is.EqualTo("SPEC_DESTINATION_EXISTS"));
            Assert.That(publishCalls, Is.Zero);
            Assert.That(File.ReadAllText(occupiedPath), Is.EqualTo(sentinel));
            Assert.That(Snapshot(project), Is.EqualTo(beforeCollision));
            File.Delete(occupiedPath);
            RemoveEmptySpecificationDirectories(Path.GetDirectoryName(occupiedPath)!);
            Assert.That(Snapshot(project), Is.EqualTo(baseline));

            var occupiedAppliedPath = Path.Combine(project, approved.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(occupiedAppliedPath);
            var appliedSentinel = Path.Combine(occupiedAppliedPath, "keep.txt");
            File.WriteAllText(appliedSentinel, "keep existing applied snapshot directory");
            var beforeAppliedCollision = Snapshot(project);
            var appliedOccupiedPlan = new FixtureSpecificationPlanner().PlanCase(project, "1.0.0.0", fixtureId, markdown, nativeCase, context);
            var appliedDestinationError = Assert.Throws<AuthoringException>(() => new FixtureSpecificationPlanner().ApplyCase(
                project, "1.0.0.0", fixtureId, markdown, nativeCase, context, appliedOccupiedPlan));
            Assert.That(appliedDestinationError!.Diagnostic.Code, Is.EqualTo("SPEC_DESTINATION_EXISTS"));
            Assert.That(File.ReadAllText(appliedSentinel), Is.EqualTo("keep existing applied snapshot directory"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeAppliedCollision));
            Directory.Delete(occupiedAppliedPath, recursive: true);
            RemoveEmptySpecificationDirectories(Path.GetDirectoryName(occupiedAppliedPath)!);
            Assert.That(Snapshot(project), Is.EqualTo(baseline));

            var applied = new FixtureSpecificationPlanner().ApplyCase(project, "1.0.0.0", fixtureId,
                markdown, nativeCase, context, approved);
            Assert.That(applied.CaseId, Is.EqualTo(approved.CaseId));
            Assert.That(applied.FixtureId, Is.EqualTo(fixtureId));
            Assert.That(applied.NativeChanges, Is.EqualTo(approved.NativeChanges));
            var readback = new SpecificationStore().ReadCase(project, "1.0.0.0", fixtureId.ToUpperInvariant(), approved.CaseId);
            Assert.That(readback.EditableDocument!.SourceText, Is.EqualTo(markdown));
            Assert.That(readback.AppliedSnapshot!.SourceText, Is.EqualTo(markdown));
            Assert.That(readback.SnapshotStatus, Is.EqualTo(AppliedSpecificationSnapshotStatus.Available));
            var inspected = new ProjectInspectionService().Inspect(project, "1.0.0.0");
            var nativeFixtureReadback = inspected.Fixtures.Single(item => item.Id == fixtureId);
            var nativeCaseReadback = nativeFixtureReadback.Cases.Single(item => item.Id == approved.CaseId);
            Assert.That(nativeCaseReadback.FixtureId, Is.EqualTo(fixtureId));
            Assert.That(nativeCaseReadback.DataSourceId, Is.EqualTo(source.Id));

            var rollbackMarkdown = markdown.Replace("verify-stock-search", "verify-stock-search-rollback", StringComparison.Ordinal);
            var rollbackInput = CreateCaseInput("verify-stock-search-rollback", source.Id);
            var rollbackPlan = new FixtureSpecificationPlanner().PlanCase(project, "1.0.0.0", fixtureId,
                rollbackMarkdown, rollbackInput, context);
            var beforeRollback = Snapshot(project);
            var observedCompletePublication = false;
            var transactionRoot = Path.Combine(project, ProjectWriteTransaction.DirectoryName);
            var journal = Path.Combine(transactionRoot, "journal.json");
            var interrupted = Assert.Throws<AuthoringException>(() => new FixtureSpecificationPlanner().ApplyCaseWithPublicationHook(
                project, "1.0.0.0", fixtureId, rollbackMarkdown, rollbackInput, context, rollbackPlan, _ =>
                {
                    var caseFile = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, rollbackPlan.CaseId,
                        rollbackPlan.CaseId + ".test");
                    var editableFile = Path.Combine(project, rollbackPlan.EditableMarkdownPath.Replace('/', Path.DirectorySeparatorChar));
                    var appliedFile = Path.Combine(project, rollbackPlan.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(caseFile) && File.Exists(editableFile) && File.Exists(appliedFile) && File.Exists(journal))
                    {
                        var caseRegistered = new ProjectInspectionService().Inspect(project, "1.0.0.0").Fixtures
                            .Single(item => item.Id == fixtureId).Cases.Any(item => item.Id == rollbackPlan.CaseId && item.FixtureId == fixtureId);
                        if (!caseRegistered) return;
                        var durable = new SpecificationStore().ReadCase(project, "1.0.0.0", fixtureId, rollbackPlan.CaseId);
                        if (durable.EditableDocument?.SourceText == rollbackMarkdown && durable.AppliedSnapshot?.SourceText == rollbackMarkdown &&
                            caseRegistered)
                        {
                            observedCompletePublication = true;
                            throw new IOException("Injected case publication failure after the case and both documents were published");
                        }
                    }
                }));
            Assert.That(interrupted!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"));
            Assert.That(observedCompletePublication, Is.True);
            Assert.That(Snapshot(project), Is.EqualTo(beforeRollback));
            Assert.That(File.Exists(Path.Combine(project, rollbackPlan.EditableMarkdownPath.Replace('/', Path.DirectorySeparatorChar))), Is.False);
            Assert.That(File.Exists(Path.Combine(project, rollbackPlan.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar))), Is.False);
            Assert.That(Directory.Exists(Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, rollbackPlan.CaseId)), Is.False);
            Assert.That(File.Exists(journal), Is.False);
            Assert.That(Directory.Exists(transactionRoot), Is.False);
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False, "The invocation-owned E: scratch directory must be removed.");
    }

    private static AutomationSpec CreateCaseInput(string caseKey, string sourceId) => new()
    {
        Name = "Case Apply Project", Namespace = "Pixel.Generated.CaseApply", Version = "1.0.0.0",
        Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec { Key = caseKey, Name = "", DataSource = sourceId }] }]
    };

    [Test]
    public void FixtureSpecificationCliPlansAppliesRejectsChangesAndReadsBackInSeparateProcesses()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m2-c3-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            var contextDirectory = Path.Combine(scratch, "catalog");
            var catalog = RunCli("catalog", ["--pixel-home", scratch, "--applications", Path.Combine(scratch, "Applications"), "--out", contextDirectory]);
            Assert.That(catalog.ExitCode, Is.Zero, catalog.Output);
            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Fixture CLI Project",
                Namespace = "Pixel.Generated.FixtureCli",
                Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.FixtureCli; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var project = Path.GetDirectoryName(scaffold.ProjectFile!)!;
            var before = Snapshot(project);
            var markdownPath = Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-fixture.enriched.md");
            var markdown = File.ReadAllText(markdownPath);
            var specPath = Path.Combine(scratch, "fixture.json");
            SpecJson.Write(specPath, new AutomationSpec
            {
                Name = "Fixture CLI Project", Namespace = "Pixel.Generated.FixtureCli", Version = "1.0.0.0",
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [] }]
            });
            var planPath = Path.Combine(scratch, "plan.json");
            var planArgs = new[] { "--project", project, "--version", "1.0.0.0", "--markdown", markdownPath,
                "--spec", specPath, "--context", contextDirectory };
            var planned = RunCli("fixture-spec-plan", [.. planArgs, "--out", planPath]);
            Assert.That(planned.ExitCode, Is.Zero, planned.Output);
            var plan = SpecJson.Read<FixtureSpecificationPlan>(planPath);
            Assert.That(Snapshot(project), Is.EqualTo(before), "Planning must leave the native project untouched.");

            var malformedMarkdownPath = Path.Combine(scratch, "malformed.md");
            File.WriteAllText(malformedMarkdownPath, "# Broken specification\n");
            var malformedPlanReport = Path.Combine(scratch, "malformed-plan-report.json");
            var malformedPlan = RunCli("fixture-spec-plan", ["--project", project, "--version", "1.0.0.0",
                "--markdown", malformedMarkdownPath, "--spec", specPath, "--context", contextDirectory, "--out", malformedPlanReport]);
            AssertSpecificationDiagnostic(malformedPlan, "fixture-spec-plan", malformedMarkdownPath, 1);
            Assert.That(File.Exists(malformedPlanReport), Is.False);
            Assert.That(Snapshot(project), Is.EqualTo(before));

            var malformedApplyReport = Path.Combine(scratch, "malformed-apply-report.json");
            var malformedApply = RunCli("fixture-spec-apply", ["--project", project, "--version", "1.0.0.0",
                "--markdown", malformedMarkdownPath, "--spec", specPath, "--context", contextDirectory,
                "--plan", planPath, "--out", malformedApplyReport]);
            AssertSpecificationDiagnostic(malformedApply, "fixture-spec-apply", malformedMarkdownPath, 1);
            Assert.That(File.Exists(malformedApplyReport), Is.False);
            Assert.That(Snapshot(project), Is.EqualTo(before));

            var changedMarkdownPath = Path.Combine(scratch, "changed.md");
            File.WriteAllText(changedMarkdownPath, markdown.Replace("# Stock Search", "# Changed Stock Search", StringComparison.Ordinal));
            var changedOutput = Path.Combine(scratch, "changed-rejection.json");
            var changedApply = RunCli("fixture-spec-apply", ["--project", project, "--version", "1.0.0.0", "--markdown", changedMarkdownPath,
                "--spec", specPath, "--context", contextDirectory, "--plan", planPath, "--out", changedOutput]);
            Assert.That(changedApply.ExitCode, Is.EqualTo(2), changedApply.Output);
            Assert.That(ReadDiagnosticCode(changedApply), Is.EqualTo("FIXTURE_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(before));
            Assert.That(File.Exists(changedOutput), Is.False);

            var alteredPlan = plan with { NativeChanges = plan.NativeChanges.Select((change, index) => index == 0
                ? change with { Path = change.Path + ".tampered" } : change).ToArray() };
            SpecJson.Write(planPath, alteredPlan);
            var alteredOutput = Path.Combine(scratch, "altered-rejection.json");
            var alteredApply = RunCli("fixture-spec-apply", [.. planArgs, "--plan", planPath, "--out", alteredOutput]);
            Assert.That(alteredApply.ExitCode, Is.EqualTo(2), alteredApply.Output);
            Assert.That(ReadDiagnosticCode(alteredApply), Is.EqualTo("FIXTURE_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(before));
            Assert.That(File.Exists(alteredOutput), Is.False);

            SpecJson.Write(planPath, plan);
            var insideProjectReport = Path.Combine(project, "rejected-fixture-report.json");
            var insideProjectApply = RunCli("fixture-spec-apply", [.. planArgs, "--plan", planPath, "--out", insideProjectReport]);
            Assert.That(insideProjectApply.ExitCode, Is.EqualTo(2), insideProjectApply.Output);
            Assert.That(ReadDiagnosticCode(insideProjectApply), Is.EqualTo("REPORT_DESTINATION_INVALID"));
            Assert.That(File.Exists(insideProjectReport), Is.False);
            Assert.That(Snapshot(project), Is.EqualTo(before));

            var projectJunction = Path.Combine(scratch, "project-junction");
            var junctionStart = new System.Diagnostics.ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            junctionStart.ArgumentList.Add("/c");
            junctionStart.ArgumentList.Add("mklink");
            junctionStart.ArgumentList.Add("/J");
            junctionStart.ArgumentList.Add(projectJunction);
            junctionStart.ArgumentList.Add(project);
            using (var junctionProcess = System.Diagnostics.Process.Start(junctionStart)!)
            {
                var junctionOutput = junctionProcess.StandardOutput.ReadToEndAsync();
                var junctionError = junctionProcess.StandardError.ReadToEndAsync();
                junctionProcess.WaitForExit();
                Assert.That(junctionProcess.ExitCode, Is.Zero, junctionOutput.Result + junctionError.Result);
            }
            try
            {
                foreach (var command in new[] { "fixture-spec-plan", "fixture-spec-apply" })
                {
                    var nestedReport = Path.Combine(project, "new-report-parent", command, "report.json");
                    var args = new List<string>
                    {
                        "--project", projectJunction, "--version", "1.0.0.0", "--markdown", markdownPath,
                        "--spec", specPath, "--context", contextDirectory, "--out", nestedReport
                    };
                    if (command == "fixture-spec-apply")
                    {
                        args.Insert(args.Count - 2, "--plan");
                        args.Insert(args.Count - 2, planPath);
                    }
                    var rejectedJunction = RunCli(command, args);
                    Assert.That(rejectedJunction.ExitCode, Is.EqualTo(2), rejectedJunction.Output);
                    Assert.That(ReadDiagnosticCode(rejectedJunction), Is.EqualTo("WORKSPACE_LINK_NOT_ALLOWED"));
                    Assert.That(File.Exists(nestedReport), Is.False);
                    Assert.That(Directory.Exists(Path.GetDirectoryName(nestedReport)), Is.False);
                    Assert.That(Snapshot(project), Is.EqualTo(before));
                }
            }
            finally
            {
                if (Directory.Exists(projectJunction)) Directory.Delete(projectJunction);
            }

            var appliedOutput = Path.Combine(scratch, "applied.json");
            var applied = RunCli("fixture-spec-apply", [.. planArgs, "--plan", planPath, "--out", appliedOutput]);
            Assert.That(applied.ExitCode, Is.Zero, applied.Output);
            var inspection = new ProjectInspectionService().Inspect(project, "1.0.0.0");
            Assert.That(inspection.Fixtures.Single(item => item.Id == plan.FixtureId).Cases, Is.Empty);
            var readOutput = Path.Combine(scratch, "readback.json");
            var read = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", plan.FixtureId, "--out", readOutput]);
            Assert.That(read.ExitCode, Is.Zero, read.Output);
            var readback = SpecJson.Read<SpecificationReadback>(readOutput);
            Assert.That(readback.EditableDocument!.SourceText, Is.EqualTo(markdown));
            Assert.That(readback.AppliedSnapshot!.SourceText, Is.EqualTo(markdown));
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False);
    }

    [Test]
    public void CaseSpecificationCliPlansAppliesAndReadsBackInSeparateProcesses()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m2-d3-case-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            var contextDirectory = Path.Combine(scratch, "catalog");
            var catalog = RunCli("catalog", ["--pixel-home", scratch, "--applications", Path.Combine(scratch, "Applications"), "--out", contextDirectory]);
            Assert.That(catalog.ExitCode, Is.Zero, catalog.Output);

            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Case CLI Project", Namespace = "Pixel.Generated.CaseCli", Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.CaseCli; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var project = Path.GetDirectoryName(scaffold.ProjectFile!)!;

            var fixtureMarkdownPath = Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-fixture.enriched.md");
            var fixtureMarkdown = File.ReadAllText(fixtureMarkdownPath);
            var fixtureInput = new AutomationSpec
            {
                Name = "Case CLI Project", Namespace = "Pixel.Generated.CaseCli", Version = "1.0.0.0",
                DataSources = [new DataSourceSpec { Key = "stock-rows", Name = "Stock Search Rows",
                    RowType = "Pixel.Generated.CaseCli.ProcessDataModel",
                    Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }" }],
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [] }]
            };
            var fixturePlanner = new FixtureSpecificationPlanner();
            var fixturePlan = fixturePlanner.Plan(project, "1.0.0.0", fixtureMarkdown, fixtureInput, context, fixtureMarkdownPath);
            fixturePlanner.Apply(project, "1.0.0.0", fixtureMarkdown, fixtureInput, context, fixturePlan, fixtureMarkdownPath);
            var fixtureId = fixturePlan.FixtureId;
            var source = new ProjectInspectionService().Inspect(project, "1.0.0.0").DataSources.Single();

            var caseMarkdownSource = Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-case.enriched.md");
            var caseMarkdown = File.ReadAllText(caseMarkdownSource)
                .Replace("11111111-1111-4111-8111-111111111111", fixtureId, StringComparison.Ordinal)
                .Replace("Stock Search Rows (`22222222-2222-4222-8222-222222222222`)",
                    $"{source.Name} (`{source.Id}`)", StringComparison.Ordinal);
            var caseMarkdownPath = Path.Combine(scratch, "case.enriched.md");
            File.WriteAllText(caseMarkdownPath, caseMarkdown);
            var caseInputPath = Path.Combine(scratch, "case-input.json");
            SpecJson.Write(caseInputPath, new AutomationSpec
            {
                Name = "Case CLI Project", Namespace = "Pixel.Generated.CaseCli", Version = "1.0.0.0",
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec
                {
                    Key = "verify-stock-search", Name = "", DataSource = source.Id, Steps = []
                }] }]
            });
            var before = Snapshot(project);
            var planPath = Path.Combine(scratch, "case-plan.json");
            var commonArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--markdown", caseMarkdownPath, "--spec", caseInputPath, "--context", contextDirectory };
            var planned = RunCli("case-spec-plan", [.. commonArgs, "--out", planPath]);
            Assert.That(planned.ExitCode, Is.Zero, planned.Output);
            var plan = SpecJson.Read<CaseSpecificationPlan>(planPath);
            Assert.That(plan.FixtureId, Is.EqualTo(fixtureId));
            Assert.That(Snapshot(project), Is.EqualTo(before), "Case planning must not alter the native project.");

            var insideProjectReport = Path.Combine(project, "rejected-case-report.json");
            var insideProject = RunCli("case-spec-apply", [.. commonArgs, "--plan", planPath, "--out", insideProjectReport]);
            Assert.That(insideProject.ExitCode, Is.EqualTo(2), insideProject.Output);
            Assert.That(ReadDiagnosticCode(insideProject), Is.EqualTo("REPORT_DESTINATION_INVALID"));
            Assert.That(File.Exists(insideProjectReport), Is.False);
            Assert.That(Snapshot(project), Is.EqualTo(before));

            var alteredPlanPath = Path.Combine(scratch, "altered-case-plan.json");
            SpecJson.Write(alteredPlanPath, plan with { CaseName = plan.CaseName + " altered" });
            var alteredReport = Path.Combine(scratch, "altered-case-report.json");
            var altered = RunCli("case-spec-apply", [.. commonArgs, "--plan", alteredPlanPath, "--out", alteredReport]);
            Assert.That(altered.ExitCode, Is.EqualTo(2), altered.Output);
            Assert.That(ReadDiagnosticCode(altered), Is.EqualTo("CASE_PLAN_MISMATCH"));
            Assert.That(File.Exists(alteredReport), Is.False);
            Assert.That(Snapshot(project), Is.EqualTo(before));

            var appliedReport = Path.Combine(scratch, "applied-case.json");
            var applied = RunCli("case-spec-apply", [.. commonArgs, "--plan", planPath, "--out", appliedReport]);
            Assert.That(applied.ExitCode, Is.Zero, applied.Output);
            var appliedPlan = SpecJson.Read<CaseSpecificationPlan>(appliedReport);
            Assert.That(appliedPlan.CaseId, Is.EqualTo(plan.CaseId));
            var inspection = new ProjectInspectionService().Inspect(project, "1.0.0.0");
            var fixture = inspection.Fixtures.Single(item => item.Id == fixtureId);
            var registeredCase = fixture.Cases.Single(item => item.Id == plan.CaseId);
            Assert.That(registeredCase.FixtureId, Is.EqualTo(fixtureId));
            Assert.That(registeredCase.DataSourceId, Is.EqualTo(source.Id));

            var readbackPath = Path.Combine(scratch, "case-readback.json");
            var readbackResult = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", plan.CaseId, "--out", readbackPath]);
            Assert.That(readbackResult.ExitCode, Is.Zero, readbackResult.Output);
            var readback = SpecJson.Read<SpecificationReadback>(readbackPath);
            Assert.That(readback.EditableDocument!.SourceText, Is.EqualTo(caseMarkdown));
            Assert.That(readback.AppliedSnapshot!.SourceText, Is.EqualTo(caseMarkdown));
            Assert.That(Snapshot(project), Is.Not.EqualTo(before), "Apply should publish the case and both specification documents.");

            (string[] Args, string PlanPath, CaseSpecificationPlan Plan) CreateFreshPlan(string key)
            {
                var freshMarkdownPath = Path.Combine(scratch, key + ".md");
                File.WriteAllText(freshMarkdownPath, caseMarkdown.Replace("verify-stock-search", key, StringComparison.Ordinal));
                var freshInputPath = Path.Combine(scratch, key + ".json");
                SpecJson.Write(freshInputPath, new AutomationSpec
                {
                    Name = "Case CLI Project", Namespace = "Pixel.Generated.CaseCli", Version = "1.0.0.0",
                    Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [new TestSpec
                    {
                        Key = key, Name = "", DataSource = source.Id, Steps = []
                    }] }]
                });
                var args = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                    "--markdown", freshMarkdownPath, "--spec", freshInputPath, "--context", contextDirectory };
                var freshPlanPath = Path.Combine(scratch, key + "-plan.json");
                var freshPlanned = RunCli("case-spec-plan", [.. args, "--out", freshPlanPath]);
                Assert.That(freshPlanned.ExitCode, Is.Zero, freshPlanned.Output);
                var freshPlan = SpecJson.Read<CaseSpecificationPlan>(freshPlanPath);
                Assert.That(freshPlan.FixtureId, Is.EqualTo(fixtureId));
                return (args, freshPlanPath, freshPlan);
            }

            var reportFailurePlan = CreateFreshPlan("verify-stock-search-report-failure");
            var failedReport = Path.Combine(scratch, "report-write-failure.json");
            var reportFailure = RunCli("case-spec-apply", [.. reportFailurePlan.Args, "--plan", reportFailurePlan.PlanPath, "--out", failedReport],
                new Dictionary<string, string> { ["PIXEL_AUTHORING_TEST_FAIL_CASE_REPORT_WRITE"] = "1" });
            Assert.That(reportFailure.ExitCode, Is.EqualTo(1), reportFailure.Output);
            Assert.That(reportFailure.Output, Does.Contain("CASE_APPLIED_REPORT_FAILED"));
            Assert.That(reportFailure.Output, Does.Contain("\"outcome\": " + "\"committed\""));
            Assert.That(reportFailure.Output, Does.Contain(reportFailurePlan.Plan.CaseId));
            Assert.That(reportFailure.Output, Does.Contain(fixtureId));
            Assert.That(reportFailure.Output, Does.Contain("spec-read --project"));
            Assert.That(File.Exists(failedReport), Is.False, "A failed report must not leave a partial report behind.");
            inspection = new ProjectInspectionService().Inspect(project, "1.0.0.0");
            fixture = inspection.Fixtures.Single(item => item.Id == fixtureId);
            registeredCase = fixture.Cases.Single(item => item.Id == reportFailurePlan.Plan.CaseId);
            Assert.That(registeredCase.FixtureId, Is.EqualTo(fixtureId));
            Assert.That(registeredCase.DataSourceId, Is.EqualTo(source.Id));
            var reportFailureReadbackPath = Path.Combine(scratch, "report-failure-readback.json");
            var reportFailureReadback = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", reportFailurePlan.Plan.CaseId, "--out", reportFailureReadbackPath]);
            Assert.That(reportFailureReadback.ExitCode, Is.Zero, reportFailureReadback.Output);
            var reportFailureDocuments = SpecJson.Read<SpecificationReadback>(reportFailureReadbackPath);
            var reportFailureMarkdown = File.ReadAllText(reportFailurePlan.Args[Array.IndexOf(reportFailurePlan.Args, "--markdown") + 1]);
            Assert.That(reportFailureDocuments.EditableDocument!.SourceText, Is.EqualTo(reportFailureMarkdown));
            Assert.That(reportFailureDocuments.AppliedSnapshot!.SourceText, Is.EqualTo(reportFailureMarkdown));

            var stdoutFailurePlan = CreateFreshPlan("verify-stock-search-stdout-failure");
            var completedReportPath = Path.Combine(scratch, "stdout-failure-report.json");
            var stdoutFailure = RunCli("case-spec-apply", [.. stdoutFailurePlan.Args, "--plan", stdoutFailurePlan.PlanPath, "--out", completedReportPath],
                new Dictionary<string, string> { ["PIXEL_AUTHORING_TEST_FAIL_CASE_STDOUT"] = "1" });
            Assert.That(stdoutFailure.ExitCode, Is.EqualTo(1), stdoutFailure.Output);
            Assert.That(stdoutFailure.Output, Does.Contain("CASE_APPLIED_SUMMARY_FAILED"));
            Assert.That(stdoutFailure.Output, Does.Contain("\"outcome\": " + "\"committed\""));
            Assert.That(stdoutFailure.Output, Does.Contain(stdoutFailurePlan.Plan.CaseId));
            Assert.That(File.Exists(completedReportPath), Is.True, "A completed report must survive a console summary failure.");
            var completedPlan = SpecJson.Read<CaseSpecificationPlan>(completedReportPath);
            Assert.That(completedPlan.CaseId, Is.EqualTo(stdoutFailurePlan.Plan.CaseId));
            inspection = new ProjectInspectionService().Inspect(project, "1.0.0.0");
            fixture = inspection.Fixtures.Single(item => item.Id == fixtureId);
            registeredCase = fixture.Cases.Single(item => item.Id == stdoutFailurePlan.Plan.CaseId);
            Assert.That(registeredCase.FixtureId, Is.EqualTo(fixtureId));
            var stdoutReadbackPath = Path.Combine(scratch, "stdout-failure-readback.json");
            var stdoutReadbackResult = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", stdoutFailurePlan.Plan.CaseId, "--out", stdoutReadbackPath]);
            Assert.That(stdoutReadbackResult.ExitCode, Is.Zero, stdoutReadbackResult.Output);
            var stdoutDocuments = SpecJson.Read<SpecificationReadback>(stdoutReadbackPath);
            var stdoutMarkdown = File.ReadAllText(stdoutFailurePlan.Args[Array.IndexOf(stdoutFailurePlan.Args, "--markdown") + 1]);
            Assert.That(stdoutDocuments.EditableDocument!.SourceText, Is.EqualTo(stdoutMarkdown));
            Assert.That(stdoutDocuments.AppliedSnapshot!.SourceText, Is.EqualTo(stdoutMarkdown));
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False, "The invocation-owned E: scratch directory must be removed.");
    }

    [Test]
    public void M2AttachmentCliCompletesSeparateProcessWorkflowAndTracksDesignerChanges()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m2-e3-attachment-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            var application = new ApplicationAuthoringService(Path.Combine(scratch, "Applications"))
                .Ensure(new ApplicationEnsureRequest("stock-portal", "playwright", "Stock Portal", "https://example.test/",
                    "Chrome", ["Search"]));
            var nativeSerializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
            var applicationDescription = nativeSerializer.Deserialize<Pixel.Automation.Core.Models.ApplicationDescription>(application.ApplicationFile);
            var searchScreen = applicationDescription.Screens.Single(screen => screen.ScreenName == "Search");
            var controlIds = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString("D")).ToArray();
            var controlVersion = Version.Parse("9.8.7");
            var controlDescriptions = new List<Pixel.Automation.Core.Controls.ControlDescription>();
            foreach (var (controlId, index) in controlIds.Select((id, index) => (id, index)))
            {
                var name = $"Stock Search Control {index}";
                var identity = new WebControlIdentity
                    { ApplicationId = application.ApplicationId, Name = name, Identifier = $"#stock-search-{index}" };
                var description = new Pixel.Automation.Core.Controls.ControlDescription(identity)
                {
                    ApplicationId = application.ApplicationId, ControlId = controlId, ControlName = name, Version = controlVersion
                };
                var controlPath = Path.Combine(scratch, "Applications", application.ApplicationId, "Controls", controlId,
                    controlVersion.ToString(), controlId + ".dat");
                Directory.CreateDirectory(Path.GetDirectoryName(controlPath)!);
                nativeSerializer.Serialize(controlPath, description);
                searchScreen.AvailableControls.Add(controlId);
                controlDescriptions.Add(description);
            }
            nativeSerializer.Serialize(application.ApplicationFile, applicationDescription);
            context = AuthoringContext.Discover(scratch, Path.Combine(scratch, "Applications"));
            var controlAliases = controlIds.ToDictionary(id => id,
                id => context.Controls.Single(control => control.Id == id).Alias, StringComparer.OrdinalIgnoreCase);

            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "M2 Attachment CLI", Namespace = "Pixel.Generated.M2AttachmentCli", Version = "1.0.0.0",
                Applications = [application.ApplicationId],
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.M2AttachmentCli; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var project = Path.GetDirectoryName(scaffold.ProjectFile!)!;

            var contextDirectory = Path.Combine(scratch, "catalog");
            var catalog = RunCli("catalog", ["--pixel-home", scratch, "--applications", Path.Combine(scratch, "Applications"), "--out", contextDirectory]);
            Assert.That(catalog.ExitCode, Is.Zero, catalog.Output);
            var fixtureMarkdownSource = Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-fixture.enriched.md");
            var fixtureMarkdown = File.ReadAllText(fixtureMarkdownSource);
            var fixtureMarkdownPath = Path.Combine(scratch, "fixture.enriched.md");
            File.WriteAllText(fixtureMarkdownPath, fixtureMarkdown);
            var fixtureInputPath = Path.Combine(scratch, "fixture-input.json");
            SpecJson.Write(fixtureInputPath, new AutomationSpec
            {
                Name = "M2 Attachment CLI", Namespace = "Pixel.Generated.M2AttachmentCli", Version = "1.0.0.0",
                Applications = [application.ApplicationId],
                DataSources = [new DataSourceSpec
                {
                    Key = "stock-rows", Name = "Stock Search Rows", RowType = "Pixel.Generated.M2AttachmentCli.ProcessDataModel",
                    Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }"
                }],
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [] }]
            });
            var fixtureArgs = new[] { "--project", project, "--version", "1.0.0.0", "--markdown", fixtureMarkdownPath,
                "--spec", fixtureInputPath, "--context", contextDirectory };
            var fixturePlanPath = Path.Combine(scratch, "fixture-plan.json");
            var fixturePlanResult = RunCli("fixture-spec-plan", [.. fixtureArgs, "--out", fixturePlanPath]);
            Assert.That(fixturePlanResult.ExitCode, Is.Zero, fixturePlanResult.Output);
            var fixturePlan = SpecJson.Read<FixtureSpecificationPlan>(fixturePlanPath);
            var fixtureReportPath = Path.Combine(scratch, "fixture-applied.json");
            var fixtureApply = RunCli("fixture-spec-apply", [.. fixtureArgs, "--plan", fixturePlanPath, "--out", fixtureReportPath]);
            Assert.That(fixtureApply.ExitCode, Is.Zero, fixtureApply.Output);
            var fixtureId = fixturePlan.FixtureId;
            var source = new ProjectInspectionService().Inspect(project, "1.0.0.0").DataSources.Single();

            string MakeCaseMarkdown(string caseKey)
            {
                var templatePath = Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-case.enriched.md");
                var markdown = File.ReadAllText(templatePath)
                    .Replace("11111111-1111-4111-8111-111111111111", fixtureId, StringComparison.Ordinal)
                    .Replace("Stock Search Rows (`22222222-2222-4222-8222-222222222222`)", $"{source.Name} (`{source.Id}`)", StringComparison.Ordinal)
                    .Replace("33333333-3333-4333-8333-333333333333", application.ApplicationId, StringComparison.Ordinal)
                    .Replace("verify-stock-search", caseKey, StringComparison.Ordinal);
                markdown = markdown.Replace($", illustrative native ID: `{fixtureId}`", "", StringComparison.Ordinal);
                var tableStart = markdown.IndexOf("| Logical key | Label | Used by step keys | Native control ID |", StringComparison.Ordinal);
                Assert.That(tableStart, Is.GreaterThanOrEqualTo(0));
                return markdown[..tableStart] +
                    "| Logical key | Label | Used by step keys | Native control ID |\n| --- | --- | --- | --- |\n" +
                    $"| submit-button | Search button | submit-search | `{controlIds[0]}` |\n" +
                    $"| first-result-ticker | Ticker in the first result | check-ticker | `{controlIds[1]}` |\n" +
                    $"| first-result-link | First result link | open-result | `{controlIds[2]}` |\n";
            }
            AutomationSpec MakeCaseInput(string caseKey)
            {
                var spec = WorkflowPlanCompiler.Compile(new WorkflowPlan
                {
                    Name = "M2 Attachment CLI", Namespace = "Pixel.Generated.M2AttachmentCli", Version = "1.0.0.0",
                    Applications = [application.ApplicationId],
                    Fixtures = [new WorkflowFixturePlan { Key = "stock-search", Tests = [new WorkflowTestPlan
                    {
                        Key = caseKey, Name = "", DataSource = source.Id,
                        Sequences = [new SequencePlan { Key = "search-actions", Name = "Search actions", Application = application.ApplicationId,
                            Actions =
                            [
                                new WorkflowActionPlan { Key = "click-submit", ScenarioStepKey = "submit-search",
                                    Component = typeof(ClickActorComponent).FullName!, Control = controlAliases[controlIds[0]] },
                                new WorkflowActionPlan { Key = "check-ticker", ScenarioStepKey = "check-ticker",
                                    Component = typeof(ClickActorComponent).FullName!, Control = controlAliases[controlIds[1]] },
                                new WorkflowActionPlan { Key = "open-result", ScenarioStepKey = "open-result",
                                    Component = typeof(ClickActorComponent).FullName!, Control = controlAliases[controlIds[2]] }
                            ] }]
                    }] }]
                });
                spec.DataModels.Clear();
                return spec;
            }

            var firstKey = "verify-stock-search-first";
            var firstMarkdown = MakeCaseMarkdown(firstKey);
            var firstMarkdownPath = Path.Combine(scratch, "first-case.md");
            var firstInputPath = Path.Combine(scratch, "first-case.json");
            File.WriteAllText(firstMarkdownPath, firstMarkdown);
            SpecJson.Write(firstInputPath, MakeCaseInput(firstKey));
            var firstCaseArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--markdown", firstMarkdownPath, "--spec", firstInputPath, "--context", contextDirectory };
            var firstPlanPath = Path.Combine(scratch, "first-case-plan.json");
            var firstPlanned = RunCli("case-spec-plan", [.. firstCaseArgs, "--out", firstPlanPath]);
            Assert.That(firstPlanned.ExitCode, Is.Zero, firstPlanned.Output);
            var firstPlan = SpecJson.Read<CaseSpecificationPlan>(firstPlanPath);
            var firstApply = RunCli("case-spec-apply", [.. firstCaseArgs, "--plan", firstPlanPath, "--out", Path.Combine(scratch, "first-case-applied.json")]);
            Assert.That(firstApply.ExitCode, Is.Zero, firstApply.Output);
            var firstAppliedReport = SpecJson.Read<CaseSpecificationPlan>(Path.Combine(scratch, "first-case-applied.json"));
            Assert.That(firstAppliedReport.CaseId, Is.EqualTo(firstPlan.CaseId));

            var fixtureFile = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".fixture");
            var nativeFixture = nativeSerializer.Deserialize<Pixel.Automation.Core.TestData.TestFixture>(fixtureFile);
            string AddManualCase(string name)
            {
                var id = Guid.NewGuid().ToString("D");
                var directory = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, id);
                Directory.CreateDirectory(directory);
                nativeFixture.TestCases.Add(id);
                nativeSerializer.Serialize(Path.Combine(directory, id + ".test"), new Pixel.Automation.Core.TestData.TestCase
                {
                    FixtureId = fixtureId, TestCaseId = id, DisplayName = name, Order = nativeFixture.TestCases.Count,
                    IsMuted = false, TestDataId = source.Id, ScriptFile = $"TestCases/{fixtureId}/{id}/{id}.csx"
                });
                File.WriteAllText(Path.Combine(directory, id + ".csx"), "");
                // A case created in Designer retains TestCaseEntity's type tag until
                // it is opened for editing, when Designer changes the tag to its ID.
                nativeSerializer.Serialize(Path.Combine(directory, id + ".proc"), new Pixel.Automation.Core.Entity(name, "TestCase"));
                nativeSerializer.Serialize(fixtureFile, nativeFixture);
                return id;
            }
            var attachCaseId = AddManualCase("Manual attachment target");
            var staleCaseId = AddManualCase("Manual stale target");

            var staleKey = "verify-stock-search-stale-target";
            var staleMarkdownPath = Path.Combine(scratch, "stale-target.md");
            var staleInputPath = Path.Combine(scratch, "stale-target.json");
            File.WriteAllText(staleMarkdownPath, MakeCaseMarkdown(staleKey));
            SpecJson.Write(staleInputPath, MakeCaseInput(staleKey));
            var staleArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", staleCaseId, "--markdown", staleMarkdownPath, "--spec", staleInputPath, "--context", contextDirectory };
            var stalePlanPath = Path.Combine(scratch, "stale-attachment-plan.json");
            var stalePlanResult = RunCli("case-attach-plan", [.. staleArgs, "--out", stalePlanPath]);
            Assert.That(stalePlanResult.ExitCode, Is.Zero, stalePlanResult.Output);
            var staleApproval = SpecJson.Read<CaseSpecificationAttachmentPlan>(stalePlanPath);
            var staleMetadataPath = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, staleCaseId, staleCaseId + ".test");
            var staleMetadata = nativeSerializer.Deserialize<Pixel.Automation.Core.TestData.TestCase>(staleMetadataPath);
            staleMetadata.DisplayName = "Designer changed stale target";
            nativeSerializer.Serialize(staleMetadataPath, staleMetadata);
            var beforeStaleApply = Snapshot(project);
            var staleReportPath = Path.Combine(scratch, "stale-attachment-report.json");
            var staleApply = RunCli("case-attach-apply", [.. staleArgs, "--plan", stalePlanPath, "--out", staleReportPath]);
            Assert.That(staleApply.ExitCode, Is.EqualTo(2), staleApply.Output);
            Assert.That(ReadDiagnosticCode(staleApply), Is.EqualTo("CASE_ATTACHMENT_PLAN_MISMATCH"));
            Assert.That(File.Exists(staleReportPath), Is.False);
            Assert.That(Snapshot(project), Is.EqualTo(beforeStaleApply), "Stale attachment approval must leave the post-edit project unchanged.");

            var caseKey = "verify-stock-search-attachment";
            var caseMarkdownPath = Path.Combine(scratch, "attachment.md");
            var caseInputPath = Path.Combine(scratch, "attachment.json");
            var caseMarkdown = MakeCaseMarkdown(caseKey);
            File.WriteAllText(caseMarkdownPath, caseMarkdown);
            SpecJson.Write(caseInputPath, MakeCaseInput(caseKey));
            var attachArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", attachCaseId, "--markdown", caseMarkdownPath, "--spec", caseInputPath, "--context", contextDirectory };
            var attachmentPlanPath = Path.Combine(scratch, "attachment-plan.json");
            var attachPlanned = RunCli("case-attach-plan", [.. attachArgs, "--out", attachmentPlanPath]);
            Assert.That(attachPlanned.ExitCode, Is.Zero, attachPlanned.Output);
            var attachmentPlan = SpecJson.Read<CaseSpecificationAttachmentPlan>(attachmentPlanPath);
            Assert.That(attachmentPlan.FixtureId, Is.EqualTo(fixtureId));
            Assert.That(attachmentPlan.CaseId, Is.EqualTo(attachCaseId));
            var attachmentReportPath = Path.Combine(scratch, "attachment-applied.json");
            var attachApplied = RunCli("case-attach-apply", [.. attachArgs, "--plan", attachmentPlanPath, "--out", attachmentReportPath]);
            Assert.That(attachApplied.ExitCode, Is.Zero, attachApplied.Output);
            var attachmentReport = SpecJson.Read<CaseSpecificationAttachmentPlan>(attachmentReportPath);
            Assert.That(attachmentReport.CaseId, Is.EqualTo(attachCaseId), "Apply must preserve the manually created native case ID.");
            var attachmentReadPath = Path.Combine(scratch, "attachment-readback.json");
            var attachmentRead = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", attachCaseId, "--out", attachmentReadPath]);
            Assert.That(attachmentRead.ExitCode, Is.Zero, attachmentRead.Output);
            var attachmentDocs = SpecJson.Read<SpecificationReadback>(attachmentReadPath);
            Assert.That(attachmentDocs.EditableDocument!.SourceText, Is.EqualTo(caseMarkdown));
            Assert.That(attachmentDocs.AppliedSnapshot!.SourceText, Is.EqualTo(caseMarkdown));
            Assert.That(attachmentDocs.EditableDocument.Draft.SpecificationKey, Is.EqualTo(caseKey));

            // Retry the stale target with its newly reviewed approval. Its report
            // intentionally fails after commit to exercise D3's committed diagnostic.
            var refreshedStalePlanPath = Path.Combine(scratch, "refreshed-stale-plan.json");
            var refreshedStalePlanResult = RunCli("case-attach-plan", [.. staleArgs, "--out", refreshedStalePlanPath]);
            Assert.That(refreshedStalePlanResult.ExitCode, Is.Zero, refreshedStalePlanResult.Output);
            var refreshedStalePlan = SpecJson.Read<CaseSpecificationAttachmentPlan>(refreshedStalePlanPath);
            var failedAttachmentReport = Path.Combine(scratch, "attachment-report-failure.json");
            var committedReportFailure = RunCli("case-attach-apply", [.. staleArgs, "--plan", refreshedStalePlanPath, "--out", failedAttachmentReport],
                new Dictionary<string, string> { ["PIXEL_AUTHORING_TEST_FAIL_ATTACHMENT_REPORT_WRITE"] = "1" });
            Assert.That(committedReportFailure.ExitCode, Is.EqualTo(1), committedReportFailure.Output);
            Assert.That(committedReportFailure.Output, Does.Contain("CASE_ATTACHMENT_APPLIED_REPORT_FAILED").And.Contain("committed")
                .And.Contain(staleCaseId).And.Contain(fixtureId).And.Contain("spec-read --project"));
            Assert.That(File.Exists(failedAttachmentReport), Is.False);

            var metadataPath = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, attachCaseId, attachCaseId + ".test");
            var designerRename = nativeSerializer.Deserialize<Pixel.Automation.Core.TestData.TestCase>(metadataPath);
            designerRename.DisplayName = "Designer renamed attached case";
            nativeSerializer.Serialize(metadataPath, designerRename);
            var editablePaths = new[] { firstPlan.EditableMarkdownPath, attachmentPlan.EditableMarkdownPath };
            var appliedPaths = new[] { firstPlan.AppliedSnapshotPath, attachmentPlan.AppliedSnapshotPath };
            var markdownBeforeCaptureRename = editablePaths.Concat(appliedPaths).ToDictionary(path => path,
                path => File.ReadAllBytes(Path.Combine(project, path.Replace('/', Path.DirectorySeparatorChar))), StringComparer.Ordinal);
            var renamedReadPath = Path.Combine(scratch, "designer-renamed-readback.json");
            var renamedRead = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", attachCaseId, "--out", renamedReadPath]);
            Assert.That(renamedRead.ExitCode, Is.Zero, renamedRead.Output);
            var renamedDocs = SpecJson.Read<SpecificationReadback>(renamedReadPath);
            Assert.That(renamedDocs.EditableDocument!.Draft.SpecificationKey, Is.EqualTo(caseKey));
            Assert.That(renamedDocs.EditableDocument!.SourceText, Is.EqualTo(caseMarkdown));
            var renamedCaseInspectionPath = Path.Combine(scratch, "designer-renamed-inspection.json");
            var renamedCaseInspectionResult = RunCli("project-inspect", ["--project", project, "--version", "1.0.0.0", "--out", renamedCaseInspectionPath]);
            Assert.That(renamedCaseInspectionResult.ExitCode, Is.Zero, renamedCaseInspectionResult.Output);
            var renamedCaseInspection = SpecJson.Read<ProjectInspection>(renamedCaseInspectionPath).Fixtures.Single(item => item.Id == fixtureId)
                .Cases.Single(item => item.Id == attachCaseId);
            Assert.That(renamedCaseInspection.Name, Is.EqualTo("Designer renamed attached case"),
                "Designer rename must preserve the native case ID used by spec-read.");

            var captureV2 = Version.Parse("10.2");
            controlDescriptions[0].ControlName = "Search submit action renamed by Designer";
            controlDescriptions[0].Version = captureV2;
            var renamedCapture = Path.Combine(scratch, "Applications", application.ApplicationId, "Controls", controlIds[0],
                captureV2.ToString(), controlIds[0] + ".dat");
            Directory.CreateDirectory(Path.GetDirectoryName(renamedCapture)!);
            nativeSerializer.Serialize(renamedCapture, controlDescriptions[0]);
            var referencesPath = Path.Combine(project, "1.0.0.0", "References.ref");
            var references = nativeSerializer.Deserialize<Pixel.Automation.Core.Models.ProjectReferences>(referencesPath);
            var centralPin = references.ControlReferences.Single(reference => reference.ApplicationId == application.ApplicationId && reference.ControlId == controlIds[0]);
            centralPin.Version = captureV2;
            nativeSerializer.Serialize(referencesPath, references);
            var inspectionReportPath = Path.Combine(scratch, "post-rename-inspection.json");
            var inspected = RunCli("project-inspect", ["--project", project, "--version", "1.0.0.0", "--out", inspectionReportPath]);
            Assert.That(inspected.ExitCode, Is.Zero, inspected.Output);
            var inspection = SpecJson.Read<ProjectInspection>(inspectionReportPath);
            Assert.That(inspection.ControlPins.Single(pin => pin.ControlId == controlIds[0]).Version, Is.EqualTo(captureV2.ToString()));
            var inspectedFixture = inspection.Fixtures.Single(item => item.Id == fixtureId);
            foreach (var caseId in new[] { firstPlan.CaseId, attachCaseId })
            {
                var inspectedCase = inspectedFixture.Cases.Single(item => item.Id == caseId);
                Assert.That(inspectedCase.Controls.Select(control => control.ControlId), Does.Contain(controlIds[0]));
                Assert.That(inspectedCase.Controls.Single(control => control.ControlId == controlIds[0]).Version, Is.EqualTo(captureV2.ToString()));
            }
            foreach (var (path, bytes) in markdownBeforeCaptureRename)
                Assert.That(File.ReadAllBytes(Path.Combine(project, path.Replace('/', Path.DirectorySeparatorChar))),
                    Is.EqualTo(bytes), $"Capture rename must not rewrite '{path}'.");
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False, "The invocation-owned E: scratch directory must be removed.");
    }

    [Test]
    public void PlansEmptyFixtureDeterministicallyAndHashesExactReviewedMarkdownWithoutWritingProject()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m2-c1-fixture-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            var projectOutput = Path.Combine(scratch, "fixture-plan-seed");
            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Fixture Plan Project",
                Namespace = "Pixel.Generated.FixturePlan",
                Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.FixturePlan; public class ProcessDataModel {}" }
            }, context, projectOutput);
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var projectDirectory = Path.GetDirectoryName(scaffold.ProjectFile!)!;
            var before = Snapshot(projectDirectory);

            var markdownPath = Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-fixture.enriched.md");
            var markdown = File.ReadAllText(markdownPath);
            var nativeInput = new AutomationSpec
            {
                Name = "Fixture Plan Project",
                Namespace = "Pixel.Generated.FixturePlan",
                Version = "1.0.0.0",
                Fixtures = [new FixtureSpec { Key = "stock-search", Name = "", Tests = [] }]
            };

            var planner = new FixtureSpecificationPlanner();
            var first = planner.Plan(projectDirectory, "1.0.0.0", markdown, nativeInput, context, markdownPath);
            var repeated = planner.Plan(projectDirectory, "1.0.0.0", markdown, nativeInput, context, markdownPath);
            Assert.That(repeated with { NativeChanges = first.NativeChanges }, Is.EqualTo(first),
                "Identical inputs must produce the same scalar plan fields.");
            Assert.That(repeated.NativeChanges, Is.EqualTo(first.NativeChanges), "Native file operations must also be identical.");
            Assert.That(first.ProjectDirectory, Is.EqualTo(projectDirectory));
            Assert.That(first.ProjectId, Is.EqualTo(Path.GetFileName(projectDirectory)));
            Assert.That(first.Version, Is.EqualTo("1.0.0.0"));
            Assert.That(first.BaseRevision, Is.Not.Empty);
            Assert.That(first.NativeRequestHash, Is.Not.Empty);
            Assert.That(Guid.TryParseExact(first.FixtureId, "D", out _), Is.True);
            Assert.That(first.FixtureName, Is.EqualTo("Stock Search"));
            Assert.That(first.MarkdownDigest, Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(markdown)))));
            Assert.That(first.NativeChanges.Any(change => change.Path ==
                $"1.0.0.0/TestCases/{first.FixtureId}/{first.FixtureId}.fixture" && change.Operation == "add"), Is.True);
            Assert.That(first.EditableMarkdownPath, Is.EqualTo($"1.0.0.0/Specifications/Fixtures/{first.FixtureId}/editable.md"));
            Assert.That(first.AppliedSnapshotPath, Is.EqualTo($"1.0.0.0/Specifications/Fixtures/{first.FixtureId}/applied.md"));

            var malformedApproval = first with { NativeChanges = null! };
            var malformedError = Assert.Throws<AuthoringException>(() =>
                planner.Apply(projectDirectory, "1.0.0.0", markdown, nativeInput, context, malformedApproval, markdownPath));
            Assert.That(malformedError!.Diagnostic.Code, Is.EqualTo("FIXTURE_PLAN_MISMATCH"));
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(before), "Malformed approvals must not write project files.");

            var changedPathApproval = first with
            {
                NativeChanges = first.NativeChanges.Select((change, index) => index == 0
                    ? change with { Path = change.Path + ".altered" } : change).ToArray()
            };
            var changedPathError = Assert.Throws<AuthoringException>(() =>
                planner.Apply(projectDirectory, "1.0.0.0", markdown, nativeInput, context, changedPathApproval, markdownPath));
            Assert.That(changedPathError!.Diagnostic.Code, Is.EqualTo("FIXTURE_PLAN_MISMATCH"));
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(before), "Altered paths must not write project files.");

            var changedOperationApproval = first with
            {
                NativeChanges = first.NativeChanges.Select((change, index) => index == 0
                    ? change with { Operation = change.Operation == "add" ? "update" : "add" } : change).ToArray()
            };
            var changedOperationError = Assert.Throws<AuthoringException>(() =>
                planner.Apply(projectDirectory, "1.0.0.0", markdown, nativeInput, context, changedOperationApproval, markdownPath));
            Assert.That(changedOperationError!.Diagnostic.Code, Is.EqualTo("FIXTURE_PLAN_MISMATCH"));
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(before), "Altered operations must not write project files.");

            var changedMarkdown = markdown.Replace("# Stock Search", "# Revised Stock Search", StringComparison.Ordinal);
            var changed = planner.Plan(projectDirectory, "1.0.0.0", changedMarkdown, nativeInput, context, markdownPath);
            Assert.That(changed.MarkdownDigest, Is.Not.EqualTo(first.MarkdownDigest));
            Assert.That(changed.FixtureId, Is.EqualTo(first.FixtureId));
            Assert.That(changed.FixtureName, Is.EqualTo("Revised Stock Search"));

            var changedInitialization = new AutomationSpec
            {
                Name = nativeInput.Name,
                Namespace = nativeInput.Namespace,
                Version = nativeInput.Version,
                Fixtures = [new FixtureSpec
                {
                    Key = "stock-search", Name = "", Initialization = "int fixtureState = 1;", Tests = []
                }]
            };
            var implementationChanged = planner.Plan(projectDirectory, "1.0.0.0", markdown, changedInitialization, context, markdownPath);
            Assert.That(implementationChanged.NativeRequestHash, Is.Not.EqualTo(first.NativeRequestHash));
            Assert.That(implementationChanged.MarkdownDigest, Is.EqualTo(first.MarkdownDigest));
            Assert.That(implementationChanged.FixtureId, Is.EqualTo(first.FixtureId));
            Assert.That(implementationChanged.BaseRevision, Is.EqualTo(first.BaseRevision));
            Assert.That(implementationChanged.NativeChanges, Is.EqualTo(first.NativeChanges));

            var withCase = new AutomationSpec
            {
                Name = nativeInput.Name,
                Namespace = nativeInput.Namespace,
                Version = nativeInput.Version,
                Fixtures = [new FixtureSpec
                {
                    Key = "stock-search", Name = "", Tests = [new TestSpec { Key = "case-one", Name = "Case one" }]
                }]
            };
            var caseError = Assert.Throws<AuthoringException>(() =>
                planner.Plan(projectDirectory, "1.0.0.0", markdown, withCase, context, markdownPath));
            Assert.That(caseError!.Diagnostic.Code, Is.EqualTo("FIXTURE_PLAN_CASES_UNSUPPORTED"));

            var caseMarkdown = File.ReadAllText(Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-case.enriched.md"));
            var kindError = Assert.Throws<AuthoringException>(() =>
                planner.Plan(projectDirectory, "1.0.0.0", caseMarkdown, nativeInput, context, "stock-search-case.enriched.md"));
            Assert.That(kindError!.Diagnostic.Code, Is.EqualTo("SPEC_FIXTURE_REQUIRED"));

            var emptyFixture = new AutomationSpec
            {
                Name = nativeInput.Name,
                Namespace = nativeInput.Namespace,
                Version = nativeInput.Version,
                Fixtures = [new FixtureSpec { Key = "ordinary-append", Name = "Ordinary append", Tests = [] }]
            };
            var appendPlanner = new ProjectAppendService();
            var noCaseNewError = Assert.Throws<AuthoringException>(() =>
                appendPlanner.Plan(projectDirectory, "1.0.0.0", null, emptyFixture, context));
            Assert.That(noCaseNewError!.Diagnostic.Code, Is.EqualTo("APPEND_SHAPE"));

            var existingProjectOutput = Path.Combine(scratch, "existing-fixture-seed");
            var existingProjectSpec = new AutomationSpec
            {
                Name = "Existing Fixture Project",
                Namespace = "Pixel.Generated.ExistingFixture",
                Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.ExistingFixture; public class ProcessDataModel {}" },
                Fixtures = [new FixtureSpec
                {
                    Key = "existing-fixture",
                    Name = "Existing fixture",
                    Tests = [new TestSpec { Key = "existing-case", Name = "Existing case", DataSource = "empty", Steps = [] }]
                }]
            };
            var existingExport = new ProjectExporter().Export(existingProjectSpec, context, existingProjectOutput);
            Assert.That(existingExport.Success, Is.True, string.Join(Environment.NewLine, existingExport.Diagnostics));
            var existingProjectDirectory = Path.GetDirectoryName(existingExport.ProjectFile!)!;
            var existingFixtureId = new ProjectInspectionService().Inspect(existingProjectDirectory, "1.0.0.0").Fixtures.Single().Id;
            var noCaseExistingError = Assert.Throws<AuthoringException>(() =>
                appendPlanner.Plan(existingProjectDirectory, "1.0.0.0", existingFixtureId, emptyFixture, context));
            Assert.That(noCaseExistingError!.Diagnostic.Code, Is.EqualTo("APPEND_SHAPE"));

            Assert.That(Snapshot(projectDirectory), Is.EqualTo(before), "Planning must not publish native project changes.");
            Assert.That(Directory.Exists(Path.Combine(projectDirectory, "1.0.0.0", "TestCases", first.FixtureId)), Is.False);

            var markdownMismatch = Assert.Throws<AuthoringException>(() =>
                new FixtureSpecificationPlanner().Apply(projectDirectory, "1.0.0.0", changedMarkdown, nativeInput, context, first, markdownPath));
            Assert.That(markdownMismatch!.Diagnostic.Code, Is.EqualTo("FIXTURE_PLAN_MISMATCH"));
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(before));
            var nativeMismatch = Assert.Throws<AuthoringException>(() =>
                new FixtureSpecificationPlanner().Apply(projectDirectory, "1.0.0.0", markdown, changedInitialization, context, first, markdownPath));
            Assert.That(nativeMismatch!.Diagnostic.Code, Is.EqualTo("FIXTURE_PLAN_MISMATCH"));
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(before));

            var staleMarker = Path.Combine(projectDirectory, "1.0.0.0", "unrelated-native-edit.marker");
            File.WriteAllText(staleMarker, "changed after plan");
            var afterUnrelatedEdit = Snapshot(projectDirectory);
            var staleError = Assert.Throws<AuthoringException>(() =>
                new FixtureSpecificationPlanner().Apply(projectDirectory, "1.0.0.0", markdown, nativeInput, context, first, markdownPath));
            Assert.That(staleError!.Diagnostic.Code, Is.EqualTo("FIXTURE_PLAN_MISMATCH"));
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(afterUnrelatedEdit), "A stale approval must preserve the post-edit project.");
            File.Delete(staleMarker);
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(before));

            var editableDestination = Path.Combine(projectDirectory, first.EditableMarkdownPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(editableDestination)!);
            const string occupiedFileText = "keep existing editable destination";
            File.WriteAllText(editableDestination, occupiedFileText);
            var afterOccupiedFile = Snapshot(projectDirectory);
            var fileOccupiedPlan = planner.Plan(projectDirectory, "1.0.0.0", markdown, nativeInput, context, markdownPath);
            var filePublicationCalls = 0;
            var fileDestinationError = Assert.Throws<AuthoringException>(() =>
                new FixtureSpecificationPlanner().ApplyWithPublicationHook(projectDirectory, "1.0.0.0", markdown, nativeInput, context,
                    fileOccupiedPlan, _ => filePublicationCalls++, markdownPath));
            Assert.That(fileDestinationError!.Diagnostic.Code, Is.EqualTo("SPEC_DESTINATION_EXISTS"));
            Assert.That(filePublicationCalls, Is.Zero);
            Assert.That(File.ReadAllText(editableDestination), Is.EqualTo(occupiedFileText));
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(afterOccupiedFile));
            File.Delete(editableDestination);
            RemoveEmptySpecificationDirectories(Path.GetDirectoryName(editableDestination)!);

            var appliedDestination = Path.Combine(projectDirectory, first.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(appliedDestination);
            const string occupiedDirectoryFile = "keep.txt";
            const string occupiedDirectoryText = "keep existing directory content";
            File.WriteAllText(Path.Combine(appliedDestination, occupiedDirectoryFile), occupiedDirectoryText);
            var afterOccupiedDirectory = Snapshot(projectDirectory);
            var directoryOccupiedPlan = planner.Plan(projectDirectory, "1.0.0.0", markdown, nativeInput, context, markdownPath);
            var directoryPublicationCalls = 0;
            var directoryDestinationError = Assert.Throws<AuthoringException>(() =>
                new FixtureSpecificationPlanner().ApplyWithPublicationHook(projectDirectory, "1.0.0.0", markdown, nativeInput, context,
                    directoryOccupiedPlan, _ => directoryPublicationCalls++, markdownPath));
            Assert.That(directoryDestinationError!.Diagnostic.Code, Is.EqualTo("SPEC_DESTINATION_EXISTS"));
            Assert.That(directoryPublicationCalls, Is.Zero);
            Assert.That(File.ReadAllText(Path.Combine(appliedDestination, occupiedDirectoryFile)), Is.EqualTo(occupiedDirectoryText));
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(afterOccupiedDirectory));
            Assert.That(Directory.GetFileSystemEntries(appliedDestination).Select(Path.GetFileName), Is.EqualTo(new[] { occupiedDirectoryFile }));
            Directory.Delete(appliedDestination, recursive: true);
            RemoveEmptySpecificationDirectories(Path.GetDirectoryName(appliedDestination)!);
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(before));

            var publicationObserved = false;
            var transactionRoot = Path.Combine(projectDirectory, ProjectWriteTransaction.DirectoryName);
            var journalPath = Path.Combine(transactionRoot, "journal.json");
            var interrupted = Assert.Throws<AuthoringException>(() =>
                new FixtureSpecificationPlanner().ApplyWithPublicationHook(projectDirectory, "1.0.0.0",
                    markdown, nativeInput, context, first, count =>
                    {
                        var fixtureDirectory = Path.Combine(projectDirectory, "1.0.0.0", "TestCases", first.FixtureId);
                        var fixtureRegistered = new ProjectInspectionService().Inspect(projectDirectory, "1.0.0.0")
                            .Fixtures.Any(fixture => fixture.Id == first.FixtureId);
                        if (File.Exists(Path.Combine(projectDirectory, first.EditableMarkdownPath.Replace('/', Path.DirectorySeparatorChar))) &&
                            File.Exists(Path.Combine(projectDirectory, first.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar))) &&
                            Directory.Exists(fixtureDirectory) && fixtureRegistered && File.Exists(journalPath))
                        {
                            publicationObserved = true;
                            throw new IOException("Injected fixture publication failure after all documents and native fixture were published");
                        }
                    }, markdownPath));
            Assert.That(interrupted!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"));
            Assert.That(publicationObserved, Is.True, "The failure hook must run after both Markdown documents and the fixture are live.");
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(before));
            Assert.That(File.Exists(Path.Combine(projectDirectory, first.EditableMarkdownPath.Replace('/', Path.DirectorySeparatorChar))), Is.False);
            Assert.That(File.Exists(Path.Combine(projectDirectory, first.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar))), Is.False);
            Assert.That(Directory.Exists(Path.Combine(projectDirectory, "1.0.0.0", "Specifications")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(projectDirectory, "1.0.0.0", "TestCases", first.FixtureId)), Is.False);
            Assert.That(File.Exists(journalPath), Is.False);
            Assert.That(Directory.Exists(transactionRoot), Is.False);

            var applyingPlanner = new FixtureSpecificationPlanner();
            var applied = applyingPlanner.Apply(projectDirectory, "1.0.0.0", markdown, nativeInput, context, first, markdownPath);
            Assert.That(applied with { NativeChanges = first.NativeChanges }, Is.EqualTo(first));
            Assert.That(applied.NativeChanges, Is.EqualTo(first.NativeChanges));
            var readback = new SpecificationStore().ReadFixture(projectDirectory, "1.0.0.0", first.FixtureId);
            Assert.That(readback.EditableDocument!.SourceText, Is.EqualTo(markdown));
            Assert.That(readback.AppliedSnapshot!.SourceText, Is.EqualTo(markdown));
            Assert.That(readback.SnapshotStatus, Is.EqualTo(AppliedSpecificationSnapshotStatus.Available));
            Assert.That(new ProjectInspectionService().Inspect(projectDirectory, "1.0.0.0")
                .Fixtures.Single(fixture => fixture.Id == first.FixtureId).Cases, Is.Empty);
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False, "The invocation-owned E: scratch directory must be removed.");
    }

    private static AuthoringContext CreateContext(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Applications"));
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
        Copy(Directory.GetFiles(AppContext.BaseDirectory, "Microsoft.Playwright.dll").Single(),
            "plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll");
        foreach (var assembly in new[] { "Pixel.Automation.IO.Components.dll", "Pixel.Automation.Scripting.Components.dll" })
            Copy(Directory.GetFiles(AppContext.BaseDirectory, assembly).Single(), "runtime/" + assembly);
        File.WriteAllText(Path.Combine(root, "appsettings.json"),
            """{"applicationSettings":{"applicationDirectory":"Applications","defaultEditorReferences":["refs/System.Runtime.dll"],"defaultCodeReferences":["refs/Pixel.Automation.Core.dll"],"defaultScriptReferences":["plugins/Pixel.Automation.Web.Playwright.Components/Pixel.Automation.Web.Playwright.Components.dll","plugins/Pixel.Automation.Web.Playwright.Components/Microsoft.Playwright.dll"]}}""");
        return AuthoringContext.Discover(root, Path.Combine(root, "Applications"));
    }

    private sealed record SnapshotEntry(bool IsDirectory, string? Hash);

    private static SortedDictionary<string, SnapshotEntry> Snapshot(string directory)
    {
        var result = new SortedDictionary<string, SnapshotEntry>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.TryPop(out var current))
        {
            foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
            {
                var relative = Path.GetRelativePath(directory, entry.FullName);
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    result.Add(relative, new SnapshotEntry(true, null));
                    pending.Push(entry.FullName);
                }
                else
                {
                    result.Add(relative, new SnapshotEntry(false,
                        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(entry.FullName)))));
                }
            }
        }
        return result;
    }

    private static void RemoveEmptySpecificationDirectories(string directory)
    {
        var specificationRoot = Path.GetFullPath(Path.Combine(directory, "..", ".."));
        var current = new DirectoryInfo(Path.GetFullPath(directory));
        while (current.Exists && (string.Equals(current.FullName, specificationRoot, StringComparison.OrdinalIgnoreCase) ||
               current.FullName.StartsWith(specificationRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) &&
               !current.EnumerateFileSystemInfos().Any())
        {
            var reachedRoot = string.Equals(current.FullName, specificationRoot, StringComparison.OrdinalIgnoreCase);
            current.Delete();
            if (reachedRoot) break;
            current = current.Parent!;
        }
    }

    private static (int ExitCode, string Output) RunCli(string command, IEnumerable<string> options,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Pixel.Automation.Authoring.Cli.dll"));
        start.ArgumentList.Add(command);
        foreach (var option in options) start.ArgumentList.Add(option);
        if (environment is not null)
            foreach (var (key, value) in environment) start.Environment[key] = value;
        using var process = System.Diagnostics.Process.Start(start)!;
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

    private static string ReadDiagnosticCode((int ExitCode, string Output) result)
    {
        using var document = System.Text.Json.JsonDocument.Parse(result.Output);
        return document.RootElement.GetProperty("code").GetString()!;
    }

    private static void AssertSpecificationDiagnostic((int ExitCode, string Output) result, string stage, string file, int line)
    {
        Assert.That(result.ExitCode, Is.EqualTo(2), result.Output);
        using var document = System.Text.Json.JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        Assert.That(root.GetProperty("code").GetString(), Is.EqualTo("SPECIFICATION_INVALID"));
        Assert.That(root.GetProperty("stage").GetString(), Is.EqualTo(stage));
        Assert.That(root.GetProperty("file").GetString(), Is.EqualTo(file));
        Assert.That(root.GetProperty("line").GetInt32(), Is.EqualTo(line));
    }
}
