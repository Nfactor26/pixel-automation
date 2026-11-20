using System.Runtime.InteropServices;
using System.Net.Sockets;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core.Components.Decisions;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Scripting.Components;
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
            var fixtureMarkdown = EmptyLifecycleFixtureMarkdown("stock-search");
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
            var fixtureMarkdown = EmptyLifecycleFixtureMarkdown("stock-search", applicationId);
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
                            ..(omitScenarioStepKeys ? Array.Empty<WorkflowActionPlan>() : [new WorkflowActionPlan
                            {
                                Key = "implementation-if-parent", ScenarioStepKey = "submit-search",
                                Component = typeof(IfEntity).FullName!, Control = controlAliases[controlIds[0]],
                                Scripts = new Dictionary<string, string>(StringComparer.Ordinal)
                                {
                                    ["ScriptFile"] = "return true;"
                                },
                                Slots = new Dictionary<string, List<WorkflowActionPlan>>(StringComparer.Ordinal)
                                {
                                    ["Then"] = [new WorkflowActionPlan
                                    {
                                        Key = "implementation-then-child", ScenarioStepKey = "open-result",
                                        Component = typeof(ExecuteAsyncScriptActorComponent).FullName!,
                                        ScriptBody = "await System.Threading.Tasks.Task.CompletedTask;"
                                    }]
                                }
                            }]),
                            new WorkflowActionPlan
                            {
                                Key = omitScenarioStepKeys ? "check-ticker" : "implementation-z-action",
                                ScenarioStepKey = omitScenarioStepKeys ? null : "check-ticker",
                                Component = typeof(ClickActorComponent).FullName!,
                                ControlPath = [new ControlSpec
                                {
                                    Resource = controlAliases[controlIds[1]],
                                    Arguments = new Dictionary<string, ArgumentSpec>(StringComparer.Ordinal)
                                    {
                                        ["SearchRoot"] = new() { Mode = "script", TemplateBody = "return null;" }
                                    }
                                }]
                            },
                            new WorkflowActionPlan { Key = omitScenarioStepKeys ? "open-result" : "implementation-open", ScenarioStepKey = omitScenarioStepKeys ? null : "open-result", Component = typeof(ClickActorComponent).FullName!, Control = controlAliases[controlIds[2]] },
                            ..(omitScenarioStepKeys ? Array.Empty<WorkflowActionPlan>() : [new WorkflowActionPlan
                            {
                                Key = "implementation-a-action", ScenarioStepKey = "check-ticker",
                                Component = typeof(ClickActorComponent).FullName!, Control = controlAliases[controlIds[1]]
                            }])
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
            Assert.That(compiledActions, Has.Count.EqualTo(5));
            Assert.That(compiledActions.Select(step => step.Key), Is.EqualTo(new[]
                { "implementation-submit", "implementation-if-parent", "implementation-z-action", "implementation-open", "implementation-a-action" }));
            Assert.That(compiledActions.Select(step => step.ScenarioStepKey), Is.EqualTo(new[]
                { "submit-search", "submit-search", "check-ticker", "open-result", "check-ticker" }));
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
            var validControlIds = compiledActions.Where(step => step.Control is not null).Select(step => context.Control(step.Control!).Id).Order(StringComparer.Ordinal).ToArray();
            var wrongControlIds = wrongScenarioInput.Fixtures[0].Tests[0].Steps[0].Slots["Children"]
                .Where(step => step.Control is not null).Select(step => context.Control(step.Control!).Id).Order(StringComparer.Ordinal).ToArray();
            Assert.That(wrongControlIds, Is.EqualTo(validControlIds), "The incorrect association must keep the same stable control IDs.");
            var wrongAssociation = Assert.Throws<AuthoringException>(() => planner.PlanAttachCase(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, caseMarkdown, wrongScenarioInput, context, caseMarkdownSource));
            Assert.That(wrongAssociation!.Diagnostic.Code, Is.EqualTo("CASE_CONTROL_BINDING_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(before), "An incorrect scenario-step association must leave the project unchanged.");

            var approved = planner.PlanAttachCase(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                caseMarkdown, nativeCaseInput, context, caseMarkdownSource);
            var baselineDestination = Path.Combine(project, "1.0.0.0", "Specifications", "Fixtures", firstFixturePlan.FixtureId,
                "Cases", emptyCaseId, "workflow-baseline.json");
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
            Assert.That(File.Exists(baselineDestination), Is.False, "A stale attachment must not publish a baseline.");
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
                    if (processChanged && bothDocumentsChanged && File.Exists(baselineDestination))
                    {
                        observedAllAttachmentWrites = true;
                        throw new IOException("Injected attachment interruption after case process and both Markdown writes");
                    }
                }, caseMarkdownSource));
            Assert.That(interrupted!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"), interrupted.Message);
            Assert.That(observedAllAttachmentWrites, Is.True,
                "The injected interruption must happen only after the case .proc and both Markdown documents have changed.");
            Assert.That(Snapshot(project), Is.EqualTo(before), "An interrupted attachment must roll back native and Markdown writes.");
            Assert.That(File.Exists(baselineDestination), Is.False, "An interrupted attachment must leave no baseline.");
            Assert.That(SHA256.HashData(File.ReadAllBytes(caseProcessPath)), Is.EqualTo(priorProcessHash));
            Assert.That(File.ReadAllText(originalEditable), Is.EqualTo("prior editable document"));
            Assert.That(File.ReadAllText(originalApplied), Is.EqualTo("prior applied document"));

            // A newer version for an unpinned identity-only binding appearing after the
            // initial apply validation must be detected at the publication boundary.
            var identityWorkflow = JsonSerializer.Deserialize<AutomationSpec>(SpecJson.Serialize(nativeCaseInput), SpecJson.Options)!;
            var identityBinding = $"{applicationId}/{controlIds[1]}";
            void MakeIdentityOnly(IEnumerable<StepSpec> steps)
            {
                foreach (var step in steps)
                {
                    if (step.Control is not null && context.Control(step.Control).Id == controlIds[1])
                    {
                        step.Control = identityBinding;
                        step.ControlVersion = null;
                    }
                    foreach (var controlPath in step.ControlPath)
                    {
                        if (context.Control(controlPath.Resource).Id == controlIds[1])
                        {
                            controlPath.Resource = identityBinding;
                            controlPath.Version = null;
                        }
                    }
                    MakeIdentityOnly(step.Slots.Values.SelectMany(slot => slot));
                }
            }
            MakeIdentityOnly(identityWorkflow.Fixtures.SelectMany(fixture => fixture.Tests.SelectMany(test => test.Steps)));
            var identityApproval = planner.PlanAttachCase(project, "1.0.0.0", firstFixturePlan.FixtureId,
                emptyCaseId, caseMarkdown, identityWorkflow, context, caseMarkdownSource);
            var identityEvidence = identityApproval.SelectedControlCaptures!.Single(item => item.ControlId == controlIds[1]);
            Assert.That(identityEvidence.Disposition, Is.EqualTo("proposed pin"));
            var identityEvidencePath = context.Controls.Single(item => item.ApplicationId == identityEvidence.ApplicationId &&
                item.Id == identityEvidence.ControlId && item.Version == identityEvidence.Version).File;
            var newerCaptureDirectory = Path.Combine(scratch, "Applications", applicationId, "Controls", controlIds[1], "9.8.8");
            var newerCapturePath = Path.Combine(newerCaptureDirectory, controlIds[1] + ".dat");
            var newerCaptureAdded = false;
            var lateCaptureChange = Assert.Throws<AuthoringException>(() => planner.ApplyAttachCaseWithPublicationHook(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, caseMarkdown, identityWorkflow, context,
                identityApproval, _ => throw new AssertionException("Publication must not start after a late capture change."),
                caseMarkdownSource, _ =>
                {
                    Directory.CreateDirectory(newerCaptureDirectory);
                    var newerCapture = captureSerializer.Deserialize<Pixel.Automation.Core.Controls.ControlDescription>(identityEvidencePath);
                    newerCapture.Version = Version.Parse("9.8.8");
                    captureSerializer.Serialize(newerCapturePath, newerCapture);
                    newerCaptureAdded = true;
                }));
            Assert.That(newerCaptureAdded, Is.True, "The newer selected capture must be introduced after initial apply validation and staging.");
            Assert.That(lateCaptureChange!.Diagnostic.Code, Is.EqualTo("CONTROL_CAPTURE_CHANGED"), lateCaptureChange.Message);
            Assert.That(Snapshot(project), Is.EqualTo(before), "A capture change at the publication boundary must leave every native project file byte-for-byte unchanged.");
            if (Directory.Exists(newerCaptureDirectory)) Directory.Delete(newerCaptureDirectory, recursive: true);

            var invalidOwnershipPublishCalls = 0;
            var invalidOwnership = Assert.Throws<AuthoringException>(() => planner.ApplyAttachCaseWithPublicationHook(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, caseMarkdown, nativeCaseInput, context, approved,
                _ => invalidOwnershipPublishCalls++, caseMarkdownSource,
                stagedBaseline =>
                {
                    var parentIndex = stagedBaseline.Steps.FindIndex(step => step.ProvenanceKey.EndsWith("implementation-if-parent", StringComparison.Ordinal));
                    var childIndex = stagedBaseline.Steps.FindIndex(step => step.ProvenanceKey.EndsWith("implementation-then-child", StringComparison.Ordinal));
                    var parentWrapper = stagedBaseline.Steps[parentIndex].OwnedComponents.Single(component => component.OwnershipKind == "control-wrapper");
                    stagedBaseline.Steps[childIndex] = stagedBaseline.Steps[childIndex] with
                    {
                        OwnedComponents = [.. stagedBaseline.Steps[childIndex].OwnedComponents,
                            parentWrapper with { OwnerProvenanceKey = stagedBaseline.Steps[childIndex].ProvenanceKey }]
                    };
                }));
            Assert.That(invalidOwnership!.Diagnostic.Code, Is.EqualTo("CASE_BASELINE_COMPONENT_OWNERSHIP_INVALID"));
            Assert.That(invalidOwnershipPublishCalls, Is.Zero, "An invalid captured baseline must fail before publication begins.");
            Assert.That(Snapshot(project), Is.EqualTo(before), "Invalid staged baseline ownership must leave the project unchanged.");
            Assert.That(File.Exists(baselineDestination), Is.False);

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
            var captured = new SpecificationStore().ReadCaseWorkflowBaseline(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId);
            Assert.That(captured.Status, Is.EqualTo(CaseWorkflowBaselineStatus.Available));
            var capturedBaseline = captured.Baseline!;
            var editPlanner = new CaseEditPlanner();
            const string revisedStepText = "Verify the first result ticker matches the requested symbol.";
            var revisedFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + revisedStepText)));
            var revisedMarkdown = caseMarkdown
                .Replace("Check that the ticker displayed in the first result equals the row's `Ticker`.",
                    revisedStepText, StringComparison.Ordinal)
                .Replace("sha256:e66478636d809824eb26f36ff9f50870889be57c504caec9db3f20e6c6565a8b", revisedFingerprint, StringComparison.Ordinal)
                .Replace("| check-ticker | Text of `first-result-ticker` | equals | Row field `Ticker` |",
                    "| check-ticker | Text of `first-result-ticker` | equals | Literal: \"ACME\" |", StringComparison.Ordinal);
            var editSnapshot = Snapshot(project);
            var proposedEditWorkflow = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(nativeCaseInput))!;
            proposedEditWorkflow.Fixtures[0].Tests[0].Steps[0].Slots["Children"]
                .Single(step => step.Key == "implementation-z-action").Name = "Revised checker action";
            var editPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedMarkdown, proposedEditWorkflow, context);
            var selectedEditCapture = editPlan.SelectedControlCaptures!.First();
            var selectedEditCapturePath = context.Controls.Single(control => control.ApplicationId == selectedEditCapture.ApplicationId &&
                control.Id == selectedEditCapture.ControlId && control.Version == selectedEditCapture.Version).File;
            var selectedEditCaptureBytes = File.ReadAllBytes(selectedEditCapturePath);
            File.AppendAllText(selectedEditCapturePath, "\n ");
            var changedEditCaptureSnapshot = Snapshot(project);
            var changedEditCapture = Assert.Throws<AuthoringException>(() => editPlanner.Apply(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, revisedMarkdown, proposedEditWorkflow, context, editPlan));
            Assert.That(changedEditCapture!.Diagnostic.Code, Is.EqualTo("CONTROL_CAPTURE_CHANGED"));
            Assert.That(Snapshot(project), Is.EqualTo(changedEditCaptureSnapshot), "A changed selected capture must reject scoped apply without native project writes.");
            File.WriteAllBytes(selectedEditCapturePath, selectedEditCaptureBytes);
            Assert.That(editPlan.BaseRevision, Is.Not.Empty);
            Assert.That(editPlan.ChangedStepKey, Is.EqualTo("check-ticker"));
            Assert.That(editPlan.NativeTargetIds, Is.Not.Empty);
            Assert.That(editPlan.ProposedSteps, Has.Count.EqualTo(2));
            Assert.That(editPlan.ResolvedControlPins.All(pin => pin.ProposedVersion ==
                context.Controls.Single(control => control.Id == pin.ControlId).Version.ToString()), Is.True,
                "Reviewed control pins must come from the compiled staged workflow.");
            Assert.That(editPlan.OldChecks.Single().ExpectedKind, Is.EqualTo(DraftExpectedKind.RowField));
            Assert.That(editPlan.NewChecks.Single().Literal!.Value.GetString(), Is.EqualTo("ACME"));
            Assert.That(editPlan.ConflictStatus, Is.EqualTo("clear"));
            Assert.That(editPlan.StagedNativeProcessJson, Does.Contain("Revised checker action"),
                "Planning must compile and stage the actual native state replacement.");
            Assert.That(editPlan.PreservedNativeComponentIds, Is.Not.Empty,
                "Unmapped and out-of-scope native components are retained outside the scoped write set.");
            Assert.That(Snapshot(project), Is.EqualTo(editSnapshot), "Successful edit planning must be read-only.");

            // A live edit to an unmapped native component is outside this step's ownership and remains preserved.
            var processFile = Path.Combine(versionRoot, "TestCases", firstFixturePlan.FixtureId, emptyCaseId, emptyCaseId + ".proc");
            var originalProcess = File.ReadAllBytes(processFile);
            var liveTree = System.Text.Json.Nodes.JsonNode.Parse(originalProcess)!;
            var ownedComponentIds = capturedBaseline.Steps.SelectMany(step => step.OwnedComponents)
                .Select(component => component.NativeComponentId).ToHashSet(StringComparer.Ordinal);
            var unmappedId = editPlan.PreservedNativeComponentIds.First(id => !ownedComponentIds.Contains(id));
            var unmappedNode = FindNode(liveTree, unmappedId)!;
            unmappedNode["DesignerOnlyValue"] = "keep this edit";
            var unrelatedMappedId = capturedBaseline.Steps.Single(step => step.ProvenanceKey.EndsWith("implementation-open", StringComparison.Ordinal)).NativeComponentId;
            FindNode(liveTree, unrelatedMappedId)!["DesignerOnlyValue"] = "keep unrelated mapped edit";
            File.WriteAllText(processFile, liveTree.ToJsonString());
            var unrelatedEditSnapshot = Snapshot(project);
            var preservedPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedMarkdown, proposedEditWorkflow, context);
            Assert.That(preservedPlan.ConflictStatus, Is.EqualTo("clear"));
            Assert.That(preservedPlan.PreservedNativeComponentIds, Does.Contain(unmappedId));
            Assert.That(preservedPlan.PreservedNativeComponentContent[unmappedId], Does.Contain("keep this edit"),
                "The proposal carries the current unrelated component bytes through unchanged.");
            Assert.That(preservedPlan.StagedNativeProcessJson, Does.Contain(unmappedId).And.Contain("keep this edit"),
                "The actual merged staged process retains the unrelated Designer component edit.");
            Assert.That(preservedPlan.StagedNativeProcessJson, Does.Contain(unrelatedMappedId).And.Contain("keep unrelated mapped edit"),
                "The actual merged staged process retains an unrelated edit to another mapped step.");
            var stagedOtherEvidence = preservedPlan.StagedBaseline.Steps.Where(step => step.SpecStepKey == "open-result").ToArray();
            Assert.That(stagedOtherEvidence.SelectMany(step => step.OwnedComponents).All(component => !component.NativeContentJson.Contains("keep unrelated mapped edit", StringComparison.Ordinal)), Is.True,
                "Unreviewed Designer state is not adopted into another step's approved baseline evidence.");
            Assert.That(stagedOtherEvidence.SelectMany(step => step.OwnedComponents).SelectMany(component => component.ReferencedScripts),
                Is.EqualTo(capturedBaseline.Steps.Where(step => step.SpecStepKey == "open-result").SelectMany(step => step.OwnedComponents).SelectMany(component => component.ReferencedScripts)),
                "Other steps retain their previously approved script evidence.");
            Assert.That(preservedPlan.StagedBaseline.AppliedMarkdownSha256,
                Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revisedMarkdown)))),
                "The staged baseline advances to the exact revised approved Markdown bytes.");
            Assert.That(Snapshot(project), Is.EqualTo(unrelatedEditSnapshot), "Planning around an unrelated Designer edit must be read-only.");

            // Simulate publishing this plan's approved snapshot, then verify the preserved Designer edit is still drift for that step.
            var editablePathForSimulation = Path.Combine(project, preservedPlan.ProposedWrites.Single(change => change.Path.EndsWith("/editable.md", StringComparison.Ordinal)).Path.Replace('/', Path.DirectorySeparatorChar));
            var appliedPathForSimulation = Path.Combine(project, preservedPlan.ProposedWrites.Single(change => change.Path.EndsWith("/applied.md", StringComparison.Ordinal)).Path.Replace('/', Path.DirectorySeparatorChar));
            var baselinePathForSimulation = Path.Combine(project, preservedPlan.ProposedWrites.Single(change => change.Path.EndsWith("/workflow-baseline.json", StringComparison.Ordinal)).Path.Replace('/', Path.DirectorySeparatorChar));
            var originalEditableForSimulation = File.ReadAllBytes(editablePathForSimulation);
            var originalAppliedForSimulation = File.ReadAllBytes(appliedPathForSimulation);
            var originalBaselineForSimulation = File.ReadAllBytes(baselinePathForSimulation);
            File.WriteAllText(processFile, preservedPlan.StagedNativeProcessJson);
            File.WriteAllText(editablePathForSimulation, revisedMarkdown);
            File.WriteAllText(appliedPathForSimulation, revisedMarkdown);
            SpecJson.Write(baselinePathForSimulation, preservedPlan.StagedBaseline);
            const string revisedOpenText = "Open the first matching result.";
            var revisedOpenFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + revisedOpenText)));
            var revisedOpenMarkdown = revisedMarkdown.Replace("Open the first result.", revisedOpenText, StringComparison.Ordinal)
                .Replace("sha256:180b9a3d989e3ad1201fde4890adc69cc2f02179f55f3dcb00e14ad62950835c", revisedOpenFingerprint, StringComparison.Ordinal);
            var revisedOpenWorkflow = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(proposedEditWorkflow))!;
            revisedOpenWorkflow.Fixtures[0].Tests[0].Steps[0].Slots["Children"]
                .Single(step => step.Key == "implementation-open").Name = "Revised open action";
            var driftSnapshot = Snapshot(project);
            var driftPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedOpenMarkdown, revisedOpenWorkflow, context);
            Assert.That(driftPlan.ChangedStepKey, Is.EqualTo("open-result"));
            Assert.That(driftPlan.ConflictStatus, Is.EqualTo("conflict"));
            Assert.That(driftPlan.ConflictDetail, Does.Contain("open-result").And.Contain("keep unrelated mapped edit"));
            Assert.That(Snapshot(project), Is.EqualTo(driftSnapshot), "Drift planning must not write the project.");
            File.WriteAllBytes(processFile, originalProcess);
            File.WriteAllBytes(editablePathForSimulation, originalEditableForSimulation);
            File.WriteAllBytes(appliedPathForSimulation, originalAppliedForSimulation);
            File.WriteAllBytes(baselinePathForSimulation, originalBaselineForSimulation);

            // The same edit on an owned component is an explicit, attributable overlap conflict.
            var targetId = editPlan.NativeTargetIds.First(id => ownedComponentIds.Contains(id));
            var targetTree = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(processFile))!;
            FindNode(targetTree, targetId)!["DesignerOnlyValue"] = "conflicting edit";
            File.WriteAllText(processFile, targetTree.ToJsonString());
            var conflictSnapshot = Snapshot(project);
            var conflictPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedMarkdown, proposedEditWorkflow, context);
            Assert.That(conflictPlan.ConflictStatus, Is.EqualTo("conflict"));
            Assert.That(conflictPlan.ConflictDetail, Does.Contain("check-ticker").And.Contain("Baseline:").And.Contain("Live:"));
            Assert.That(Snapshot(project), Is.EqualTo(conflictSnapshot), "Conflicting edit planning must be read-only.");
            File.WriteAllBytes(processFile, originalProcess);

            var ownedScript = capturedBaseline.Steps.Where(step => step.SpecStepKey == "check-ticker")
                .SelectMany(step => step.OwnedComponents).SelectMany(component => component.ReferencedScripts).First();
            var ownedScriptPath = Path.Combine(versionRoot, ownedScript.VersionRelativePath.Replace('/', Path.DirectorySeparatorChar));
            var originalScript = File.ReadAllBytes(ownedScriptPath);
            File.WriteAllText(ownedScriptPath, "// Designer changed only the owned script\nreturn null;");
            var scriptEditSnapshot = Snapshot(project);
            var scriptConflict = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedMarkdown, proposedEditWorkflow, context);
            Assert.That(scriptConflict.ConflictStatus, Is.EqualTo("conflict"));
            Assert.That(scriptConflict.ConflictDetail, Does.Contain("scripts differ").And.Contain("Baseline:").And.Contain("Live:"));
            Assert.That(Snapshot(project), Is.EqualTo(scriptEditSnapshot), "Script-conflict planning must leave the live project unchanged.");
            File.WriteAllBytes(ownedScriptPath, originalScript);

            // Replacing the mapped If keeps the separately mapped Then child byte-for-byte in the staged process.
            const string revisedSubmitText = "Submit the symbol lookup.";
            var submitFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + revisedSubmitText)));
            var revisedSubmitMarkdown = caseMarkdown
                .Replace("Submit the search.", revisedSubmitText, StringComparison.Ordinal)
                .Replace("sha256:4528a2b12b3949e152f4105dada898966502c3b43cb85193e85c1e5d33a18874", submitFingerprint, StringComparison.Ordinal);
            var beforeParentEdit = Snapshot(project);
            var proposedParentWorkflow = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(nativeCaseInput))!;
            proposedParentWorkflow.Fixtures[0].Tests[0].Steps[0].Slots["Children"]
                .Single(step => step.Key == "implementation-if-parent").Name = "Revised conditional";
            var parentEditPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedSubmitMarkdown, proposedParentWorkflow, context);
            Assert.That(parentEditPlan.ChangedStepKey, Is.EqualTo("submit-search"));
            Assert.That(parentEditPlan.ConflictStatus, Is.EqualTo("clear"));
            using var parentStagedTree = JsonDocument.Parse(parentEditPlan.StagedNativeProcessJson);
            using var parentLiveTree = JsonDocument.Parse(originalProcess);
            var childId = capturedBaseline.Steps.Single(step => step.ProvenanceKey.EndsWith("implementation-then-child", StringComparison.Ordinal)).NativeComponentId;
            Assert.That(FindJson(parentStagedTree.RootElement, childId).GetRawText(), Is.EqualTo(FindJson(parentLiveTree.RootElement, childId).GetRawText()),
                "Editing a mapped parent must retain its separately mapped child native state.");
            Assert.That(Snapshot(project), Is.EqualTo(beforeParentEdit), "Parent-edit planning must leave the project unchanged.");

            // Editing a Then action is a content-only edit; generated placeholder IDs may differ, but live slot IDs stay intact.
            const string revisedThenText = "Run the approved result action.";
            var revisedThenFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + revisedThenText)));
            var revisedThenMarkdown = caseMarkdown.Replace("Open the first result.", revisedThenText, StringComparison.Ordinal)
                .Replace("sha256:180b9a3d989e3ad1201fde4890adc69cc2f02179f55f3dcb00e14ad62950835c", revisedThenFingerprint, StringComparison.Ordinal);
            var proposedThenWorkflow = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(nativeCaseInput))!;
            FindSpecStep(proposedThenWorkflow.Fixtures[0].Tests[0].Steps, "implementation-then-child").Name = "Revised Then action";
            var ifId = capturedBaseline.Steps.Single(step => step.ProvenanceKey.EndsWith("implementation-if-parent", StringComparison.Ordinal)).NativeComponentId;
            var thenSlotId = FindNode(System.Text.Json.Nodes.JsonNode.Parse(originalProcess)!, ifId)!["Components"]!.AsArray()
                .Single(slot => slot?["Name"]?.GetValue<string>() == "Then")!["Id"]!.GetValue<string>();
            var beforeThenEdit = Snapshot(project);
            var thenPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedThenMarkdown, proposedThenWorkflow, context);
            Assert.That(thenPlan.ChangedStepKey, Is.EqualTo("open-result"));
            Assert.That(thenPlan.ConflictStatus, Is.EqualTo("clear"));
            Assert.That(thenPlan.StagedNativeProcessJson, Does.Contain("Revised Then action").And.Contain(thenSlotId),
                "A content-only Then edit stages successfully and retains the live slot ID.");
            Assert.That(Snapshot(project), Is.EqualTo(beforeThenEdit));

            // Moving or removing the live target from Then is an overlap, not a staging error.
            var movedTree = System.Text.Json.Nodes.JsonNode.Parse(originalProcess)!;
            var movedIf = FindNode(movedTree, ifId)!;
            var movedSlots = movedIf["Components"]!.AsArray();
            var movedThen = movedSlots.Single(slot => slot?["Name"]?.GetValue<string>() == "Then")!["Components"]!.AsArray();
            var movedElse = movedSlots.Single(slot => slot?["Name"]?.GetValue<string>() == "Else")!["Components"]!.AsArray();
            var childNativeId = capturedBaseline.Steps.Single(step => step.ProvenanceKey.EndsWith("implementation-then-child", StringComparison.Ordinal)).NativeComponentId;
            var movedChild = movedThen.Single(node => node?["Id"]?.GetValue<string>() == childNativeId);
            movedThen.Remove(movedChild);
            movedElse.Add(movedChild);
            File.WriteAllText(processFile, movedTree.ToJsonString());
            var moveSnapshot = Snapshot(project);
            var movedTarget = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedThenMarkdown, proposedThenWorkflow, context);
            Assert.That(movedTarget.ConflictStatus, Is.EqualTo("conflict"));
            Assert.That(movedTarget.ConflictDetail, Does.Contain("open-result").And.Contain("Then").And.Contain("Else"));
            Assert.That(Snapshot(project), Is.EqualTo(moveSnapshot));

            var removedTree = System.Text.Json.Nodes.JsonNode.Parse(originalProcess)!;
            var removedIf = FindNode(removedTree, ifId)!;
            var removedThen = removedIf["Components"]!.AsArray().Single(slot => slot?["Name"]?.GetValue<string>() == "Then")!["Components"]!.AsArray();
            removedThen.RemoveAll(node => node?["Id"]?.GetValue<string>() == childNativeId);
            File.WriteAllText(processFile, removedTree.ToJsonString());
            var removalSnapshot = Snapshot(project);
            var removedTarget = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedThenMarkdown, proposedThenWorkflow, context);
            Assert.That(removedTarget.ConflictStatus, Is.EqualTo("conflict"));
            Assert.That(removedTarget.ConflictDetail, Does.Contain("open-result").And.Contain(childNativeId).And.Contain("missing"));
            Assert.That(Snapshot(project), Is.EqualTo(removalSnapshot));
            File.WriteAllBytes(processFile, originalProcess);

            var extraActionWorkflow = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(proposedEditWorkflow))!;
            extraActionWorkflow.Fixtures[0].Tests[0].Steps[0].Slots["Children"].Add(new StepSpec
            {
                Key = "unapproved-extra-script", Component = typeof(ExecuteAsyncScriptActorComponent).FullName!,
                Scripts = new(StringComparer.Ordinal) { ["ScriptFile"] = "await System.Threading.Tasks.Task.CompletedTask;" }
            });
            var extraActionSnapshot = Snapshot(project);
            var extraAction = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, revisedMarkdown, extraActionWorkflow, context));
            Assert.That(extraAction!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_OUTSIDE_STEP_CHANGE"));
            Assert.That(extraAction.Message, Does.Contain("unapproved-extra-script"));
            Assert.That(Snapshot(project), Is.EqualTo(extraActionSnapshot), "Out-of-scope action rejection must not leak files or alter the project.");

            var alternateSourceMarkdown = revisedMarkdown.Replace(source.Id, Guid.NewGuid().ToString("D"), StringComparison.Ordinal);
            var sourceMismatchSnapshot = Snapshot(project);
            var sourceMismatch = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, alternateSourceMarkdown, proposedEditWorkflow, context));
            Assert.That(sourceMismatch!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_DATA_SOURCE_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(sourceMismatchSnapshot));

            var bindingMismatchMarkdown = revisedMarkdown.Replace(controlIds[1], controlIds[3], StringComparison.Ordinal);
            var bindingMismatchSnapshot = Snapshot(project);
            var bindingMismatch = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, bindingMismatchMarkdown, proposedEditWorkflow, context));
            Assert.That(bindingMismatch!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_CONTROL_BINDING_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(bindingMismatchSnapshot));

            var applicationMismatchMarkdown = revisedMarkdown.Replace(applicationId,
                Guid.NewGuid().ToString("D"), StringComparison.Ordinal);
            var appMismatchSnapshot = Snapshot(project);
            var applicationMismatch = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, applicationMismatchMarkdown, proposedEditWorkflow, context));
            Assert.That(applicationMismatch!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_CONTROL_BINDING_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(appMismatchSnapshot));

            var workflowSourceMismatch = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(proposedEditWorkflow))!;
            workflowSourceMismatch.Fixtures[0].Tests[0].DataSource = Guid.NewGuid().ToString("D");
            var workflowSourceSnapshot = Snapshot(project);
            var workflowSourceError = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, revisedMarkdown, workflowSourceMismatch, context));
            Assert.That(workflowSourceError!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_DATA_SOURCE_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(workflowSourceSnapshot));

            var retaggedMarkdown = revisedMarkdown.Replace("check-ticker", "retagged-check", StringComparison.Ordinal);
            var retagSnapshot = Snapshot(project);
            var retagged = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, retaggedMarkdown, proposedEditWorkflow, context));
            Assert.That(retagged!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_STEP_ORDER_OR_SCOPE_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(retagSnapshot));

            var reorderedMarkdown = revisedMarkdown
                .Replace("1. Enter the row's `Ticker` in the stock search box.\n2. Submit the search.",
                    "1. Submit the search.\n2. Enter the row's `Ticker` in the stock search box.", StringComparison.Ordinal)
                .Replace("| enter-ticker | case, step 1 |", "| enter-ticker | case, step 2 |", StringComparison.Ordinal)
                .Replace("| submit-search | case, step 2 |", "| submit-search | case, step 1 |", StringComparison.Ordinal);
            var reorderSnapshot = Snapshot(project);
            var reordered = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, reorderedMarkdown, proposedEditWorkflow, context));
            Assert.That(reordered!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_STEP_ORDER_OR_SCOPE_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(reorderSnapshot));

            const string outsideStepText = "Submit the search quickly.";
            var outsideStepFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + outsideStepText)));
            var outsideStepMarkdown = revisedMarkdown.Replace("Submit the search.", outsideStepText, StringComparison.Ordinal)
                .Replace("sha256:4528a2b12b3949e152f4105dada898966502c3b43cb85193e85c1e5d33a18874", outsideStepFingerprint, StringComparison.Ordinal);
            var outsideSnapshot = Snapshot(project);
            var outsideChange = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, outsideStepMarkdown, proposedEditWorkflow, context));
            Assert.That(outsideChange!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_STEP_MATCH_AMBIGUOUS"));
            Assert.That(Snapshot(project), Is.EqualTo(outsideSnapshot));

            var baselinePathForEdit = Path.Combine(project, "1.0.0.0", "Specifications", "Fixtures", firstFixturePlan.FixtureId,
                "Cases", emptyCaseId, "workflow-baseline.json");
            var savedBaseline = File.ReadAllBytes(baselinePathForEdit);
            File.Delete(baselinePathForEdit);
            var missingBaselineSnapshot = Snapshot(project);
            var missingBaseline = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, revisedMarkdown, nativeCaseInput, context));
            Assert.That(missingBaseline!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_BASELINE_MISSING"));
            Assert.That(Snapshot(project), Is.EqualTo(missingBaselineSnapshot), "Missing-baseline planning must be read-only.");
            File.WriteAllBytes(baselinePathForEdit, savedBaseline);

            var baselineJson = System.Text.Json.Nodes.JsonNode.Parse(savedBaseline)!;
            var firstOwned = baselineJson["steps"]![0]!["ownedComponents"]![0]!.DeepClone();
            ((System.Text.Json.Nodes.JsonArray)baselineJson["steps"]![0]!["ownedComponents"]!).Add(firstOwned);
            File.WriteAllText(baselinePathForEdit, baselineJson.ToJsonString());
            var ambiguousOwnershipSnapshot = Snapshot(project);
            var ambiguousOwnership = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, revisedMarkdown, nativeCaseInput, context));
            Assert.That(ambiguousOwnership!.Diagnostic.Code, Is.EqualTo("CASE_BASELINE_COMPONENT_OWNERSHIP_INVALID"));
            Assert.That(Snapshot(project), Is.EqualTo(ambiguousOwnershipSnapshot), "Ambiguous-ownership planning must be read-only.");
            File.WriteAllBytes(baselinePathForEdit, savedBaseline);

            static System.Text.Json.Nodes.JsonNode? FindNode(System.Text.Json.Nodes.JsonNode? node, string id)
            {
                if (node is System.Text.Json.Nodes.JsonObject obj)
                {
                    if (obj["Id"]?.GetValue<string>() == id) return obj;
                    foreach (var child in obj.Select(pair => pair.Value))
                        if (FindNode(child, id) is { } found) return found;
                }
                else if (node is System.Text.Json.Nodes.JsonArray array)
                    foreach (var child in array)
                        if (FindNode(child, id) is { } found) return found;
                return null;
            }
            static string? FindUnownedComponentId(System.Text.Json.Nodes.JsonNode? node, IReadOnlySet<string> ownedIds)
            {
                if (node is System.Text.Json.Nodes.JsonObject obj)
                {
                    if (obj["Id"] is System.Text.Json.Nodes.JsonValue idValue && idValue.TryGetValue<string>(out var id) &&
                        !ownedIds.Contains(id) && !(obj["$type"]?.GetValue<string>() ?? "").Contains("PlaceHolderEntity", StringComparison.Ordinal))
                        return id;
                    foreach (var child in obj.Select(pair => pair.Value))
                        if (FindUnownedComponentId(child, ownedIds) is { } found) return found;
                }
                else if (node is System.Text.Json.Nodes.JsonArray array)
                    foreach (var child in array)
                        if (FindUnownedComponentId(child, ownedIds) is { } found) return found;
                return null;
            }
            static JsonElement FindJson(JsonElement node, string id)
            {
                if (node.ValueKind == JsonValueKind.Object)
                {
                    if (node.TryGetProperty("Id", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() == id) return node;
                    foreach (var property in node.EnumerateObject())
                    { var found = FindJsonOrDefault(property.Value, id); if (found.ValueKind != JsonValueKind.Undefined) return found; }
                }
                else if (node.ValueKind == JsonValueKind.Array)
                    foreach (var item in node.EnumerateArray()) { var found = FindJsonOrDefault(item, id); if (found.ValueKind != JsonValueKind.Undefined) return found; }
                return default;
            }
            static JsonElement FindJsonOrDefault(JsonElement node, string id) => FindJson(node, id);
            static StepSpec FindSpecStep(IEnumerable<StepSpec> steps, string key)
            {
                foreach (var step in steps)
                {
                    if (step.Key == key) return step;
                    foreach (var children in step.Slots.Values)
                    {
                        try { return FindSpecStep(children, key); }
                        catch (InvalidOperationException) { }
                    }
                }
                throw new InvalidOperationException($"Step '{key}' was not found.");
            }
            static SortedDictionary<string, string> SnapshotSiblingCases(string projectRoot, string version, string fixture,
                params string[] caseIds)
            {
                var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var caseId in caseIds)
                foreach (var root in new[]
                         {
                             Path.Combine(projectRoot, version, "TestCases", fixture, caseId),
                             Path.Combine(projectRoot, version, "Specifications", "Fixtures", fixture, "Cases", caseId)
                         })
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var path in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                        result[Path.GetRelativePath(projectRoot, path).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                }
                return result;
            }
            var mappedCheckSteps = capturedBaseline.Steps.Where(step => step.SpecStepKey == "check-ticker")
                .OrderBy(step => step.ComponentOrder).ToArray();
            Assert.That(mappedCheckSteps, Has.Length.EqualTo(2));
            Assert.That(mappedCheckSteps[0].ProvenanceKey, Does.EndWith("implementation-z-action"));
            Assert.That(mappedCheckSteps[1].ProvenanceKey, Does.EndWith("implementation-a-action"));
            Assert.That(mappedCheckSteps.Select(step => step.ComponentOrder), Is.EqualTo(new[] { 0, 1 }));
            Assert.That(mappedCheckSteps.Select(step => step.Order), Is.EqualTo(mappedCheckSteps.Select(step =>
                step.OwnedComponents.Single(component => component.OwnershipKind == "action").ProcessOrder)),
                "The actor's local ProcessOrder remains separate from cross-parent ComponentOrder.");
            var mappedAction = mappedCheckSteps.Single(step => step.ProvenanceKey.EndsWith("implementation-z-action", StringComparison.Ordinal));
            var controlWrapper = mappedAction.OwnedComponents.Single(component => component.OwnershipKind == "control-wrapper");
            Assert.That(mappedAction.OwnedComponents.Select(component => component.NativeComponentId),
                Does.Not.Contain(controlWrapper.ParentComponentId), "The shared sequence parent is not owned by this action.");
            Assert.That(controlWrapper.NativeComponentType, Does.Contain("WebControlEntity"));
            Assert.That(controlWrapper.NativeContentJson, Does.Contain("ControlId"));
            Assert.That(controlWrapper.NativeContentJson, Does.Contain(controlIds[1]));
            Assert.That(controlWrapper.NativeContentJson, Does.Contain("SearchRoot"));
            using var savedControl = JsonDocument.Parse(controlWrapper.NativeContentJson);
            var savedSearchRoot = savedControl.RootElement.GetProperty("SearchRoot");
            Assert.That(savedSearchRoot.GetProperty("Mode").GetInt32(), Is.EqualTo((int)Pixel.Automation.Core.Arguments.ArgumentMode.Scripted));
            Assert.That(savedSearchRoot.GetProperty("ScriptFile").GetString(), Is.Not.Null);
            var capturedScript = controlWrapper.ReferencedScripts.Single();
            Assert.That(capturedScript.VersionRelativePath, Does.EndWith(".csx"));
            Assert.That(savedSearchRoot.GetProperty("ScriptFile").GetString()!.Replace('\\', '/'), Is.EqualTo(capturedScript.VersionRelativePath));
            var capturedScriptPath = Path.Combine(project, "1.0.0.0", capturedScript.VersionRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.That(capturedScript.Sha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(capturedScriptPath)))));
            var conditionalParent = capturedBaseline.Steps.Single(step => step.ProvenanceKey.EndsWith("implementation-if-parent", StringComparison.Ordinal));
            var nestedChild = capturedBaseline.Steps.Single(step => step.ProvenanceKey.EndsWith("implementation-then-child", StringComparison.Ordinal));
            var ifControlWrapper = conditionalParent.OwnedComponents.Single(component => component.OwnershipKind == "control-wrapper");
            Assert.That(ifControlWrapper.NativeContentJson, Does.Contain(controlIds[0]));
            Assert.That(nestedChild.OwnedComponents.Select(component => component.NativeComponentId),
                Does.Not.Contain(ifControlWrapper.NativeComponentId), "The nested action must stop wrapper discovery at its mapped If parent.");
            Assert.That(conditionalParent.NativeContentJson, Does.Contain("ScriptFile"));
            Assert.That(conditionalParent.NativeContentJson, Does.Not.Contain(nestedChild.NativeComponentId),
                "The parent snapshot must stop before the separately mapped Then action.");
            Assert.That(conditionalParent.ReferencedScripts, Has.Count.EqualTo(1));
            var conditionScript = conditionalParent.ReferencedScripts.Single();
            Assert.That(conditionScript.VersionRelativePath, Does.EndWith(".csx"));
            var conditionPath = Path.Combine(project, "1.0.0.0", conditionScript.VersionRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.That(conditionScript.Sha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(conditionPath)))));
            Assert.That(nestedChild.NativeContentJson, Does.Contain(nestedChild.NativeComponentId));
            Assert.That(nestedChild.ReferencedScripts, Has.Count.EqualTo(1));
            var childScript = nestedChild.ReferencedScripts.Single();
            Assert.That(conditionalParent.NativeContentJson, Does.Not.Contain(childScript.VersionRelativePath));
            Assert.That(childScript.Sha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(
                Path.Combine(project, "1.0.0.0", childScript.VersionRelativePath.Replace('/', Path.DirectorySeparatorChar)))))));
            var childRelationship = conditionalParent.MappedChildActions.Single();
            Assert.That(childRelationship.SpecStepKey, Is.EqualTo("open-result"));
            Assert.That(childRelationship.NativeComponentId, Is.EqualTo(nestedChild.NativeComponentId));
            Assert.That(childRelationship.ParentSlotName, Is.EqualTo("Then"));
            Assert.That(childRelationship.ExecutionOrder, Is.EqualTo(nestedChild.Order));
            Assert.That(childRelationship.HierarchyOrder,
                Is.EqualTo(nestedChild.OwnedComponents.Single(component => component.OwnershipKind == "action").HierarchyOrder));

            var attachedAppliedPath = Path.Combine(project, "1.0.0.0", "Specifications", "Fixtures", firstFixturePlan.FixtureId,
                "Cases", emptyCaseId, "applied.md");
            Assert.That(capturedBaseline.AppliedMarkdownSha256,
                Is.EqualTo(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(attachedAppliedPath)))));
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

            // Apply the reviewed one-step edit under the project lock and keep unrelated Designer state and siblings.
            var applyProcessBefore = File.ReadAllBytes(processFile);
            var selectedActionId = capturedBaseline.Steps.Single(step => step.ProvenanceKey.EndsWith("implementation-z-action", StringComparison.Ordinal)).NativeComponentId;
            var allOwnedIdsForApply = capturedBaseline.Steps.SelectMany(step => step.OwnedComponents)
                .Select(component => component.NativeComponentId).ToHashSet(StringComparer.Ordinal);
            var applyUnmappedId = FindUnownedComponentId(System.Text.Json.Nodes.JsonNode.Parse(applyProcessBefore)!, allOwnedIdsForApply);
            Assert.That(applyUnmappedId, Is.Not.Null, "The fixture contains an unmapped non-slot native component for preservation coverage.");
            var applyTree = System.Text.Json.Nodes.JsonNode.Parse(applyProcessBefore)!;
            FindNode(applyTree, unrelatedMappedId)!["DesignerOnlyValue"] = "keep unrelated mapped edit";
            FindNode(applyTree, applyUnmappedId!)!["DesignerOnlyValue"] = "keep this edit";
            File.WriteAllText(processFile, applyTree.ToJsonString());
            var siblingHashesBefore = SnapshotSiblingCases(project, "1.0.0.0", firstFixturePlan.FixtureId,
                populatedCaseId, initializedCaseId, freshCaseId);

            // An unresolved overlap cannot be applied.
            var conflictingTree = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(processFile))!;
            FindNode(conflictingTree, targetId)!["DesignerOnlyValue"] = "target overlap";
            File.WriteAllText(processFile, conflictingTree.ToJsonString());
            var unresolved = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedMarkdown, proposedEditWorkflow, context);
            Assert.That(unresolved.ConflictStatus, Is.EqualTo("conflict"));
            var unresolvedSnapshot = Snapshot(project);
            var unresolvedApply = Assert.Throws<AuthoringException>(() => editPlanner.Apply(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, revisedMarkdown, proposedEditWorkflow, context, unresolved));
            Assert.That(unresolvedApply!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_CONFLICT"));
            Assert.That(Snapshot(project), Is.EqualTo(unresolvedSnapshot));
            File.WriteAllBytes(processFile, applyProcessBefore);
            // Reapply the two unrelated edits after restoring the original serialized process bytes.
            File.WriteAllText(processFile, applyTree.ToJsonString());

            // Altered and stale approvals are rejected before publication.
            var validApplyPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedMarkdown, proposedEditWorkflow, context);
            var alteredPlan = validApplyPlan with { ProposedWrites = [.. validApplyPlan.ProposedWrites, new("1.0.0.0/altered.txt", "add")] };
            var alteredSnapshot = Snapshot(project);
            var alteredApply = Assert.Throws<AuthoringException>(() => editPlanner.Apply(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, revisedMarkdown, proposedEditWorkflow, context, alteredPlan));
            Assert.That(alteredApply!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(alteredSnapshot));

            var alteredMarkdown = revisedMarkdown.Replace("first result ticker", "changed result ticker", StringComparison.Ordinal);
            var markdownSnapshot = Snapshot(project);
            var markdownApproval = Assert.Throws<AuthoringException>(() => editPlanner.Apply(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, alteredMarkdown, proposedEditWorkflow, context, validApplyPlan));
            Assert.That(markdownApproval!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(markdownSnapshot));

            var alteredWorkflow = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(proposedEditWorkflow))!;
            FindSpecStep(alteredWorkflow.Fixtures[0].Tests[0].Steps, "implementation-z-action").Name = "Altered approval action";
            var workflowSnapshot = Snapshot(project);
            var workflowApproval = Assert.Throws<AuthoringException>(() => editPlanner.Apply(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, revisedMarkdown, alteredWorkflow, context, validApplyPlan));
            Assert.That(workflowApproval!.Diagnostic.Code, Is.EqualTo("CASE_EDIT_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(workflowSnapshot));

            var stalePlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedMarkdown, proposedEditWorkflow, context);
            var staleMarker = Path.Combine(versionRoot, "b2-stale-marker.txt");
            File.WriteAllText(staleMarker, "changed after approval");
            var staleSnapshot = Snapshot(project);
            var staleApply = Assert.Throws<AuthoringException>(() => editPlanner.Apply(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, revisedMarkdown, proposedEditWorkflow, context, stalePlan));
            Assert.That(staleApply!.Diagnostic.Code, Is.EqualTo("STALE_REVISION"));
            Assert.That(Snapshot(project), Is.EqualTo(staleSnapshot));
            File.Delete(staleMarker);

            var beforeSuccessfulEdit = Snapshot(project);
            validApplyPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedMarkdown, proposedEditWorkflow, context);
            Assert.That(validApplyPlan.ConflictStatus, Is.EqualTo("clear"));
            var appliedEdit = editPlanner.Apply(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                revisedMarkdown, proposedEditWorkflow, context, validApplyPlan);
            Assert.That(appliedEdit.CaseId, Is.EqualTo(emptyCaseId));
            Assert.That(Snapshot(project), Is.Not.EqualTo(beforeSuccessfulEdit));
            var appliedDocuments = new SpecificationStore().ReadCase(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId);
            Assert.That(appliedDocuments.EditableDocument!.SourceText, Is.EqualTo(revisedMarkdown));
            Assert.That(appliedDocuments.AppliedSnapshot!.SourceText, Is.EqualTo(revisedMarkdown));
            using (var appliedNative = JsonDocument.Parse(File.ReadAllBytes(processFile)))
                Assert.That(FindJson(appliedNative.RootElement, selectedActionId).GetProperty("Name").GetString(), Is.EqualTo("Revised checker action"));
            var appliedBaselineRead = new SpecificationStore().ReadCaseWorkflowBaseline(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId);
            Assert.That(appliedBaselineRead.Status, Is.EqualTo(CaseWorkflowBaselineStatus.Available));
            Assert.That(appliedBaselineRead.Baseline!.AppliedMarkdownSha256,
                Is.EqualTo(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(appliedPathForSimulation)))));
            var appliedSelectedEvidence = appliedBaselineRead.Baseline.Steps.Where(step => step.SpecStepKey == "check-ticker");
            Assert.That(string.Join("\n", appliedSelectedEvidence.SelectMany(step => step.OwnedComponents).Select(component => component.NativeContentJson)),
                Does.Contain("Revised checker action"));
            Assert.That(string.Join("\n", appliedBaselineRead.Baseline.Steps.Where(step => step.SpecStepKey == "open-result")
                    .SelectMany(step => step.OwnedComponents).Select(component => component.NativeContentJson)),
                Does.Not.Contain("keep unrelated mapped edit"));
            Assert.That(appliedBaselineRead.Baseline.Steps.Where(step => step.SpecStepKey == "open-result")
                    .SelectMany(step => step.OwnedComponents).Select(component => component.NativeContentJson),
                Is.EqualTo(capturedBaseline.Steps.Where(step => step.SpecStepKey == "open-result")
                    .SelectMany(step => step.OwnedComponents).Select(component => component.NativeContentJson)),
                "Apply publishes only the selected step's advanced baseline evidence.");
            var appliedNativeText = File.ReadAllText(processFile);
            Assert.That(appliedNativeText, Does.Contain("keep unrelated mapped edit").And.Contain("keep this edit"));
            Assert.That(SnapshotSiblingCases(project, "1.0.0.0", firstFixturePlan.FixtureId,
                populatedCaseId, initializedCaseId, freshCaseId), Is.EqualTo(siblingHashesBefore));

            // An interruption after workflow, Markdown, and baseline writes have landed restores the full snapshot.
            const string revisedSubmitTextForApply = "Submit the approved search.";
            var revisedSubmitFingerprintForApply = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + revisedSubmitTextForApply)));
            var submitMarkdownForApply = revisedMarkdown.Replace("Submit the search.", revisedSubmitTextForApply, StringComparison.Ordinal)
                .Replace("sha256:4528a2b12b3949e152f4105dada898966502c3b43cb85193e85c1e5d33a18874", revisedSubmitFingerprintForApply, StringComparison.Ordinal);
            var submitWorkflowForApply = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(proposedEditWorkflow))!;
            FindSpecStep(submitWorkflowForApply.Fixtures[0].Tests[0].Steps, "implementation-if-parent").Name = "Interrupted parent edit";
            var interruptionPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                submitMarkdownForApply, submitWorkflowForApply, context);
            Assert.That(interruptionPlan.ConflictStatus, Is.EqualTo("clear"), interruptionPlan.ConflictDetail);
            var preInterruptionSnapshot = Snapshot(project);
            var interruptionCount = 0;
            var interruptedEdit = Assert.Throws<AuthoringException>(() => editPlanner.ApplyWithPublicationHook(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, submitMarkdownForApply, submitWorkflowForApply,
                context, interruptionPlan, index =>
                {
                    interruptionCount = index;
                    if (index != interruptionPlan.ProposedWrites.Count) return;
                    Assert.That(File.ReadAllText(processFile), Does.Contain("Interrupted parent edit"));
                    Assert.That(File.ReadAllText(editablePathForSimulation), Is.EqualTo(submitMarkdownForApply));
                    Assert.That(File.ReadAllText(appliedPathForSimulation), Is.EqualTo(submitMarkdownForApply));
                    var landedBaseline = new SpecificationStore().ReadCaseWorkflowBaseline(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId);
                    Assert.That(landedBaseline.Status, Is.EqualTo(CaseWorkflowBaselineStatus.Available));
                    Assert.That(landedBaseline.Baseline!.AppliedMarkdownSha256,
                        Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(submitMarkdownForApply)))));
                    throw new IOException("injected after scoped workflow and all specification writes landed");
                }));
            Assert.That(interruptedEdit!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"));
            Assert.That(interruptionCount, Is.EqualTo(interruptionPlan.ProposedWrites.Count));
            Assert.That(Snapshot(project), Is.EqualTo(preInterruptionSnapshot), "Interrupted scoped apply must restore the complete prior project snapshot.");

            // Full regeneration is a separate, explicit approval path and can recover a legacy case without a baseline.
            var regenerationPlanner = new CaseRegenerationPlanner();
            var baselinePathForRegeneration = Path.Combine(project, "1.0.0.0", "Specifications", "Fixtures", firstFixturePlan.FixtureId,
                "Cases", emptyCaseId, "workflow-baseline.json");
            File.Delete(baselinePathForRegeneration);
            const string regeneratedStepText = "Confirm the selected result ticker matches the requested symbol.";
            var regeneratedStepFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + regeneratedStepText)));
            var regeneratedMarkdown = revisedMarkdown
                .Replace("Verify the first result ticker matches the requested symbol.", regeneratedStepText, StringComparison.Ordinal)
                .Replace(revisedFingerprint, regeneratedStepFingerprint, StringComparison.Ordinal)
                .Replace("| check-ticker | Text of `first-result-ticker` | equals | Literal: \"ACME\" |",
                    "| check-ticker | Text of `first-result-ticker` | equals | Literal: \"MSFT\" |", StringComparison.Ordinal);
            var regeneratedWorkflow = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(nativeCaseInput))!;
            FindSpecStep(regeneratedWorkflow.Fixtures[0].Tests[0].Steps, "implementation-z-action").Name = "Regenerated checker action";
            var designerEditedScriptBytes = Encoding.UTF8.GetBytes("// Designer-edited SearchRoot script\nreturn null;\n");
            File.WriteAllBytes(capturedScriptPath, designerEditedScriptBytes);
            var legacySnapshot = Snapshot(project);
            var legacyPlan = regenerationPlanner.PlanRegeneration(project, "1.0.0.0", firstFixturePlan.FixtureId,
                emptyCaseId, regeneratedMarkdown, regeneratedWorkflow, context);
            var selectedRegenerationCapture = legacyPlan.SelectedControlCaptures!.First();
            var selectedRegenerationCapturePath = context.Controls.Single(control => control.ApplicationId == selectedRegenerationCapture.ApplicationId &&
                control.Id == selectedRegenerationCapture.ControlId && control.Version == selectedRegenerationCapture.Version).File;
            var selectedRegenerationCaptureBytes = File.ReadAllBytes(selectedRegenerationCapturePath);
            File.AppendAllText(selectedRegenerationCapturePath, "\n ");
            var changedRegenerationCaptureSnapshot = Snapshot(project);
            var changedRegenerationCapture = Assert.Throws<AuthoringException>(() => regenerationPlanner.ApplyRegeneration(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, regeneratedMarkdown, regeneratedWorkflow, context, legacyPlan));
            Assert.That(changedRegenerationCapture!.Diagnostic.Code, Is.EqualTo("CONTROL_CAPTURE_CHANGED"));
            Assert.That(Snapshot(project), Is.EqualTo(changedRegenerationCaptureSnapshot), "A changed selected capture must reject regeneration without native project writes.");
            File.WriteAllBytes(selectedRegenerationCapturePath, selectedRegenerationCaptureBytes);
            Assert.That(legacyPlan.Operation, Is.EqualTo("case-regeneration"));
            Assert.That(legacyPlan.ReplacementScope, Does.Contain("complete native workflow"));
            Assert.That(legacyPlan.BaselineMissing, Is.True);
            Assert.That(legacyPlan.ExistingEditableMarkdown, Is.EqualTo(revisedMarkdown));
            Assert.That(legacyPlan.ExistingAppliedMarkdown, Is.EqualTo(revisedMarkdown));
            Assert.That(legacyPlan.ExistingNativeContentToReplace, Is.Not.Empty);
            Assert.That(legacyPlan.ExistingNativeContentToReplace.Values.Any(content => content.Contains("keep unrelated mapped edit", StringComparison.Ordinal)), Is.True,
                "The replacement review includes current native content that the full replacement will remove.");
            Assert.That(legacyPlan.ExistingNativeProcessJson, Does.Contain("keep this edit"));
            var scriptEvidence = legacyPlan.PriorScriptEvidence.Single(item => item.VersionRelativePath == capturedScript.VersionRelativePath);
            Assert.That(scriptEvidence.PriorSha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData(designerEditedScriptBytes))));
            Assert.That(scriptEvidence.ReplacementAllowed, Is.True);
            Assert.That(scriptEvidence.OtherNativeReferences, Is.Empty);
            var proposedScriptPath = "1.0.0.0/" + capturedScript.VersionRelativePath;
            Assert.That(legacyPlan.ProposedWrites.Any(write => write.Path == proposedScriptPath && write.Operation == "update"), Is.True,
                "The reviewed replacement includes the selected case's Designer-edited script.");
            Assert.That(legacyPlan.OldChecks.Single().Literal!.Value.GetString(), Is.EqualTo("ACME"));
            Assert.That(legacyPlan.NewChecks.Single().Literal!.Value.GetString(), Is.EqualTo("MSFT"));
            Assert.That(Snapshot(project), Is.EqualTo(legacySnapshot), "Regeneration planning must not change the legacy case.");

            var scriptStaleApproval = regenerationPlanner.PlanRegeneration(project, "1.0.0.0", firstFixturePlan.FixtureId,
                emptyCaseId, regeneratedMarkdown, regeneratedWorkflow, context);
            File.WriteAllText(capturedScriptPath, "// changed after approval\n");
            var changedScriptSnapshot = Snapshot(project);
            var scriptStaleError = Assert.Throws<AuthoringException>(() => regenerationPlanner.ApplyRegeneration(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, regeneratedMarkdown, regeneratedWorkflow, context, scriptStaleApproval));
            Assert.That(scriptStaleError!.Diagnostic.Code, Is.EqualTo("STALE_REVISION"));
            Assert.That(Snapshot(project), Is.EqualTo(changedScriptSnapshot));
            File.WriteAllBytes(capturedScriptPath, designerEditedScriptBytes);

            var beforeScriptRollback = Snapshot(project);
            var scriptRollbackCount = 0;
            var scriptRollbackError = Assert.Throws<AuthoringException>(() => regenerationPlanner.ApplyRegenerationWithPublicationHook(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, regeneratedMarkdown, regeneratedWorkflow, context,
                legacyPlan, index =>
                {
                    scriptRollbackCount = index;
                    if (index != legacyPlan.ProposedWrites.Count) return;
                    Assert.That(File.ReadAllBytes(capturedScriptPath), Is.Not.EqualTo(designerEditedScriptBytes),
                        "The approved script replacement has published before failure injection.");
                    throw new IOException("injected after selected SearchRoot replacement and case writes landed");
                }));
            Assert.That(scriptRollbackError!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"));
            Assert.That(scriptRollbackCount, Is.EqualTo(legacyPlan.ProposedWrites.Count));
            Assert.That(File.ReadAllBytes(capturedScriptPath), Is.EqualTo(designerEditedScriptBytes));
            Assert.That(Snapshot(project), Is.EqualTo(beforeScriptRollback), "Rollback restores the Designer-edited script and complete project snapshot.");

            var scopedApprovalSnapshot = Snapshot(project);
            var scopedApprovalError = Assert.Throws<AuthoringException>(() => regenerationPlanner.ApplyRegeneration(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, regeneratedMarkdown, regeneratedWorkflow,
                context, validApplyPlan));
            Assert.That(scopedApprovalError!.Diagnostic.Code, Is.EqualTo("CASE_REGENERATION_APPROVAL_REQUIRED"));
            Assert.That(Snapshot(project), Is.EqualTo(scopedApprovalSnapshot));

            var alteredRegeneration = legacyPlan with { ReplacementScope = "scoped step edit" };
            var alteredRegenerationSnapshot = Snapshot(project);
            var alteredRegenerationError = Assert.Throws<AuthoringException>(() => regenerationPlanner.ApplyRegeneration(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, regeneratedMarkdown, regeneratedWorkflow,
                context, alteredRegeneration));
            Assert.That(alteredRegenerationError!.Diagnostic.Code, Is.EqualTo("CASE_REGENERATION_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(alteredRegenerationSnapshot));

            var staleRegeneration = regenerationPlanner.PlanRegeneration(project, "1.0.0.0", firstFixturePlan.FixtureId,
                emptyCaseId, regeneratedMarkdown, regeneratedWorkflow, context);
            var regenerationMarker = Path.Combine(versionRoot, "b3-stale-marker.txt");
            File.WriteAllText(regenerationMarker, "changed after replacement approval");
            var staleRegenerationSnapshot = Snapshot(project);
            var staleRegenerationError = Assert.Throws<AuthoringException>(() => regenerationPlanner.ApplyRegeneration(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, regeneratedMarkdown, regeneratedWorkflow,
                context, staleRegeneration));
            Assert.That(staleRegenerationError!.Diagnostic.Code, Is.EqualTo("STALE_REVISION"));
            Assert.That(Snapshot(project), Is.EqualTo(staleRegenerationSnapshot));
            File.Delete(regenerationMarker);

            var regenerationSiblingHashes = SnapshotSiblingCases(project, "1.0.0.0", firstFixturePlan.FixtureId,
                populatedCaseId, initializedCaseId, freshCaseId);
            var approvedRegeneration = legacyPlan;
            var regenerationBeforeApply = Snapshot(project);
            var regenerated = regenerationPlanner.ApplyRegeneration(project, "1.0.0.0", firstFixturePlan.FixtureId,
                emptyCaseId, regeneratedMarkdown, regeneratedWorkflow, context, approvedRegeneration);
            Assert.That(regenerated.CaseId, Is.EqualTo(emptyCaseId));
            Assert.That(Snapshot(project), Is.Not.EqualTo(regenerationBeforeApply));
            Assert.That(File.ReadAllBytes(capturedScriptPath), Is.Not.EqualTo(designerEditedScriptBytes), "Apply publishes the approved SearchRoot script.");
            var regeneratedReadback = new SpecificationStore().ReadCase(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId);
            Assert.That(regeneratedReadback.EditableDocument!.SourceText, Is.EqualTo(regeneratedMarkdown));
            Assert.That(regeneratedReadback.AppliedSnapshot!.SourceText, Is.EqualTo(regeneratedMarkdown));
            var regeneratedBaseline = new SpecificationStore().ReadCaseWorkflowBaseline(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId);
            Assert.That(regeneratedBaseline.Status, Is.EqualTo(CaseWorkflowBaselineStatus.Available));
            Assert.That(regeneratedBaseline.Baseline!.AppliedMarkdownSha256,
                Is.EqualTo(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(appliedPathForSimulation)))));
            var publishedSearchRoot = regeneratedBaseline.Baseline.Steps.SelectMany(step => step.OwnedComponents)
                .SelectMany(component => component.ReferencedScripts).Single(script => script.VersionRelativePath == capturedScript.VersionRelativePath);
            Assert.That(publishedSearchRoot.Sha256,
                Is.EqualTo(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(capturedScriptPath)))),
                "Fresh baseline readback describes the published replacement script bytes.");
            Assert.That(SnapshotSiblingCases(project, "1.0.0.0", firstFixturePlan.FixtureId,
                populatedCaseId, initializedCaseId, freshCaseId), Is.EqualTo(regenerationSiblingHashes));

            const string b1FollowUpText = "Submit the regenerated search.";
            var b1FollowUpFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + b1FollowUpText)));
            var b1FollowUpMarkdown = regeneratedMarkdown.Replace("Submit the search.", b1FollowUpText, StringComparison.Ordinal)
                .Replace("sha256:4528a2b12b3949e152f4105dada898966502c3b43cb85193e85c1e5d33a18874", b1FollowUpFingerprint, StringComparison.Ordinal);
            var b1FollowUpWorkflow = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(regeneratedWorkflow))!;
            FindSpecStep(b1FollowUpWorkflow.Fixtures[0].Tests[0].Steps, "implementation-submit").Name = "B1 follow-up submit action";
            var beforeB1FollowUp = Snapshot(project);
            var b1FollowUpPlan = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                b1FollowUpMarkdown, b1FollowUpWorkflow, context);
            Assert.That(b1FollowUpPlan.ConflictStatus, Is.EqualTo("clear"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeB1FollowUp), "The regenerated baseline must support read-only B1 planning.");

            // Inject after every replacement write has landed; the journal must restore native, Markdown, and baseline bytes.
            var rollbackMarkdown = regeneratedMarkdown.Replace("Literal: \"MSFT\"", "Literal: \"GOOG\"", StringComparison.Ordinal);
            var rollbackWorkflow = JsonSerializer.Deserialize<AutomationSpec>(JsonSerializer.Serialize(regeneratedWorkflow))!;
            FindSpecStep(rollbackWorkflow.Fixtures[0].Tests[0].Steps, "implementation-if-parent").Name = "Rollback replacement marker";
            var rollbackPlan = regenerationPlanner.PlanRegeneration(project, "1.0.0.0", firstFixturePlan.FixtureId,
                emptyCaseId, rollbackMarkdown, rollbackWorkflow, context);
            var beforeRegenerationRollback = Snapshot(project);
            var rollbackWriteCount = 0;
            var rollbackError = Assert.Throws<AuthoringException>(() => regenerationPlanner.ApplyRegenerationWithPublicationHook(project,
                "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId, rollbackMarkdown, rollbackWorkflow, context,
                rollbackPlan, index =>
                {
                    rollbackWriteCount = index;
                    if (index != rollbackPlan.ProposedWrites.Count) return;
                    Assert.That(File.ReadAllText(processFile), Does.Contain("Rollback replacement marker"));
                    Assert.That(File.ReadAllText(editablePathForSimulation), Is.EqualTo(rollbackMarkdown));
                    Assert.That(File.ReadAllText(appliedPathForSimulation), Is.EqualTo(rollbackMarkdown));
                    var landed = new SpecificationStore().ReadCaseWorkflowBaseline(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId);
                    Assert.That(landed.Status, Is.EqualTo(CaseWorkflowBaselineStatus.Available));
                    Assert.That(landed.Baseline!.AppliedMarkdownSha256,
                        Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rollbackMarkdown)))));
                    throw new IOException("injected after full-case replacement writes landed");
                }));
            Assert.That(rollbackError!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"));
            Assert.That(rollbackWriteCount, Is.EqualTo(rollbackPlan.ProposedWrites.Count));
            Assert.That(Snapshot(project), Is.EqualTo(beforeRegenerationRollback));

            var activeVersionSnapshot = Snapshot(project);
            var publishApproval = editPlanner.Plan(project, "1.0.0.0", firstFixturePlan.FixtureId, emptyCaseId,
                b1FollowUpMarkdown, b1FollowUpWorkflow, context);
            Assert.That(publishApproval.ConflictStatus, Is.EqualTo("clear"));
            Assert.That(Snapshot(project), Is.EqualTo(activeVersionSnapshot), "Planning an edit for the active version is read-only.");
            var projectMetadataPath = Directory.GetFiles(project, "*.atm", SearchOption.TopDirectoryOnly).Single();
            var metadataSerializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
            var projectMetadata = metadataSerializer.Deserialize<Pixel.Automation.Core.Models.AutomationProject>(projectMetadataPath);
            projectMetadata.AvailableVersions.Single(item => item.Version.ToString() == "1.0.0.0").IsActive = false;
            metadataSerializer.Serialize(projectMetadataPath, projectMetadata);

            var publishedSnapshot = Snapshot(project);
            var publishedApply = Assert.Throws<AuthoringException>(() => editPlanner.Apply(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, b1FollowUpMarkdown, b1FollowUpWorkflow, context, publishApproval));
            Assert.That(publishedApply!.Diagnostic.Code, Is.EqualTo("VERSION_READ_ONLY"));
            Assert.That(Snapshot(project), Is.EqualTo(publishedSnapshot), "A plan approved while active cannot write after publication.");

            var beforePublishedPlan = Snapshot(project);
            var publishedPlan = Assert.Throws<AuthoringException>(() => editPlanner.Plan(project, "1.0.0.0",
                firstFixturePlan.FixtureId, emptyCaseId, b1FollowUpMarkdown, b1FollowUpWorkflow, context));
            Assert.That(publishedPlan!.Diagnostic.Code, Is.EqualTo("VERSION_READ_ONLY"));
            Assert.That(Snapshot(project), Is.EqualTo(beforePublishedPlan), "Planning against a published version must not alter the project.");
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
            var fixtureMarkdown = EmptyLifecycleFixtureMarkdown("stock-search");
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
            var createdBaseline = new SpecificationStore().ReadCaseWorkflowBaseline(project, "1.0.0.0", fixtureId, approved.CaseId);
            Assert.That(createdBaseline.Status, Is.EqualTo(CaseWorkflowBaselineStatus.Available));
            var createdAppliedPath = Path.Combine(project, approved.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar));
            var createdAppliedDigest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(createdAppliedPath)));
            Assert.That(createdBaseline.Baseline!.AppliedMarkdownSha256, Is.EqualTo(createdAppliedDigest));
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
            var markdownPath = Path.Combine(scratch, "fixture.enriched.md");
            var markdown = EmptyLifecycleFixtureMarkdown("stock-search");
            File.WriteAllText(markdownPath, markdown);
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
            var fixtureMarkdown = EmptyLifecycleFixtureMarkdown("stock-search");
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
            var runner = Path.Combine(checkout, ".builds", "Debug", "Runner", "net10.0-windows");
            var context = CreateContext(scratch);
            using var capture = LocalHttpCapture.Start("""
                <!doctype html><html><head><meta charset="utf-8"><title>Stock Search Test</title></head><body>
                <label for="stock-search-0">Ticker</label><input id="stock-search-0" value="ACME">
                <div id="stock-search-1">ACME</div><a id="stock-search-2" href="#result">Open ACME</a>
                <div id="result">ACME result</div></body></html>
                """);
            using (var captureClient = new HttpClient())
                Assert.That(captureClient.GetStringAsync(capture.Url).GetAwaiter().GetResult(), Does.Contain("id=\"stock-search-1\">ACME"),
                    "The local capture must serve the expected ticker before browser startup.");
            var application = new ApplicationAuthoringService(Path.Combine(scratch, "Applications"))
                .Ensure(new ApplicationEnsureRequest("stock-portal", "playwright", "Stock Portal", capture.Url,
                    "Chrome", ["Search"]));
            var unrelatedApplication = new ApplicationAuthoringService(Path.Combine(scratch, "Applications"))
                .Ensure(new ApplicationEnsureRequest("catalog-only-app", "playwright", "Catalog Only", capture.Url,
                    "Chrome", ["Other"]));
            // Use the local runner's reference layout so the project's saved assembly paths resolve in the runner copy.
            var runnerSettings = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(runner, "appsettings.json")))!;
            File.Copy(Path.Combine(runner, "appsettings.json"), Path.Combine(scratch, "appsettings.json"), overwrite: true);
            foreach (var referenceName in new[] { "defaultEditorReferences", "defaultCodeReferences", "defaultScriptReferences" })
            foreach (var item in runnerSettings[referenceName]!.AsArray())
            {
                var relative = item!.GetValue<string>().Replace('/', Path.DirectorySeparatorChar).TrimStart('.', Path.DirectorySeparatorChar);
                var referenceSource = Path.Combine(runner, item.GetValue<string>().Replace('/', Path.DirectorySeparatorChar));
                var destination = Path.Combine(scratch, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (File.Exists(referenceSource)) File.Copy(referenceSource, destination, overwrite: true);
            }
            File.Copy(Path.Combine(runner, "Pixel.Automation.IO.Components.dll"),
                Path.Combine(scratch, "Pixel.Automation.IO.Components.dll"), overwrite: true);
            var scriptingPlugin = Path.Combine(scratch, "Plugins", "Pixel.Automation.Scripting.Components");
            Directory.CreateDirectory(scriptingPlugin);
            File.Copy(Path.Combine(runner, "Plugins", "Pixel.Automation.Scripting.Components", "Pixel.Automation.Scripting.Components.dll"),
                Path.Combine(scriptingPlugin, "Pixel.Automation.Scripting.Components.dll"), overwrite: true);
            context = AuthoringContext.Discover(scratch, Path.Combine(scratch, "Applications"));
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
                var selectedVersion = index == 1 ? Version.Parse("1.2.0.0") : controlVersion;
                var description = new Pixel.Automation.Core.Controls.ControlDescription(identity)
                {
                    ApplicationId = application.ApplicationId, ControlId = controlId, ControlName = name, Version = selectedVersion
                };
                var controlPath = Path.Combine(scratch, "Applications", application.ApplicationId, "Controls", controlId,
                    selectedVersion.ToString(), controlId + ".dat");
                Directory.CreateDirectory(Path.GetDirectoryName(controlPath)!);
                nativeSerializer.Serialize(controlPath, description);
                if (index == 1)
                {
                    var newerDescription = new Pixel.Automation.Core.Controls.ControlDescription(identity)
                    {
                        ApplicationId = application.ApplicationId, ControlId = controlId, ControlName = name,
                        Version = Version.Parse("1.10.0.0")
                    };
                    var newerPath = Path.Combine(scratch, "Applications", application.ApplicationId, "Controls", controlId,
                        newerDescription.Version.ToString(), controlId + ".dat");
                    Directory.CreateDirectory(Path.GetDirectoryName(newerPath)!);
                    nativeSerializer.Serialize(newerPath, newerDescription);
                }
                searchScreen.AvailableControls.Add(controlId);
                controlDescriptions.Add(description);
            }
            nativeSerializer.Serialize(application.ApplicationFile, applicationDescription);
            context = AuthoringContext.Discover(scratch, Path.Combine(scratch, "Applications"));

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
            var selectOperationApp = RunCli("catalog", ["--pixel-home", scratch, "--applications", Path.Combine(scratch, "Applications"),
                "--out", contextDirectory, "--application-ids", application.ApplicationId]);
            Assert.That(selectOperationApp.ExitCode, Is.Zero, selectOperationApp.Output);
            var fixtureMarkdown = BuildFixtureMarkdown("stock-search", application.ApplicationId,
                ("setup once", "launch-portal", "Launch Stock Portal."),
                ("teardown once", "close-portal", "Close Stock Portal."));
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
                Fixtures = [new FixtureSpec
                {
                    Key = "stock-search",
                    Tests = [],
                    OneTimeSetup = [new StepSpec
                    {
                        Key = "launch-portal-sequence", Name = "Launch Stock Portal",
                        Component = typeof(Pixel.Automation.Core.Components.Sequences.SequenceEntity).FullName!,
                        Application = application.ApplicationId,
                        Slots = { ["Children"] = [new StepSpec
                        {
                            Key = "launch-portal", ScenarioStepKey = "launch-portal",
                            Component = typeof(Pixel.Automation.Core.Components.LaunchApplicationActorComponent).FullName!
                        }] }
                    }],
                    OneTimeTeardown = [new StepSpec
                    {
                        Key = "close-portal-sequence", Name = "Close Stock Portal",
                        Component = typeof(Pixel.Automation.Core.Components.Sequences.SequenceEntity).FullName!,
                        Application = application.ApplicationId,
                        Slots = { ["Children"] = [new StepSpec
                        {
                            Key = "close-portal", ScenarioStepKey = "close-portal",
                            Component = typeof(Pixel.Automation.Core.Components.CloseApplicationActorComponent).FullName!
                        }] }
                    }]
                }]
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

            string MakeCaseMarkdown(string caseKey, string? selectedFixtureId = null)
            {
                selectedFixtureId ??= fixtureId;
                var templatePath = Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-case.enriched.md");
                var markdown = File.ReadAllText(templatePath)
                    .Replace("11111111-1111-4111-8111-111111111111", selectedFixtureId, StringComparison.Ordinal)
                    .Replace("Stock Search Rows (`22222222-2222-4222-8222-222222222222`)", $"{source.Name} (`{source.Id}`)", StringComparison.Ordinal)
                    .Replace("33333333-3333-4333-8333-333333333333", application.ApplicationId, StringComparison.Ordinal)
                    .Replace("verify-stock-search", caseKey, StringComparison.Ordinal);
                markdown = markdown.Replace($", illustrative native ID: `{selectedFixtureId}`", "", StringComparison.Ordinal);
                var tableStart = markdown.IndexOf("| Logical key | Label | Used by step keys | Native control ID |", StringComparison.Ordinal);
                Assert.That(tableStart, Is.GreaterThanOrEqualTo(0));
                return markdown[..tableStart] +
                    "| Logical key | Label | Used by step keys | Native control ID |\n| --- | --- | --- | --- |\n" +
                    $"| submit-button | Search button | submit-search | `{controlIds[0]}` |\n" +
                    $"| first-result-ticker | Ticker in the first result | check-ticker | `{controlIds[1]}` |\n" +
                    $"| first-result-link | First result link | open-result | `{controlIds[2]}` |\n";
            }
            AutomationSpec MakeCaseInput(string caseKey, string expectedTicker = "ACME", bool explicitVersionConflict = false)
            {
                using var expectedJson = JsonDocument.Parse(JsonSerializer.Serialize(expectedTicker));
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
                                    Component = typeof(ClickActorComponent).FullName!, Control = application.ApplicationId + "/" + controlIds[0] },
                                new WorkflowActionPlan { Key = "check-ticker", ScenarioStepKey = "check-ticker",
                                    Component = typeof(ExpectToHaveTextActorComponent).FullName!,
                                    ControlPath = [new ControlSpec
                                    {
                                        Resource = application.ApplicationId + "/" + controlIds[1],
                                        Version = explicitVersionConflict ? "1.2.0.0" : null
                                    }],
                                    Arguments = new Dictionary<string, ArgumentSpec> { [nameof(ExpectToHaveTextActorComponent.Text)] = new()
                                    {
                                        Type = typeof(string).FullName, Mode = "literal", Value = expectedJson.RootElement.Clone()
                                    } } },
                                new WorkflowActionPlan { Key = "open-result", ScenarioStepKey = "open-result",
                                    Component = typeof(ClickActorComponent).FullName!, Control = application.ApplicationId + "/" + controlIds[2] }
                            ] }]
                    }] }]
                });
                spec.DataModels.Clear();
                return spec;
            }

            // Exercise attachment against six manually created empty cases. The target
            // keeps its native ID; the other five cases have no source and must remain
            // byte-for-byte unchanged while verification compiles them with EmptyModel.
            var sixCaseFixtureId = Guid.NewGuid().ToString("D");
            var sixCaseFixtureDirectory = Path.Combine(project, "1.0.0.0", "TestCases", sixCaseFixtureId);
            Directory.CreateDirectory(sixCaseFixtureDirectory);
            var baseFixtureMetadata = nativeSerializer.Deserialize<Pixel.Automation.Core.TestData.TestFixture>(
                Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".fixture"));
            var sixCaseFixture = new Pixel.Automation.Core.TestData.TestFixture
            {
                FixtureId = sixCaseFixtureId, DisplayName = "Six unassigned cases", Order = 2,
                IsMuted = false, ScriptFile = baseFixtureMetadata.ScriptFile
            };
            var sixCaseIds = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid().ToString("D")).ToArray();
            var sixCaseFixtureFile = Path.Combine(sixCaseFixtureDirectory, sixCaseFixtureId + ".fixture");
            foreach (var (caseId, index) in sixCaseIds.Select((id, index) => (id, index)))
            {
                var caseDirectory = Path.Combine(sixCaseFixtureDirectory, caseId);
                Directory.CreateDirectory(caseDirectory);
                sixCaseFixture.TestCases.Add(caseId);
                var name = $"Unassigned case {index + 1}";
                nativeSerializer.Serialize(Path.Combine(caseDirectory, caseId + ".test"), new Pixel.Automation.Core.TestData.TestCase
                {
                    FixtureId = sixCaseFixtureId, TestCaseId = caseId, DisplayName = name, Order = index + 1,
                    IsMuted = false, TestDataId = null, ScriptFile = $"TestCases/{sixCaseFixtureId}/{caseId}/{caseId}.csx"
                });
                File.WriteAllText(Path.Combine(caseDirectory, caseId + ".csx"), "");
                nativeSerializer.Serialize(Path.Combine(caseDirectory, caseId + ".proc"), new Pixel.Automation.Core.Entity(name, "TestCase"));
            }
            nativeSerializer.Serialize(sixCaseFixtureFile, sixCaseFixture);
            nativeSerializer.Serialize(Path.Combine(sixCaseFixtureDirectory, sixCaseFixtureId + ".proc"),
                new Pixel.Automation.Core.Entity(sixCaseFixture.DisplayName, sixCaseFixtureId));
            var sixCaseReferencesPath = Path.Combine(project, "1.0.0.0", "References.ref");
            var sixCaseReferences = nativeSerializer.Deserialize<Pixel.Automation.Core.Models.ProjectReferences>(sixCaseReferencesPath);
            sixCaseReferences.Fixtures.Add(sixCaseFixtureId);
            nativeSerializer.Serialize(sixCaseReferencesPath, sixCaseReferences);

            var sixCaseTargetId = sixCaseIds[0];
            var sixCaseSiblingIds = sixCaseIds.Skip(1).ToArray();
            var sixCaseSiblingBytes = sixCaseSiblingIds.SelectMany(id => new[]
            {
                Path.Combine(sixCaseFixtureDirectory, id, id + ".test"),
                Path.Combine(sixCaseFixtureDirectory, id, id + ".proc")
            }).ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
            var sixCaseAttachKey = "verify-six-case-attachment";
            var sixCaseMarkdown = MakeCaseMarkdown(sixCaseAttachKey, sixCaseFixtureId);
            var sixCaseMarkdownPath = Path.Combine(scratch, "six-case-attachment.md");
            var sixCaseInputPath = Path.Combine(scratch, "six-case-attachment.json");
            var sixCasePlanPath = Path.Combine(scratch, "six-case-attachment-plan.json");
            var explicitVersionConflictInputPath = Path.Combine(scratch, "six-case-explicit-version-conflict.json");
            var explicitVersionConflictPlanPath = Path.Combine(scratch, "six-case-explicit-version-conflict-plan.json");
            var sixCaseReportPath = Path.Combine(scratch, "six-case-attachment-report.json");
            var operationContextDirectory = Path.Combine(scratch, "six-case-operation-context");
            Directory.CreateDirectory(operationContextDirectory);
            File.Copy(Path.Combine(contextDirectory, "context.json"), Path.Combine(operationContextDirectory, "context.json"));
            File.WriteAllText(sixCaseMarkdownPath, sixCaseMarkdown);
            SpecJson.Write(sixCaseInputPath, MakeCaseInput(sixCaseAttachKey));
            var sixCaseAttachArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", sixCaseFixtureId,
                "--case-id", sixCaseTargetId, "--markdown", sixCaseMarkdownPath, "--spec", sixCaseInputPath, "--context", operationContextDirectory };
            SpecJson.Write(explicitVersionConflictInputPath, MakeCaseInput(sixCaseAttachKey, explicitVersionConflict: true));
            var explicitVersionConflictSnapshot = Snapshot(project);
            var explicitVersionConflict = RunCli("case-attach-plan", ["--project", project, "--version", "1.0.0.0", "--fixture-id", sixCaseFixtureId,
                "--case-id", sixCaseTargetId, "--markdown", sixCaseMarkdownPath, "--spec", explicitVersionConflictInputPath,
                "--context", operationContextDirectory, "--out", explicitVersionConflictPlanPath]);
            Assert.That(explicitVersionConflict.ExitCode, Is.EqualTo(2), explicitVersionConflict.Output);
            Assert.That(explicitVersionConflict.Output, Does.Contain("CONTROL_VERSION_CONFLICT"));
            Assert.That(Snapshot(project), Is.EqualTo(explicitVersionConflictSnapshot), "An explicit version disagreement must not write the project.");
            var sixCasePlanResult = RunCli("case-attach-plan", [.. sixCaseAttachArgs, "--out", sixCasePlanPath]);
            Assert.That(sixCasePlanResult.ExitCode, Is.Zero, sixCasePlanResult.Output);
            var sixCasePlan = SpecJson.Read<CaseSpecificationAttachmentPlan>(sixCasePlanPath);
            Assert.That(sixCasePlan.CaseId, Is.EqualTo(sixCaseTargetId));
            static IEnumerable<StepSpec> FlattenAttachmentSteps(IEnumerable<StepSpec> steps)
            {
                foreach (var step in steps)
                {
                    yield return step;
                    foreach (var nested in FlattenAttachmentSteps(step.Slots.Values.SelectMany(slot => slot))) yield return nested;
                }
            }
            var resolvedSteps = FlattenAttachmentSteps(sixCasePlan.ProposedWorkflow.Steps).ToArray();
            var resolvedSubmit = resolvedSteps.Single(step => step.Key == "click-submit");
            var resolvedTicker = resolvedSteps.Single(step => step.Key == "check-ticker");
            Assert.That(resolvedSubmit.Control, Is.EqualTo(application.ApplicationId + "/" + controlIds[0] + "@9.8.7"),
                "CLI attachment review returns the resolved direct identity-only binding.");
            Assert.That(resolvedTicker.ControlPath.Single().Resource,
                Is.EqualTo(application.ApplicationId + "/" + controlIds[1] + "@1.10.0.0"),
                "CLI attachment review returns the resolved nested identity-only binding.");
            var refreshUnrelatedApp = RunCli("catalog", ["--pixel-home", scratch, "--applications", Path.Combine(scratch, "Applications"),
                "--out", contextDirectory, "--application-ids", unrelatedApplication.ApplicationId]);
            Assert.That(refreshUnrelatedApp.ExitCode, Is.Zero, refreshUnrelatedApp.Output);

            var selectedCapturePath = Path.Combine(scratch, "Applications", application.ApplicationId, "Controls", controlIds[1],
                "1.10.0.0", controlIds[1] + ".dat");
            var selectedCaptureEvidence = sixCasePlan.SelectedControlCaptures!;
            Assert.That(selectedCaptureEvidence.Single(item => item.ControlId == controlIds[1]).Version, Is.EqualTo("1.10.0.0"),
                "Unpinned selection uses native numeric version ordering: 1.10.0.0 is newer than 1.2.0.0.");
            Assert.That(selectedCaptureEvidence.Single(item => item.ControlId == controlIds[1]).Disposition, Is.EqualTo("proposed pin"));
            var approvedProjectSnapshot = Snapshot(project);

            // A soft-deleted native app must invalidate the approved capture binding before publication.
            var applicationFileBytes = File.ReadAllBytes(application.ApplicationFile);
            var applicationFileTime = File.GetLastWriteTimeUtc(application.ApplicationFile);
            try
            {
                var deletedApplication = System.Text.Json.Nodes.JsonNode.Parse(applicationFileBytes)!.AsObject();
                deletedApplication["IsDeleted"] = true;
                File.WriteAllText(application.ApplicationFile, deletedApplication.ToJsonString());
                var deletedApplicationApply = RunCli("case-attach-apply", [.. sixCaseAttachArgs, "--plan", sixCasePlanPath,
                    "--out", Path.Combine(scratch, "deleted-application-apply.json")]);
                Assert.That(deletedApplicationApply.ExitCode, Is.Not.Zero, deletedApplicationApply.Output);
                Assert.That(deletedApplicationApply.Output, Does.Contain("CONTROL_APPLICATION_UNAVAILABLE").And.Contain(application.ApplicationId));
                Assert.That(Snapshot(project), Is.EqualTo(approvedProjectSnapshot), "A deleted application must reject apply without native project writes.");
            }
            finally
            {
                File.WriteAllBytes(application.ApplicationFile, applicationFileBytes);
                File.SetLastWriteTimeUtc(application.ApplicationFile, applicationFileTime);
            }

            // Same-size and same-timestamp content changes are detected from the approved digest.
            var originalCaptureBytes = File.ReadAllBytes(selectedCapturePath);
            var originalCaptureTime = File.GetLastWriteTimeUtc(selectedCapturePath);
            try
            {
                var captureText = Encoding.UTF8.GetString(originalCaptureBytes);
                Assert.That(captureText, Does.Contain("Stock Search Control 1"));
                File.WriteAllText(selectedCapturePath, captureText.Replace("Stock Search Control 1", "Stock Search Control X", StringComparison.Ordinal));
                File.SetLastWriteTimeUtc(selectedCapturePath, originalCaptureTime);
                Assert.That(new FileInfo(selectedCapturePath).Length, Is.EqualTo(originalCaptureBytes.Length));
                Assert.That(File.GetLastWriteTimeUtc(selectedCapturePath), Is.EqualTo(originalCaptureTime));
                var staleCaptureApply = RunCli("case-attach-apply", [.. sixCaseAttachArgs, "--plan", sixCasePlanPath,
                    "--out", Path.Combine(scratch, "stale-capture-apply.json")]);
                Assert.That(staleCaptureApply.ExitCode, Is.Not.Zero, staleCaptureApply.Output);
                Assert.That(staleCaptureApply.Output, Does.Contain("CONTROL_CAPTURE_CHANGED"));
                Assert.That(Snapshot(project), Is.EqualTo(approvedProjectSnapshot), "Stale capture rejection must not change native project files.");
            }
            finally
            {
                File.WriteAllBytes(selectedCapturePath, originalCaptureBytes);
                File.SetLastWriteTimeUtc(selectedCapturePath, originalCaptureTime);
            }

            // A selected control moving to another screen invalidates its saved capture evidence.
            var appFileBytes = File.ReadAllBytes(application.ApplicationFile);
            var appFileTime = File.GetLastWriteTimeUtc(application.ApplicationFile);
            try
            {
                var appJson = System.Text.Json.Nodes.JsonNode.Parse(appFileBytes)!.AsObject();
                var screens = appJson["Screens"]!.AsArray();
                var search = screens.Single(node => node!["ScreenName"]!.GetValue<string>() == "Search")!.AsObject();
                var available = search["AvailableControls"]!.AsArray();
                for (var index = available.Count - 1; index >= 0; index--)
                    if (available[index]!.GetValue<string>() == controlIds[1]) available.RemoveAt(index);
                screens.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["ScreenName"] = "Moved Control Screen", ["ScreenId"] = Guid.NewGuid().ToString("D"),
                    ["AvailableControls"] = new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(controlIds[1]))
                });
                File.WriteAllText(application.ApplicationFile, appJson.ToJsonString());
                File.SetLastWriteTimeUtc(application.ApplicationFile, appFileTime);
                var movedApply = RunCli("case-attach-apply", [.. sixCaseAttachArgs, "--plan", sixCasePlanPath,
                    "--out", Path.Combine(scratch, "moved-screen-apply.json")]);
                Assert.That(movedApply.ExitCode, Is.Not.Zero, movedApply.Output);
                Assert.That(movedApply.Output, Does.Contain("CONTROL_CAPTURE_CHANGED"));
                Assert.That(Snapshot(project), Is.EqualTo(approvedProjectSnapshot), "Screen drift rejection must not change native project files.");
            }
            finally
            {
                File.WriteAllBytes(application.ApplicationFile, appFileBytes);
                File.SetLastWriteTimeUtc(application.ApplicationFile, appFileTime);
            }

            // A newer capture changes unpinned selection and requires a new approval.
            var newestCapturePath = Path.Combine(scratch, "Applications", application.ApplicationId, "Controls", controlIds[1],
                "1.11.0.0", controlIds[1] + ".dat");
            var newestJson = System.Text.Json.Nodes.JsonNode.Parse(originalCaptureBytes)!.AsObject();
            newestJson["Version"] = "1.11.0.0";
            Directory.CreateDirectory(Path.GetDirectoryName(newestCapturePath)!);
            File.WriteAllText(newestCapturePath, newestJson.ToJsonString());
            try
            {
                var newerApply = RunCli("case-attach-apply", [.. sixCaseAttachArgs, "--plan", sixCasePlanPath,
                    "--out", Path.Combine(scratch, "newer-capture-apply.json")]);
                Assert.That(newerApply.ExitCode, Is.Not.Zero, newerApply.Output);
                Assert.That(newerApply.Output, Does.Contain("CONTROL_CAPTURE_CHANGED"));
                Assert.That(Snapshot(project), Is.EqualTo(approvedProjectSnapshot), "Newer-version rejection must not change native project files.");
            }
            finally { File.Delete(newestCapturePath); }

            var sixCaseApplyResult = RunCli("case-attach-apply", [.. sixCaseAttachArgs, "--plan", sixCasePlanPath, "--out", sixCaseReportPath]);
            Assert.That(sixCaseApplyResult.ExitCode, Is.Zero, sixCaseApplyResult.Output);
            Assert.That(SpecJson.Read<CaseSpecificationAttachmentPlan>(sixCaseReportPath).CaseId, Is.EqualTo(sixCaseTargetId));
            foreach (var (path, bytes) in sixCaseSiblingBytes)
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes), $"The first attachment must not modify sibling file '{path}'.");
            var restoreSharedAppContext = RunCli("catalog", ["--pixel-home", scratch, "--applications", Path.Combine(scratch, "Applications"),
                "--out", contextDirectory, "--application-ids", application.ApplicationId]);
            Assert.That(restoreSharedAppContext.ExitCode, Is.Zero, restoreSharedAppContext.Output);

            var pinnedInspectionPath = Path.Combine(scratch, "post-attach-pins.json");
            var pinnedInspectionResult = RunCli("project-inspect", ["--project", project, "--version", "1.0.0.0", "--out", pinnedInspectionPath]);
            Assert.That(pinnedInspectionResult.ExitCode, Is.Zero, pinnedInspectionResult.Output);
            Assert.That(SpecJson.Read<ProjectInspection>(pinnedInspectionPath).ControlPins.Single(item => item.ControlId == controlIds[1]).Version,
                Is.EqualTo("1.10.0.0"));

            // With a healthy pin, live validation reads only the exact pinned capture version.
            var pinnedSecondKey = "verify-six-case-pinned-attachment";
            var pinnedSecondMarkdown = MakeCaseMarkdown(pinnedSecondKey, sixCaseFixtureId);
            var pinnedSecondMarkdownPath = Path.Combine(scratch, "pinned-second-case.md");
            var pinnedSecondInputPath = Path.Combine(scratch, "pinned-second-case.json");
            var pinnedSecondPlanPath = Path.Combine(scratch, "pinned-second-case-plan.json");
            var pinnedSecondReportPath = Path.Combine(scratch, "pinned-second-case-report.json");
            File.WriteAllText(pinnedSecondMarkdownPath, pinnedSecondMarkdown);
            SpecJson.Write(pinnedSecondInputPath, MakeCaseInput(pinnedSecondKey));
            var pinnedSecondCaseId = sixCaseIds[1];
            var pinnedSecondArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", sixCaseFixtureId,
                "--case-id", pinnedSecondCaseId, "--markdown", pinnedSecondMarkdownPath, "--spec", pinnedSecondInputPath,
                "--context", operationContextDirectory };
            var pinnedSecondPlanResult = RunCli("case-attach-plan", [.. pinnedSecondArgs, "--out", pinnedSecondPlanPath]);
            Assert.That(pinnedSecondPlanResult.ExitCode, Is.Zero, pinnedSecondPlanResult.Output);
            var pinnedSecondPlan = SpecJson.Read<CaseSpecificationAttachmentPlan>(pinnedSecondPlanPath);
            var selectedPinnedEvidence = pinnedSecondPlan.SelectedControlCaptures!.Single(item => item.ControlId == controlIds[1]);
            Assert.That(selectedPinnedEvidence.Version, Is.EqualTo("1.10.0.0"));
            Assert.That(selectedPinnedEvidence.Disposition, Is.EqualTo("existing pin"));
            var pinnedCapturePath = selectedCapturePath;
            var newerPinnedCapturePath = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(pinnedCapturePath)!)!, "1.11.0.0", controlIds[1] + ".dat");
            Directory.CreateDirectory(Path.GetDirectoryName(newerPinnedCapturePath)!);
            File.WriteAllText(newerPinnedCapturePath, "{ malformed newer capture that must not be read for a pinned control");
            var pinnedApply = RunCli("case-attach-apply", [.. pinnedSecondArgs, "--plan", pinnedSecondPlanPath, "--out", pinnedSecondReportPath]);
            Assert.That(pinnedApply.ExitCode, Is.Zero, pinnedApply.Output);
            Assert.That(SpecJson.Read<CaseSpecificationAttachmentPlan>(pinnedSecondReportPath).SelectedControlCaptures!
                .Single(item => item.ControlId == controlIds[1]).Version, Is.EqualTo("1.10.0.0"));
            File.Delete(newerPinnedCapturePath);

            // A deleted pinned file is never replaced by the available newer capture.
            var referencesPathForDeletedPin = Path.Combine(project, "1.0.0.0", "References.ref");
            var referencesBeforeDeletedPinCheck = File.ReadAllBytes(referencesPathForDeletedPin);
            var projectBeforeDeletedPinCheck = Snapshot(project);
            var deletedPinnedBytes = File.ReadAllBytes(pinnedCapturePath);
            try
            {
                var deletedPinnedJson = System.Text.Json.Nodes.JsonNode.Parse(deletedPinnedBytes)!.AsObject();
                deletedPinnedJson["IsDeleted"] = true;
                File.WriteAllText(pinnedCapturePath, deletedPinnedJson.ToJsonString());
                var deletedCaseKey = "verify-six-case-deleted-pin";
                var deletedMarkdownPath = Path.Combine(scratch, "deleted-pin-case.md");
                var deletedInputPath = Path.Combine(scratch, "deleted-pin-case.json");
                File.WriteAllText(deletedMarkdownPath, MakeCaseMarkdown(deletedCaseKey, sixCaseFixtureId));
                SpecJson.Write(deletedInputPath, MakeCaseInput(deletedCaseKey));
                var deletedPinPlan = RunCli("case-attach-plan", ["--project", project, "--version", "1.0.0.0", "--fixture-id", sixCaseFixtureId,
                    "--case-id", sixCaseIds[2], "--markdown", deletedMarkdownPath, "--spec", deletedInputPath,
                    "--context", operationContextDirectory, "--out", Path.Combine(scratch, "deleted-pin-plan.json")]);
                Assert.That(deletedPinPlan.ExitCode, Is.Not.Zero);
                Assert.That(deletedPinPlan.Output, Does.Contain("CONTROL_PINNED_CAPTURE_UNAVAILABLE").And.Contain(application.ApplicationId)
                    .And.Contain(controlIds[1]).And.Contain("1.10.0.0"));
                Assert.That(File.ReadAllBytes(referencesPathForDeletedPin), Is.EqualTo(referencesBeforeDeletedPinCheck));
                Assert.That(Snapshot(project), Is.EqualTo(projectBeforeDeletedPinCheck));
            }
            finally { File.WriteAllBytes(pinnedCapturePath, deletedPinnedBytes); }

            var sixCaseTargetMetadata = nativeSerializer.Deserialize<Pixel.Automation.Core.TestData.TestCase>(
                Path.Combine(sixCaseFixtureDirectory, sixCaseTargetId, sixCaseTargetId + ".test"));
            Assert.That(sixCaseTargetMetadata.TestDataId, Is.EqualTo(source.Id));
            var sixCaseVerifyDirectory = Path.Combine(scratch, "six-case-verify");
            var sixCaseVerify = RunCli("verify", ["--project", project, "--context", contextDirectory, "--out", sixCaseVerifyDirectory]);
            Assert.That(sixCaseVerify.ExitCode, Is.Zero, sixCaseVerify.Output);
            Assert.That(sixCaseVerify.Output, Does.Contain("runnable"));
            Assert.That(SpecJson.Read<AuthoringReport>(Path.Combine(sixCaseVerifyDirectory, "report.json")).ProjectState, Is.EqualTo("runnable"));
            var sixCaseReadPath = Path.Combine(scratch, "six-case-readback.json");
            var sixCaseRead = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", sixCaseFixtureId,
                "--case-id", sixCaseTargetId, "--out", sixCaseReadPath]);
            Assert.That(sixCaseRead.ExitCode, Is.Zero, sixCaseRead.Output);
            var sixCaseReadback = SpecJson.Read<SpecificationReadback>(sixCaseReadPath);
            Assert.That(sixCaseReadback.EditableDocument!.Draft.SpecificationKey, Is.EqualTo(sixCaseAttachKey));
            Assert.That(sixCaseReadback.EditableDocument!.SourceText, Is.EqualTo(sixCaseMarkdown));
            Assert.That(sixCaseReadback.AppliedSnapshot!.SourceText, Is.EqualTo(sixCaseMarkdown));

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

            // B4: a genuine separate CLI process saves a scoped approval, then another process applies it.
            // Simulate the unrelated Designer edit directly in the native process file so this remains deterministic.
            var attachedBaseline = new SpecificationStore().ReadCaseWorkflowBaseline(project, "1.0.0.0", fixtureId, attachCaseId).Baseline!;
            var openResultId = attachedBaseline.Steps.Single(step => step.SpecStepKey == "open-result")
                .OwnedComponents.Single(component => component.OwnershipKind == "action").NativeComponentId;
            var attachedProcessPath = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, attachCaseId, attachCaseId + ".proc");
            var designerTree = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(attachedProcessPath))!;
            FindNativeNode(designerTree, openResultId)!["DesignerOnlyValue"] = "keep unrelated Designer change";
            File.WriteAllText(attachedProcessPath, designerTree.ToJsonString());
            var siblingHashesBeforeEdit = HashCaseTrees(project, "1.0.0.0", fixtureId, firstPlan.CaseId, staleCaseId);

            const string cliEditedStepText = "Check the first result ticker equals ACME.";
            var cliEditedFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + cliEditedStepText)));
            var cliEditedMarkdown = caseMarkdown
                .Replace("3. Check that the ticker displayed in the first result equals the row's `Ticker`.", "3. " + cliEditedStepText, StringComparison.Ordinal)
                .Replace("sha256:e66478636d809824eb26f36ff9f50870889be57c504caec9db3f20e6c6565a8b", cliEditedFingerprint, StringComparison.Ordinal)
                .Replace("| check-ticker | Text of `first-result-ticker` | equals | Row field `Ticker` |",
                    "| check-ticker | Text of `first-result-ticker` | equals | Literal: \"ACME\" |", StringComparison.Ordinal);
            var cliEditedMarkdownPath = Path.Combine(scratch, "scoped-edit.md");
            var cliEditedInputPath = Path.Combine(scratch, "scoped-edit.json");
            File.WriteAllText(cliEditedMarkdownPath, cliEditedMarkdown);
            var cliEditedWorkflow = MakeCaseInput(caseKey);
            var checkActionForCli = cliEditedWorkflow.Fixtures[0].Tests[0].Steps[0].Slots["Children"].Single(step => step.Key == "check-ticker");
            checkActionForCli.Name = "CLI revised check action";
            SpecJson.Write(cliEditedInputPath, cliEditedWorkflow);
            var editArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", attachCaseId, "--markdown", cliEditedMarkdownPath, "--spec", cliEditedInputPath, "--context", contextDirectory };
            var cliEditPlanPath = Path.Combine(scratch, "scoped-edit-plan.json");
            var cliEditPlanned = RunCli("case-edit-plan", [.. editArgs, "--out", cliEditPlanPath]);
            Assert.That(cliEditPlanned.ExitCode, Is.Zero, cliEditPlanned.Output);
            var cliEditPlan = SpecJson.Read<CaseEditPlan>(cliEditPlanPath);
            Assert.That(cliEditPlan.CaseId, Is.EqualTo(attachCaseId));
            Assert.That(cliEditPlan.ChangedStepKey, Is.EqualTo("check-ticker"));
            Assert.That(cliEditPlan.NewChecks.Single().Literal!.Value.GetString(), Is.EqualTo("ACME"));
            Assert.That(cliEditPlan.ConflictStatus, Is.EqualTo("clear"));
            Assert.That(cliEditPlan.StagedNativeProcessJson, Does.Contain("keep unrelated Designer change"));
            var cliEditAppliedPath = Path.Combine(scratch, "scoped-edit-applied.json");
            var cliEditApplied = RunCli("case-edit-apply", [.. editArgs, "--plan", cliEditPlanPath, "--out", cliEditAppliedPath]);
            Assert.That(cliEditApplied.ExitCode, Is.Zero, cliEditApplied.Output);
            var cliEditReport = SpecJson.Read<CaseEditPlan>(cliEditAppliedPath);
            Assert.That(cliEditReport.CaseId, Is.EqualTo(attachCaseId));
            Assert.That(SpecJson.Read<CaseWorkflowBaseline>(Path.Combine(project, cliEditReport.ProposedWrites.Single(change =>
                change.Path.EndsWith("/workflow-baseline.json", StringComparison.Ordinal)).Path.Replace('/', Path.DirectorySeparatorChar)))
                .AppliedMarkdownSha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cliEditedMarkdown)))));
            var editReadbackPath = Path.Combine(scratch, "scoped-edit-readback.json");
            var editRead = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", attachCaseId, "--out", editReadbackPath]);
            Assert.That(editRead.ExitCode, Is.Zero, editRead.Output);
            var editReadback = SpecJson.Read<SpecificationReadback>(editReadbackPath);
            Assert.That(editReadback.EditableDocument!.SourceText, Is.EqualTo(cliEditedMarkdown));
            Assert.That(editReadback.AppliedSnapshot!.Draft.Checks!.Single().Literal!.Value.GetString(), Is.EqualTo("ACME"));
            Assert.That(File.ReadAllText(attachedProcessPath), Does.Contain("keep unrelated Designer change"));
            foreach (var path in cliEditPlan.ProposedWrites.Where(change => change.Path.EndsWith("/editable.md", StringComparison.Ordinal) ||
                         change.Path.EndsWith("/applied.md", StringComparison.Ordinal)).Select(change => change.Path))
                markdownBeforeCaptureRename[path] = File.ReadAllBytes(Path.Combine(project, path.Replace('/', Path.DirectorySeparatorChar)));
            Assert.That(HashCaseTrees(project, "1.0.0.0", fixtureId, firstPlan.CaseId, staleCaseId), Is.EqualTo(siblingHashesBeforeEdit));

            // A separate plan and apply process must reject an altered or stale saved approval without writing.
            const string nextStepText = "Check the first result ticker equals NVDA.";
            var nextFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + nextStepText)));
            var nextMarkdown = cliEditedMarkdown.Replace(cliEditedStepText, nextStepText, StringComparison.Ordinal)
                .Replace(cliEditedFingerprint, nextFingerprint, StringComparison.Ordinal)
                .Replace("Literal: \"ACME\"", "Literal: \"NVDA\"", StringComparison.Ordinal);
            var nextMarkdownPath = Path.Combine(scratch, "stale-edit.md");
            File.WriteAllText(nextMarkdownPath, nextMarkdown);
            var nextWorkflow = MakeCaseInput(caseKey, "NVDA");
            nextWorkflow.Fixtures[0].Tests[0].Steps[0].Slots["Children"].Single(step => step.Key == "check-ticker").Name = "Second check revision";
            var nextWorkflowPath = Path.Combine(scratch, "stale-edit.json");
            SpecJson.Write(nextWorkflowPath, nextWorkflow);
            var nextArgs = editArgs.ToArray();
            nextArgs[Array.IndexOf(nextArgs, "--markdown") + 1] = nextMarkdownPath;
            nextArgs[Array.IndexOf(nextArgs, "--spec") + 1] = nextWorkflowPath;
            var staleEditPlanPath = Path.Combine(scratch, "stale-edit-plan.json");
            var staleEditPlanned = RunCli("case-edit-plan", [.. nextArgs, "--out", staleEditPlanPath]);
            Assert.That(staleEditPlanned.ExitCode, Is.Zero, staleEditPlanned.Output);
            var savedEditApproval = SpecJson.Read<CaseEditPlan>(staleEditPlanPath);
            var alteredEditPath = Path.Combine(scratch, "altered-edit-plan.json");
            SpecJson.Write(alteredEditPath, savedEditApproval with { ChangedStepKey = "altered-step" });
            var beforeAlteredEdit = Snapshot(project);
            var alteredEdit = RunCli("case-edit-apply", [.. nextArgs, "--plan", alteredEditPath, "--out", Path.Combine(scratch, "altered-edit-report.json")]);
            Assert.That(alteredEdit.ExitCode, Is.EqualTo(2), alteredEdit.Output);
            Assert.That(ReadDiagnosticCode(alteredEdit), Is.EqualTo("CASE_EDIT_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeAlteredEdit));
            var staleMarker = Path.Combine(project, "1.0.0.0", "b4-stale-marker.txt");
            File.WriteAllText(staleMarker, "changed after approval");
            var beforeStaleEdit = Snapshot(project);
            var staleEdit = RunCli("case-edit-apply", [.. nextArgs, "--plan", staleEditPlanPath, "--out", Path.Combine(scratch, "stale-edit-report.json")]);
            Assert.That(staleEdit.ExitCode, Is.EqualTo(2), staleEdit.Output);
            Assert.That(ReadDiagnosticCode(staleEdit), Is.EqualTo("STALE_REVISION"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeStaleEdit));
            File.Delete(staleMarker);

            // The independent overlap is in the selected submit step, so its review must be blocked.
            const string submitRevisionText = "Submit the search now.";
            var submitRevisionFingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("case\n" + submitRevisionText)));
            var submitMarkdown = cliEditedMarkdown.Replace("2. Submit the search.", "2. " + submitRevisionText, StringComparison.Ordinal)
                .Replace("sha256:4528a2b12b3949e152f4105dada898966502c3b43cb85193e85c1e5d33a18874", submitRevisionFingerprint, StringComparison.Ordinal);
            var submitMarkdownPath = Path.Combine(scratch, "overlap-edit.md");
            File.WriteAllText(submitMarkdownPath, submitMarkdown);
            var submitWorkflow = MakeCaseInput(caseKey);
            submitWorkflow.Fixtures[0].Tests[0].Steps[0].Slots["Children"].Single(step => step.Key == "check-ticker").Name = "CLI revised check action";
            submitWorkflow.Fixtures[0].Tests[0].Steps[0].Slots["Children"].Single(step => step.Key == "click-submit").Name = "Updated submit action";
            var submitWorkflowPath = Path.Combine(scratch, "overlap-edit.json");
            SpecJson.Write(submitWorkflowPath, submitWorkflow);
            var submitArgs = editArgs.ToArray();
            submitArgs[Array.IndexOf(submitArgs, "--markdown") + 1] = submitMarkdownPath;
            submitArgs[Array.IndexOf(submitArgs, "--spec") + 1] = submitWorkflowPath;
            var selectedSubmit = attachedBaseline.Steps.Single(step => step.SpecStepKey == "submit-search")
                .OwnedComponents.Single(component => component.OwnershipKind == "action").NativeComponentId;
            var overlapTree = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(attachedProcessPath))!;
            FindNativeNode(overlapTree, selectedSubmit)!["DesignerOnlyValue"] = "overlapping Designer change";
            File.WriteAllText(attachedProcessPath, overlapTree.ToJsonString());
            var overlapPlanPath = Path.Combine(scratch, "overlap-plan.json");
            var overlapPlanned = RunCli("case-edit-plan", [.. submitArgs, "--out", overlapPlanPath]);
            Assert.That(overlapPlanned.ExitCode, Is.Zero, overlapPlanned.Output);
            var overlapPlan = SpecJson.Read<CaseEditPlan>(overlapPlanPath);
            Assert.That(overlapPlan.ConflictStatus, Is.EqualTo("conflict"));
            Assert.That(overlapPlan.ConflictDetail, Does.Contain("submit-search").And.Contain("overlapping Designer change"));
            var beforeOverlapApply = Snapshot(project);
            var overlapApply = RunCli("case-edit-apply", [.. submitArgs, "--plan", overlapPlanPath, "--out", Path.Combine(scratch, "overlap-apply.json")]);
            Assert.That(overlapApply.ExitCode, Is.EqualTo(2), overlapApply.Output);
            Assert.That(ReadDiagnosticCode(overlapApply), Is.EqualTo("CASE_EDIT_CONFLICT"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeOverlapApply));

            // Full regeneration has distinct plan/apply commands and a distinct approval payload type.
            var regenerationMarkdownPath = Path.Combine(scratch, "regeneration.md");
            var regenerationInputPath = Path.Combine(scratch, "regeneration.json");
            var regenerationCaseId = AddManualCase("Manual regeneration target");
            File.WriteAllText(regenerationMarkdownPath, MakeCaseMarkdown(staleKey));
            SpecJson.Write(regenerationInputPath, MakeCaseInput(staleKey));
            var regenerationArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", regenerationCaseId, "--markdown", regenerationMarkdownPath, "--spec", regenerationInputPath, "--context", contextDirectory };
            var regenerationPlanPath = Path.Combine(scratch, "regeneration-plan.json");
            var regenerationPlanned = RunCli("case-regenerate-plan", [.. regenerationArgs, "--out", regenerationPlanPath]);
            Assert.That(regenerationPlanned.ExitCode, Is.Zero, regenerationPlanned.Output);
            var regenerationPlan = SpecJson.Read<CaseRegenerationPlan>(regenerationPlanPath);
            Assert.That(regenerationPlan.Operation, Is.EqualTo("case-regeneration"));
            Assert.That(regenerationPlan.CaseId, Is.EqualTo(regenerationCaseId));
            Assert.That(regenerationPlan.BaselineMissing, Is.True);
            var wrongRegenerationApproval = Path.Combine(scratch, "wrong-regeneration-approval.json");
            SpecJson.Write(wrongRegenerationApproval, savedEditApproval);
            var regenerationPreflight = Snapshot(project);
            var wrongRegenerationApply = RunCli("case-regenerate-apply", [.. regenerationArgs, "--plan", wrongRegenerationApproval, "--out", Path.Combine(scratch, "wrong-regeneration.json")]);
            Assert.That(wrongRegenerationApply.ExitCode, Is.EqualTo(2), wrongRegenerationApply.Output);
            Assert.That(ReadDiagnosticCode(wrongRegenerationApply), Is.EqualTo("CASE_REGENERATION_APPROVAL_REQUIRED"));
            Assert.That(Snapshot(project), Is.EqualTo(regenerationPreflight));
            var regenerationReportPath = Path.Combine(scratch, "regeneration-applied.json");
            var regenerationApply = RunCli("case-regenerate-apply", [.. regenerationArgs, "--plan", regenerationPlanPath, "--out", regenerationReportPath],
                new Dictionary<string, string> { ["PIXEL_AUTHORING_TEST_FAIL_CASE_REGENERATION_REPORT_WRITE"] = "1" });
            Assert.That(regenerationApply.ExitCode, Is.EqualTo(1), regenerationApply.Output);
            Assert.That(regenerationApply.Output, Does.Contain("CASE_REGENERATION_APPLIED_REPORT_FAILED").And.Contain("committed")
                .And.Contain(regenerationCaseId).And.Contain("spec-read --project"));
            Assert.That(File.Exists(regenerationReportPath), Is.False);
            var regeneratedReadPath = Path.Combine(scratch, "regenerated-readback.json");
            var regeneratedReadResult = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", regenerationCaseId, "--out", regeneratedReadPath]);
            Assert.That(regeneratedReadResult.ExitCode, Is.Zero, regeneratedReadResult.Output);
            var regeneratedDocuments = SpecJson.Read<SpecificationReadback>(regeneratedReadPath);
            Assert.That(regeneratedDocuments.EditableDocument!.SourceText, Is.EqualTo(MakeCaseMarkdown(staleKey)));
            Assert.That(regeneratedDocuments.AppliedSnapshot!.SourceText, Is.EqualTo(MakeCaseMarkdown(staleKey)));
            Assert.That(new SpecificationStore().ReadCaseWorkflowBaseline(project, "1.0.0.0", fixtureId, regenerationCaseId).Status,
                Is.EqualTo(CaseWorkflowBaselineStatus.Available));

            // Run the scoped case through the existing local runner and retain its report and workspace.
            var runWorkspace = Path.Combine(scratch, "b4-local-run");
            var runReportPath = Path.Combine(runWorkspace, "result.json");
            var localRun = RunCli("run-local", ["--project", project, "--version", "1.0.0.0", "--fixture", fixtureId,
                "--case", attachCaseId, "--runner", runner, "--applications", Path.Combine(scratch, "Applications"),
                "--workspace", runWorkspace, "--out", runReportPath], timeoutMilliseconds: 120_000);
            Assert.That(File.Exists(runReportPath), Is.True, localRun.Output);
            var localRunReport = SpecJson.Read<LocalRunReport>(runReportPath);
            Assert.That(localRunReport.CaseId, Is.EqualTo(attachCaseId));
            Assert.That(localRunReport.ExecutedRows, Is.EqualTo(1), JsonSerializer.Serialize(localRunReport, SpecJson.Options));
            Assert.That(localRunReport.Outcome, Is.EqualTo("passed"));
            Assert.That(localRunReport.Rows.Single().Outcome, Is.EqualTo("passed"));
            Assert.That(localRunReport.Diagnostics, Is.Empty);
            Assert.That(File.ReadAllText(attachedProcessPath), Does.Contain("ExpectToHaveTextActorComponent").And.Contain("\"DefaultValue\":\"ACME\""),
                "The selected ticker step must execute the configured native text assertion against the local capture.");
            Assert.That(localRunReport.EvidencePaths.GetValueOrDefault("runnerResults"), Is.Not.Null);
            TestContext.Progress.WriteLine($"M3-B4 local run: case={localRunReport.CaseId}; executedRows={localRunReport.ExecutedRows}; rowOutcomes={string.Join(',', localRunReport.Rows.Select(row => row.Outcome))}; outcome={localRunReport.Outcome}; evidence={localRunReport.EvidencePaths.GetValueOrDefault("runnerResults")}; diagnostics={string.Join(" | ", localRunReport.Diagnostics)}; process={localRun.Output}");
            if (Environment.GetEnvironmentVariable("PIXEL_AUTHORING_KEEP_B4_ARTIFACTS") == "1")
                TestContext.Progress.WriteLine($"M3-B4 scratch project and CLI reports retained at {scratch}");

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
            if (Environment.GetEnvironmentVariable("PIXEL_AUTHORING_KEEP_B4_ARTIFACTS") != "1" && Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        if (Environment.GetEnvironmentVariable("PIXEL_AUTHORING_KEEP_B4_ARTIFACTS") != "1")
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
            var markdown = EmptyLifecycleFixtureMarkdown("stock-search");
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
                            File.Exists(Path.Combine(projectDirectory, $"1.0.0.0/Specifications/Fixtures/{first.FixtureId}/lifecycle-baseline.json".Replace('/', Path.DirectorySeparatorChar))) &&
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
            Assert.That(File.Exists(Path.Combine(projectDirectory, $"1.0.0.0/Specifications/Fixtures/{first.FixtureId}/lifecycle-baseline.json".Replace('/', Path.DirectorySeparatorChar))), Is.False);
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

    [Test]
    public void FixtureLifecycleBaselineCapturesFourScopesAndReportsLegacyMissingWithoutWrites()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m3-c1-fixture-baseline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Fixture Baseline Project", Namespace = "Pixel.Generated.FixtureBaseline", Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.FixtureBaseline; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var project = Path.GetDirectoryName(scaffold.ProjectFile!)!;
            const string setupOnceText = "Launch Stock Portal.";
            const string setupPerRowText = "Open the Stock Search page.";
            string Fingerprint(string scope, string text) => "sha256:" + Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes(scope + "\n" + text)));
            var markdown = string.Join("\n", new[]
            {
                "# Stock Search", "", "<!-- pixel-spec v1 fixture stock-search -->", "", "## Setup once", "", $"1. {setupOnceText}", "",
                "## Setup for each data row", "", $"1. {setupPerRowText}", "", "## Teardown for each data row", "", "## Teardown once", "",
                "## Agent step map", "", "Fingerprints are SHA-256 of the exact step text plus its lifecycle scope.", "",
                "| Step key | Source | Fingerprint |", "| --- | --- | --- |",
                $"| launch-portal | setup once, step 1 | `{Fingerprint("setup once", setupOnceText)}` |",
                $"| open-search | setup for each data row, step 1 | `{Fingerprint("setup for each data row", setupPerRowText)}` |", "",
                "## Review details", "", "Fixture lifecycle ownership coverage.", "", "## Controls and prefabs", "",
                "### Application: Stock Portal", "", "Application ID: `33333333-3333-4333-8333-333333333333`", "", "#### Controls", "",
                "| Logical key | Label | Used by step keys | Native control ID |", "| --- | --- | --- | --- |"
            });
            StepSpec Hook(string key, string script, string? scenarioStepKey = null) => new()
            {
                Key = key,
                ScenarioStepKey = scenarioStepKey,
                Component = typeof(Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent).FullName!,
                Scripts = new() { ["ScriptFile"] = script }
            };
            var native = new AutomationSpec
            {
                Name = "Fixture Baseline Project", Namespace = "Pixel.Generated.FixtureBaseline", Version = "1.0.0.0",
                Fixtures = [new FixtureSpec
                {
                    Key = "stock-search",
                    OneTimeSetup = [Hook("implementation-launch", "var fixtureSetup = true;", "launch-portal")],
                    Setup = [Hook("open-search", "var rowSetup = true;")],
                    Tests = []
                }]
            };
            var planner = new FixtureSpecificationPlanner();
            var beforePlan = Snapshot(project);
            var plan = planner.Plan(project, "1.0.0.0", markdown, native, context);
            Assert.That(Snapshot(project), Is.EqualTo(beforePlan), "Planning must not publish a lifecycle baseline or native fixture.");
            var baselineRelative = $"1.0.0.0/Specifications/Fixtures/{plan.FixtureId}/lifecycle-baseline.json";
            Assert.That(plan.NativeChanges.Any(change => change.Path == baselineRelative && change.Operation == "add"), Is.True);
            planner.Apply(project, "1.0.0.0", markdown, native, context, plan);

            var beforeRead = Snapshot(project);
            var readback = new SpecificationStore().ReadFixtureLifecycleBaseline(project, "1.0.0.0", plan.FixtureId);
            Assert.That(readback.Status, Is.EqualTo(FixtureLifecycleBaselineStatus.Available));
            Assert.That(readback.Baseline, Is.Not.Null);
            Assert.That(readback.Baseline!.Scopes.Select(scope => scope.Scope), Is.EqualTo(new[]
                { "setup once", "setup for each data row", "teardown for each data row", "teardown once" }));
            Assert.That(readback.Baseline.Scopes.All(scope => scope.FixtureId == plan.FixtureId), Is.True);
            Assert.That(readback.Baseline.Scopes.Single(scope => scope.Scope == "setup once").Steps.Select(step => step.SpecStepKey), Is.EqualTo(new[] { "launch-portal" }));
            var launchStep = readback.Baseline.Scopes.Single(scope => scope.Scope == "setup once").Steps.Single();
            Assert.That(launchStep.ProvenanceKey, Is.EqualTo("implementation-launch"));
            Assert.That(launchStep.ProvenanceScenarioStepKey, Is.EqualTo("launch-portal"));
            using (var nativeStep = JsonDocument.Parse(launchStep.NativeContentJson))
                Assert.That(nativeStep.RootElement.GetProperty("Id").GetString(), Is.EqualTo(launchStep.NativeComponentId));
            Assert.That(readback.Baseline.Scopes.Single(scope => scope.Scope == "setup for each data row").Steps.Select(step => step.SpecStepKey), Is.EqualTo(new[] { "open-search" }));
            Assert.That(readback.Baseline.Scopes.Single(scope => scope.Scope == "teardown for each data row").Steps, Is.Empty);
            Assert.That(readback.Baseline.Scopes.Single(scope => scope.Scope == "teardown once").Steps, Is.Empty);
            Assert.That(readback.Baseline.Scopes.SelectMany(scope => scope.Steps).All(step =>
                !string.IsNullOrWhiteSpace(step.NativeComponentId) && !string.IsNullOrWhiteSpace(step.NativeContentJson)), Is.True);
            Assert.That(Snapshot(project), Is.EqualTo(beforeRead), "Readback must not modify the project.");

            var baselinePath = Path.Combine(project, baselineRelative.Replace('/', Path.DirectorySeparatorChar));
            var incompleteBaseline = SpecJson.Read<FixtureLifecycleBaseline>(baselinePath);
            incompleteBaseline.Scopes.Single(scope => scope.Scope == "setup once").Steps.Clear();
            SpecJson.Write(baselinePath, incompleteBaseline);
            var omittedKey = Assert.Throws<AuthoringException>(() =>
                new SpecificationStore().ReadFixtureLifecycleBaseline(project, "1.0.0.0", plan.FixtureId));
            Assert.That(omittedKey!.Diagnostic.Code, Is.EqualTo("FIXTURE_BASELINE_STEP_SET_MISMATCH"));
            Assert.That(omittedKey.Message, Does.Contain("launch-portal"));

            var mismatchScaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Missing Lifecycle Provenance", Namespace = "Pixel.Generated.MissingLifecycleProvenance", Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.MissingLifecycleProvenance; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "missing-provenance-seed"));
            Assert.That(mismatchScaffold.Success, Is.True, string.Join(Environment.NewLine, mismatchScaffold.Diagnostics));
            var mismatchProject = Path.GetDirectoryName(mismatchScaffold.ProjectFile!)!;
            var mismatchInput = new AutomationSpec
            {
                Name = "Missing Lifecycle Provenance", Namespace = "Pixel.Generated.MissingLifecycleProvenance", Version = "1.0.0.0",
                Fixtures = [new FixtureSpec { Key = "stock-search", Tests = [] }]
            };
            var mismatchPlanner = new FixtureSpecificationPlanner();
            var mismatchPlan = mismatchPlanner.Plan(mismatchProject, "1.0.0.0", markdown, mismatchInput, context);
            var mismatchBefore = Snapshot(mismatchProject);
            var missingMapping = Assert.Throws<AuthoringException>(() => mismatchPlanner.Apply(mismatchProject, "1.0.0.0",
                markdown, mismatchInput, context, mismatchPlan));
            Assert.That(missingMapping!.Diagnostic.Code, Is.EqualTo("FIXTURE_BASELINE_OWNERSHIP_MISSING"));
            Assert.That(missingMapping.Message, Does.Contain("launch-portal"));
            Assert.That(Snapshot(mismatchProject), Is.EqualTo(mismatchBefore));
            Assert.That(Directory.Exists(Path.Combine(mismatchProject, "1.0.0.0", "TestCases", mismatchPlan.FixtureId)), Is.False);
            Assert.That(File.Exists(Path.Combine(mismatchProject, mismatchPlan.AppliedSnapshotPath.Replace('/', Path.DirectorySeparatorChar))), Is.False);
            Assert.That(File.Exists(Path.Combine(mismatchProject, $"1.0.0.0/Specifications/Fixtures/{mismatchPlan.FixtureId}/lifecycle-baseline.json".Replace('/', Path.DirectorySeparatorChar))), Is.False);

            var legacyOutput = Path.Combine(scratch, "legacy-seed");
            var legacy = new ProjectExporter().Export(new AutomationSpec
            {
                Name = "Legacy Fixture", Namespace = "Pixel.Generated.LegacyFixture", Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.LegacyFixture; public class ProcessDataModel {}" },
                DataSources = [new DataSourceSpec { Key = "empty", Name = "Empty", RowType = "Pixel.Generated.LegacyFixture.ProcessDataModel",
                    Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }" }],
                Fixtures = [new FixtureSpec { Key = "legacy", Tests = [new TestSpec { Key = "legacy-case", DataSource = "empty" }] }]
            }, context, legacyOutput);
            Assert.That(legacy.Success, Is.True, string.Join(Environment.NewLine, legacy.Diagnostics));
            var legacyProject = Path.GetDirectoryName(legacy.ProjectFile!)!;
            var legacyFixtureId = new ProjectInspectionService().Inspect(legacyProject, "1.0.0.0").Fixtures.Single().Id;
            var legacyBeforeRead = Snapshot(legacyProject);
            var missing = new SpecificationStore().ReadFixtureLifecycleBaseline(legacyProject, "1.0.0.0", legacyFixtureId);
            Assert.That(missing.Status, Is.EqualTo(FixtureLifecycleBaselineStatus.Missing));
            Assert.That(missing.Baseline, Is.Null);
            Assert.That(Snapshot(legacyProject), Is.EqualTo(legacyBeforeRead));
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False);
    }

    [Test]
    public void PlansOneFixtureLifecycleScopeReadOnlyWithCaseImpactAndConflictReview()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m3-c2-fixture-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            const string fixtureKey = "lifecycle-fixture";
            const string appId = "33333333-3333-4333-8333-333333333333";
            var markdown = WithLifecycleExpectation(BuildFixtureMarkdown(fixtureKey, appId,
                ("setup once", "once-action", "Prepare the fixture."),
                ("setup for each data row", "row-action", "Prepare the current row.")), "once-action", "ready");
            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Fixture Lifecycle Planner", Namespace = "Pixel.Generated.FixtureLifecyclePlanner", Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.FixtureLifecyclePlanner; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var project = Path.GetDirectoryName(scaffold.ProjectFile!)!;
            StepSpec Hook(string key, string script) => new()
            {
                Key = key, Component = typeof(Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent).FullName!,
                Scripts = new() { ["ScriptFile"] = script }
            };
            var source = new DataSourceSpec
            {
                Key = "rows", Name = "Rows", RowType = "Pixel.Generated.FixtureLifecyclePlanner.ProcessDataModel",
                Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }"
            };
            var native = new AutomationSpec
            {
                Name = "Fixture Lifecycle Planner", Namespace = "Pixel.Generated.FixtureLifecyclePlanner", Version = "1.0.0.0",
                DataSources = [source],
                Fixtures = [new FixtureSpec
                {
                    Key = fixtureKey,
                    OneTimeSetup = [Hook("once-action", "var fixtureReady = true;")],
                    Setup = [Hook("row-action", "var rowReady = true;")],
                    Tests = []
                }]
            };
            var fixturePlanner = new FixtureSpecificationPlanner();
            var fixtureApproval = fixturePlanner.Plan(project, "1.0.0.0", markdown, native, context);
            fixturePlanner.Apply(project, "1.0.0.0", markdown, native, context, fixtureApproval);
            var inspected = new ProjectInspectionService().Inspect(project, "1.0.0.0");
            var fixtureId = fixtureApproval.FixtureId;
            var sourceId = inspected.DataSources.Single().Id;
            var fixtureMetadataPath = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".fixture");
            var serializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
            var metadata = serializer.Deserialize<Pixel.Automation.Core.TestData.TestFixture>(fixtureMetadataPath);
            var caseIds = new[] { Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D") };
            var caseNames = new[] { "Lifecycle case one", "Lifecycle case two" };
            for (var index = 0; index < caseIds.Length; index++)
            {
                var caseDirectory = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, caseIds[index]);
                Directory.CreateDirectory(caseDirectory);
                metadata.TestCases.Add(caseIds[index]);
                serializer.Serialize(Path.Combine(caseDirectory, caseIds[index] + ".test"), new Pixel.Automation.Core.TestData.TestCase
                {
                    FixtureId = fixtureId, TestCaseId = caseIds[index], DisplayName = caseNames[index],
                    Order = index + 1, TestDataId = sourceId, ScriptFile = $"TestCases/{fixtureId}/{caseIds[index]}/{caseIds[index]}.csx"
                });
                File.WriteAllText(Path.Combine(caseDirectory, caseIds[index] + ".csx"), "");
                serializer.Serialize(Path.Combine(caseDirectory, caseIds[index] + ".proc"),
                    new Pixel.Automation.Core.Entity(caseNames[index], caseIds[index]));
            }
            serializer.Serialize(fixtureMetadataPath, metadata);

            var onceMarkdown = WithLifecycleExpectation(BuildFixtureMarkdown(fixtureKey, appId,
                ("setup once", "once-action", "Prepare the fixture and verify readiness."),
                ("setup for each data row", "row-action", "Prepare the current row.")), "once-action", "ready");
            var rowMarkdown = WithLifecycleExpectation(BuildFixtureMarkdown(fixtureKey, appId,
                ("setup once", "once-action", "Prepare the fixture."),
                ("setup for each data row", "row-action", "Prepare and validate the current row.")), "once-action", "ready");
            Assert.That(onceMarkdown, Is.Not.EqualTo(rowMarkdown));
            var planService = new FixtureLifecyclePlanner();
            var beforePlanning = Snapshot(project);
            var oncePlan = planService.Plan(project, "1.0.0.0", fixtureId, "setup once", onceMarkdown,
                Workflow("once-action", "Prepare the fixture and verify readiness.", "var fixtureReady = true;"), context);
            Assert.That(oncePlan.ConflictStatus, Is.EqualTo("clear"));
            Assert.That(oncePlan.Scope, Is.EqualTo("setup once"));
            Assert.That(oncePlan.ExecutionFrequency, Is.EqualTo("once per fixture"));
            Assert.That(oncePlan.AffectedCases.Select(item => (item.CaseId, item.Name)), Is.EqualTo(caseIds.Zip(caseNames)));
            Assert.That(oncePlan.ProposedChanges.Single().StepKey, Is.EqualTo("once-action"));
            Assert.That(oncePlan.ProposedWrites.Any(item => item.Path.EndsWith("/lifecycle-baseline.json", StringComparison.Ordinal)), Is.True);

            var rowPlan = planService.Plan(project, "1.0.0.0", fixtureId, "setup for each data row", rowMarkdown,
                Workflow("row-action", "Prepare and validate the current row.", "var rowReady = true;"), context);
            Assert.That(rowPlan.ConflictStatus, Is.EqualTo("clear"), rowPlan.ConflictDetail);
            Assert.That(rowPlan.Scope, Is.EqualTo("setup for each data row"));
            Assert.That(rowPlan.ExecutionFrequency, Is.EqualTo("per row"));
            Assert.That(rowPlan.AffectedCases.Select(item => (item.CaseId, item.Name)), Is.EqualTo(caseIds.Zip(caseNames)));
            Assert.That(Snapshot(project), Is.EqualTo(beforePlanning), "Both successful plans must be read-only.");

            var unknownFixtureSnapshot = Snapshot(project);
            var unknownFixture = Assert.Throws<AuthoringException>(() => planService.Plan(project, "1.0.0.0",
                Guid.NewGuid().ToString("D"), "setup once", onceMarkdown,
                Workflow("once-action", "Prepare the fixture and verify readiness.", "var fixtureReady = true;"), context));
            Assert.That(unknownFixture!.Diagnostic.Code, Is.EqualTo("FIXTURE_NOT_FOUND"));
            Assert.That(Snapshot(project), Is.EqualTo(unknownFixtureSnapshot));

            var baseline = new SpecificationStore().ReadFixtureLifecycleBaseline(project, "1.0.0.0", fixtureId).Baseline!;
            var rowComponentId = baseline.Scopes.Single(item => item.Scope == "setup for each data row").Steps.Single().NativeComponentId;
            SetNativeName(Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".proc"), rowComponentId, "Designer row action");
            var afterDesignerEdit = Snapshot(project);
            var preservedPlan = planService.Plan(project, "1.0.0.0", fixtureId, "setup once", onceMarkdown,
                Workflow("once-action", "Prepare the fixture and verify readiness.", "var fixtureReady = true;"), context);
            Assert.That(preservedPlan.ConflictStatus, Is.EqualTo("clear"));
            Assert.That(preservedPlan.StagedNativeProcessJson, Does.Contain("Designer row action"));
            Assert.That(Snapshot(project), Is.EqualTo(afterDesignerEdit), "Planning must not write the Designer-edited project.");

            var expectationOnlyMarkdown = WithLifecycleExpectation(BuildFixtureMarkdown(fixtureKey, appId,
                ("setup once", "once-action", "Prepare the fixture."),
                ("setup for each data row", "row-action", "Prepare the current row.")), "once-action", "complete");
            var beforeExpectationPlan = Snapshot(project);
            var expectationPlan = planService.Plan(project, "1.0.0.0", fixtureId, "setup once", expectationOnlyMarkdown,
                Workflow("once-action", "Prepare the fixture.", "var fixtureReady = true;"), context);
            Assert.That(expectationPlan.ConflictStatus, Is.EqualTo("clear"));
            var expectationChange = expectationPlan.ProposedChanges.Single(item => item.StepKey == "once-action");
            Assert.That(expectationChange.Change, Is.EqualTo("expectation changed"));
            Assert.That(expectationChange.PreviousChecks!.Single().Literal!.Value.GetString(), Is.EqualTo("ready"));
            Assert.That(expectationChange.ProposedChecks!.Single().Literal!.Value.GetString(), Is.EqualTo("complete"));
            Assert.That(expectationPlan.OldChecks.Single().Literal!.Value.GetString(), Is.EqualTo("ready"));
            Assert.That(expectationPlan.NewChecks.Single().Literal!.Value.GetString(), Is.EqualTo("complete"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeExpectationPlan), "Expectation-only planning must be read-only.");

            var onceComponentId = baseline.Scopes.Single(item => item.Scope == "setup once").Steps.Single().NativeComponentId;
            var fixtureProcessPath = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".proc");
            AddUnmappedLifecycleComponent(fixtureProcessPath, "OneTimeSetUpEntity", onceComponentId, "Designer-added lifecycle action");
            var beforeUnmappedConflict = Snapshot(project);
            var unmappedConflict = planService.Plan(project, "1.0.0.0", fixtureId, "setup once", onceMarkdown,
                Workflow("once-action", "Prepare the fixture and verify readiness.", "var fixtureReady = true;"), context);
            Assert.That(unmappedConflict.ConflictStatus, Is.EqualTo("conflict"));
            Assert.That(unmappedConflict.ConflictDetail, Does.Contain("setup once").And.Contain("affected component").And.Contain("Designer-added lifecycle action"));
            Assert.That(unmappedConflict.StagedNativeProcessJson, Does.Contain("Designer-added lifecycle action"),
                "A conflicted plan must not stage a replacement that drops the unmapped component.");
            Assert.That(Snapshot(project), Is.EqualTo(beforeUnmappedConflict), "Topology conflict planning must be read-only.");

            SetNativeName(Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".proc"), onceComponentId, "Designer overlapping action");
            var beforeConflict = Snapshot(project);
            var conflict = planService.Plan(project, "1.0.0.0", fixtureId, "setup once", onceMarkdown,
                Workflow("once-action", "Prepare the fixture and verify readiness.", "var fixtureReady = true;"), context);
            Assert.That(conflict.ConflictStatus, Is.EqualTo("conflict"));
            Assert.That(conflict.ConflictDetail, Does.Contain("setup once").And.Contain("once-action"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeConflict));

            var invalidScopeSnapshot = Snapshot(project);
            var invalidScope = Assert.Throws<AuthoringException>(() => planService.Plan(project, "1.0.0.0", fixtureId,
                "setup once, setup for each data row", onceMarkdown,
                Workflow("once-action", "Prepare the fixture and verify readiness.", "var fixtureReady = true;"), context));
            Assert.That(invalidScope!.Diagnostic.Code, Is.EqualTo("FIXTURE_LIFECYCLE_SCOPE_INVALID"));
            Assert.That(Snapshot(project), Is.EqualTo(invalidScopeSnapshot));

            File.Delete(Path.Combine(project, "1.0.0.0", "Specifications", "Fixtures", fixtureId, "lifecycle-baseline.json"));
            var legacySnapshot = Snapshot(project);
            var missingBaseline = Assert.Throws<AuthoringException>(() => planService.Plan(project, "1.0.0.0", fixtureId,
                "setup once", onceMarkdown,
                Workflow("once-action", "Prepare the fixture and verify readiness.", "var fixtureReady = true;"), context));
            Assert.That(missingBaseline!.Diagnostic.Code, Is.EqualTo("FIXTURE_LIFECYCLE_BASELINE_MISSING"));
            Assert.That(Snapshot(project), Is.EqualTo(legacySnapshot));

            AutomationSpec Workflow(string key, string text, string script)
            {
                var hook = Hook(key, script);
                var spec = new AutomationSpec
                {
                    Name = "Fixture Lifecycle Planner", Namespace = "Pixel.Generated.FixtureLifecyclePlanner", Version = "1.0.0.0",
                    Fixtures = [new FixtureSpec { Key = fixtureKey, Tests = [] }]
                };
                var specFixture = spec.Fixtures[0];
                if (text.Contains("fixture", StringComparison.OrdinalIgnoreCase)) specFixture.OneTimeSetup = [hook];
                else specFixture.Setup = [hook];
                return spec;
            }
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False);
    }

    [Test]
    public void AppliesReviewedFixtureLifecycleScopeTransactionallyAndRejectsInvalidApprovals()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m3-c3-fixture-apply-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var context = CreateContext(scratch);
            const string fixtureKey = "lifecycle-apply-fixture";
            var application = new ApplicationAuthoringService(Path.Combine(scratch, "Applications"))
                .Ensure(new ApplicationEnsureRequest("lifecycle-app", "playwright", "Lifecycle App", "https://example.test/", "Chrome", ["Main"]));
            var appId = application.ApplicationId;
            var controlId = Guid.NewGuid().ToString("D");
            var appSerializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
            var appDescription = appSerializer.Deserialize<Pixel.Automation.Core.Models.ApplicationDescription>(application.ApplicationFile);
            var screen = appDescription.Screens.Single();
            screen.AvailableControls.Add(controlId);
            appSerializer.Serialize(application.ApplicationFile, appDescription);
            var controlIdentity = new WebControlIdentity { ApplicationId = appId, Name = "Lifecycle button", Identifier = "#lifecycle" };
            var controlDescription = new Pixel.Automation.Core.Controls.ControlDescription(controlIdentity)
            {
                ApplicationId = appId, ControlId = controlId, ControlName = "Lifecycle button", Version = Version.Parse("1.2.0.0")
            };
            var capturePath = Path.Combine(scratch, "Applications", appId, "Controls", controlId, "1.2.0.0", controlId + ".dat");
            Directory.CreateDirectory(Path.GetDirectoryName(capturePath)!);
            appSerializer.Serialize(capturePath, controlDescription);
            context = AuthoringContext.Discover(scratch, Path.Combine(scratch, "Applications"));
            var controlAlias = context.Controls.Single(item => item.Id == controlId).Alias;
            var appliedMarkdown = WithLifecycleExpectation(WithLifecycleControlBinding(BuildFixtureMarkdown(fixtureKey, appId,
                ("setup once", "once-action", "Prepare the fixture."),
                ("setup for each data row", "row-action", "Prepare the current row.")), controlId, "once-action"), "once-action", "ready");
            var scaffold = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "Fixture Lifecycle Apply", Namespace = "Pixel.Generated.FixtureLifecycleApply", Version = "1.0.0.0",
                Applications = [appId],
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.FixtureLifecycleApply; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(scaffold.Success, Is.True, string.Join(Environment.NewLine, scaffold.Diagnostics));
            var project = Path.GetDirectoryName(scaffold.ProjectFile!)!;
            StepSpec Hook(string key, string script, bool bindControl = false) => new()
            {
                Key = key, Component = typeof(Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent).FullName!,
                Scripts = new() { ["ScriptFile"] = script },
                Control = bindControl ? controlAlias : null
            };
            var source = new DataSourceSpec
            {
                Key = "rows", Name = "Rows", RowType = "Pixel.Generated.FixtureLifecycleApply.ProcessDataModel",
                Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); }"
            };
            AutomationSpec Native(string onceScript, bool includeRow = true) => new()
            {
                Name = "Fixture Lifecycle Apply", Namespace = "Pixel.Generated.FixtureLifecycleApply", Version = "1.0.0.0",
                Applications = [appId],
                DataSources = [source],
                Fixtures = [new FixtureSpec
                {
                    Key = fixtureKey,
                    OneTimeSetup = [new StepSpec
                    {
                        Key = "once-application", Name = "Lifecycle application",
                        Component = typeof(Pixel.Automation.Core.Components.Sequences.SequenceEntity).FullName!, Application = appId,
                        Slots = new() { ["Children"] = [Hook("once-action", onceScript, bindControl: true)] }
                    }],
                    Setup = includeRow ? [Hook("row-action", "var rowReady = true;")] : [],
                    Tests = []
                }]
            };
            var initialWorkflow = Native("var fixtureReady = true;");
            var fixturePlanner = new FixtureSpecificationPlanner();
            var fixturePlan = fixturePlanner.Plan(project, "1.0.0.0", appliedMarkdown, initialWorkflow, context);
            fixturePlanner.Apply(project, "1.0.0.0", appliedMarkdown, initialWorkflow, context, fixturePlan);
            var fixtureId = fixturePlan.FixtureId;
            var serializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
            var fixtureMetadataPath = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".fixture");
            var metadata = serializer.Deserialize<Pixel.Automation.Core.TestData.TestFixture>(fixtureMetadataPath);
            var sourceId = new ProjectInspectionService().Inspect(project, "1.0.0.0").DataSources.Single().Id;
            var caseIds = new[] { Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D") };
            var caseNames = new[] { "Lifecycle apply case one", "Lifecycle apply case two" };
            for (var index = 0; index < caseIds.Length; index++)
            {
                var caseDirectory = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, caseIds[index]);
                Directory.CreateDirectory(caseDirectory);
                metadata.TestCases.Add(caseIds[index]);
                serializer.Serialize(Path.Combine(caseDirectory, caseIds[index] + ".test"), new Pixel.Automation.Core.TestData.TestCase
                {
                    FixtureId = fixtureId, TestCaseId = caseIds[index], DisplayName = caseNames[index],
                    Order = index + 1, TestDataId = sourceId, ScriptFile = $"TestCases/{fixtureId}/{caseIds[index]}/{caseIds[index]}.csx"
                });
                File.WriteAllText(Path.Combine(caseDirectory, caseIds[index] + ".csx"), "");
                serializer.Serialize(Path.Combine(caseDirectory, caseIds[index] + ".proc"), new Pixel.Automation.Core.Entity(caseNames[index], caseIds[index]));
            }
            serializer.Serialize(fixtureMetadataPath, metadata);

            var revisedMarkdown = WithLifecycleExpectation(WithLifecycleControlBinding(BuildFixtureMarkdown(fixtureKey, appId,
                ("setup once", "once-action", "Prepare and validate the fixture."),
                ("setup for each data row", "row-action", "Prepare the current row.")), controlId, "once-action"), "once-action", "ready");
            var revisedWorkflow = Native("var fixtureReady = true; // approved lifecycle update", includeRow: false);
            var planner = new FixtureLifecyclePlanner();
            var priorBaseline = new SpecificationStore().ReadFixtureLifecycleBaseline(project, "1.0.0.0", fixtureId).Baseline!;
            var firstApproval = planner.Plan(project, "1.0.0.0", fixtureId, "setup once", revisedMarkdown, revisedWorkflow, context);
            Assert.That(firstApproval.ConflictStatus, Is.EqualTo("clear"), firstApproval.ConflictDetail);

            // A new affected case changes revision and the impact list; the saved approval is stale.
            var addedCaseId = Guid.NewGuid().ToString("D");
            var addedCaseName = "Added after review";
            var addedCaseDirectory = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, addedCaseId);
            Directory.CreateDirectory(addedCaseDirectory);
            metadata.TestCases.Add(addedCaseId);
            serializer.Serialize(fixtureMetadataPath, metadata);
            serializer.Serialize(Path.Combine(addedCaseDirectory, addedCaseId + ".test"), new Pixel.Automation.Core.TestData.TestCase
            {
                FixtureId = fixtureId, TestCaseId = addedCaseId, DisplayName = addedCaseName, Order = 3,
                TestDataId = sourceId, ScriptFile = $"TestCases/{fixtureId}/{addedCaseId}/{addedCaseId}.csx"
            });
            File.WriteAllText(Path.Combine(addedCaseDirectory, addedCaseId + ".csx"), "");
            serializer.Serialize(Path.Combine(addedCaseDirectory, addedCaseId + ".proc"), new Pixel.Automation.Core.Entity(addedCaseName, addedCaseId));
            var staleSnapshot = Snapshot(project);
            var stale = Assert.Throws<AuthoringException>(() => planner.Apply(project, "1.0.0.0", fixtureId, "setup once",
                revisedMarkdown, revisedWorkflow, context, firstApproval));
            Assert.That(stale!.Diagnostic.Code, Is.EqualTo("STALE_REVISION"));
            Assert.That(Snapshot(project), Is.EqualTo(staleSnapshot));

            var approval = planner.Plan(project, "1.0.0.0", fixtureId, "setup once", revisedMarkdown, revisedWorkflow, context);
            var selectedLifecycleCapture = approval.SelectedControlCaptures!.Single();
            var selectedLifecycleCapturePath = context.Controls.Single(control => control.ApplicationId == selectedLifecycleCapture.ApplicationId &&
                control.Id == selectedLifecycleCapture.ControlId && control.Version == selectedLifecycleCapture.Version).File;
            var selectedLifecycleCaptureBytes = File.ReadAllBytes(selectedLifecycleCapturePath);
            File.AppendAllText(selectedLifecycleCapturePath, "\n ");
            var changedLifecycleCaptureSnapshot = Snapshot(project);
            var changedLifecycleCapture = Assert.Throws<AuthoringException>(() => planner.Apply(project, "1.0.0.0", fixtureId,
                "setup once", revisedMarkdown, revisedWorkflow, context, approval));
            Assert.That(changedLifecycleCapture!.Diagnostic.Code, Is.EqualTo("CONTROL_CAPTURE_CHANGED"));
            Assert.That(Snapshot(project), Is.EqualTo(changedLifecycleCaptureSnapshot), "A changed selected capture must reject lifecycle apply without native project writes.");
            File.WriteAllBytes(selectedLifecycleCapturePath, selectedLifecycleCaptureBytes);
            var alteredSnapshot = Snapshot(project);
            var altered = Assert.Throws<AuthoringException>(() => planner.Apply(project, "1.0.0.0", fixtureId, "setup once",
                revisedMarkdown, revisedWorkflow, context, approval with { StagedNativeProcessJson = "altered approval" }));
            Assert.That(altered!.Diagnostic.Code, Is.EqualTo("FIXTURE_LIFECYCLE_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(alteredSnapshot));

            var processPath = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".proc");
            var selectedComponentId = priorBaseline.Scopes.Single(item => item.Scope == "setup once").Steps.Single().NativeComponentId;
            SetNativeName(processPath, selectedComponentId, "Designer overlapping lifecycle action");
            var conflictedPlan = planner.Plan(project, "1.0.0.0", fixtureId, "setup once", revisedMarkdown, revisedWorkflow, context);
            Assert.That(conflictedPlan.ConflictStatus, Is.EqualTo("conflict"));
            var conflictedSnapshot = Snapshot(project);
            var conflictedApply = Assert.Throws<AuthoringException>(() => planner.Apply(project, "1.0.0.0", fixtureId,
                "setup once", revisedMarkdown, revisedWorkflow, context, conflictedPlan));
            Assert.That(conflictedApply!.Diagnostic.Code, Is.EqualTo("FIXTURE_LIFECYCLE_CONFLICT"));
            Assert.That(Snapshot(project), Is.EqualTo(conflictedSnapshot));

            // Restore the selected native component, then inject failure only after every approved write landed.
            SetNativeName(processPath, selectedComponentId, "Execute Inline Script");
            var interruptionPlan = planner.Plan(project, "1.0.0.0", fixtureId, "setup once", revisedMarkdown, revisedWorkflow, context);
            Assert.That(interruptionPlan.ConflictStatus, Is.EqualTo("clear"), interruptionPlan.ConflictDetail);
            var beforeInterruption = Snapshot(project);
            var landed = 0;
            var interrupted = Assert.Throws<AuthoringException>(() => planner.ApplyWithPublicationHook(project, "1.0.0.0", fixtureId,
                "setup once", revisedMarkdown, revisedWorkflow, context, interruptionPlan, index =>
                {
                    landed = index;
                    if (index == interruptionPlan.ProposedWrites.Count)
                    {
                        foreach (var write in interruptionPlan.ProposedWrites)
                        {
                            var destination = Path.Combine(project, write.Path.Replace('/', Path.DirectorySeparatorChar));
                            Assert.That(File.Exists(destination), Is.True, $"Expected '{write.Path}' to be published before interruption.");
                            Assert.That(File.ReadAllBytes(destination), Is.EqualTo(Convert.FromBase64String(interruptionPlan.ProposedWriteContents[write.Path])));
                        }
                        throw new IOException("Injected lifecycle publication interruption after native, Markdown, and baseline writes");
                    }
                }));
            Assert.That(interrupted!.Diagnostic.Code, Is.EqualTo("PROJECT_WRITE_FAILED"));
            Assert.That(landed, Is.EqualTo(interruptionPlan.ProposedWrites.Count));
            Assert.That(Snapshot(project), Is.EqualTo(beforeInterruption));
            Assert.That(JsonSerializer.Serialize(new SpecificationStore().ReadFixtureLifecycleBaseline(project, "1.0.0.0", fixtureId).Baseline, SpecJson.Options),
                Is.EqualTo(JsonSerializer.Serialize(priorBaseline, SpecJson.Options)));

            var successPlan = planner.Plan(project, "1.0.0.0", fixtureId, "setup once", revisedMarkdown, revisedWorkflow, context);
            var siblingCaseHashes = caseIds.Append(addedCaseId).ToDictionary(id => id,
                id => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, id, id + ".proc")))),
                StringComparer.OrdinalIgnoreCase);
            var applied = planner.Apply(project, "1.0.0.0", fixtureId, "setup once", revisedMarkdown, revisedWorkflow, context, successPlan);
            Assert.That(applied.FixtureId, Is.EqualTo(fixtureId));
            var readback = new SpecificationStore().ReadFixture(project, "1.0.0.0", fixtureId);
            Assert.That(readback.AppliedSnapshot!.SourceText, Is.EqualTo(revisedMarkdown));
            Assert.That(File.ReadAllText(Path.Combine(project, "1.0.0.0", "Specifications", "Fixtures", fixtureId, "editable.md")), Is.EqualTo(revisedMarkdown));
            var nextBaseline = new SpecificationStore().ReadFixtureLifecycleBaseline(project, "1.0.0.0", fixtureId).Baseline!;
            Assert.That(nextBaseline.AppliedMarkdownSha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revisedMarkdown)))));
            Assert.That(JsonSerializer.Serialize(nextBaseline.Scopes.Single(item => item.Scope == "setup for each data row"), SpecJson.Options),
                Is.EqualTo(JsonSerializer.Serialize(priorBaseline.Scopes.Single(item => item.Scope == "setup for each data row"), SpecJson.Options)));
            Assert.That(nextBaseline.Scopes.Single(item => item.Scope == "setup once").Steps.Single().SpecStepKey,
                Is.EqualTo("once-action"));
            Assert.That(new ProjectInspectionService().Inspect(project, "1.0.0.0").Fixtures.Single(item => item.Id == fixtureId)
                .Cases.Select(item => item.Id), Is.EqualTo(caseIds.Append(addedCaseId)));
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(processPath)!, "*.csx")
                .Any(path => File.ReadAllText(path).Contains("approved lifecycle update", StringComparison.Ordinal)), Is.True);
            foreach (var id in caseIds.Append(addedCaseId))
            {
                Assert.That(File.Exists(Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, id, id + ".proc")), Is.True);
                Assert.That(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, id, id + ".proc")))),
                    Is.EqualTo(siblingCaseHashes[id]));
            }
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False);
    }

    [Test]
    public void FixtureLifecycleCliAppliesSavedApprovalAcrossProcessesAndRunnerExecutesFixtureHooksAtExpectedFrequency()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m3-c4-lifecycle-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var runner = Path.Combine(checkout, ".builds", "Debug", "Runner", "net10.0-windows");
            var runnerSettings = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(runner, "appsettings.json")))!;
            File.Copy(Path.Combine(runner, "appsettings.json"), Path.Combine(scratch, "appsettings.json"), overwrite: true);
            foreach (var referenceName in new[] { "defaultEditorReferences", "defaultCodeReferences", "defaultScriptReferences" })
            foreach (var item in runnerSettings[referenceName]!.AsArray())
            {
                var relative = item!.GetValue<string>().Replace('/', Path.DirectorySeparatorChar).TrimStart('.', Path.DirectorySeparatorChar);
                var sourcePath = Path.Combine(runner, item.GetValue<string>().Replace('/', Path.DirectorySeparatorChar));
                var targetPath = Path.Combine(scratch, relative);
                if (File.Exists(sourcePath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                    File.Copy(sourcePath, targetPath, overwrite: true);
                }
            }
            File.Copy(Path.Combine(runner, "Pixel.Automation.IO.Components.dll"), Path.Combine(scratch, "Pixel.Automation.IO.Components.dll"), overwrite: true);
            var scriptingPlugin = Path.Combine(scratch, "Plugins", "Pixel.Automation.Scripting.Components");
            Directory.CreateDirectory(scriptingPlugin);
            File.Copy(Path.Combine(runner, "Plugins", "Pixel.Automation.Scripting.Components", "Pixel.Automation.Scripting.Components.dll"),
                Path.Combine(scriptingPlugin, "Pixel.Automation.Scripting.Components.dll"), overwrite: true);
            _ = CreateContext(scratch);
            File.Copy(Path.Combine(runner, "appsettings.json"), Path.Combine(scratch, "appsettings.json"), overwrite: true);
            var context = AuthoringContext.Discover(scratch, Path.Combine(scratch, "Applications"));
            var contextDirectory = Path.Combine(scratch, "catalog");
            var catalog = RunCli("catalog", ["--pixel-home", scratch, "--applications", Path.Combine(scratch, "Applications"), "--out", contextDirectory]);
            Assert.That(catalog.ExitCode, Is.Zero, catalog.Output);
            const string fixtureKey = "c4-lifecycle-run";
            var eventPath = Path.Combine(scratch, "events.log");
            var eventPathLiteral = eventPath.Replace("\\", "\\\\");
            string Script(string eventName) => $"System.IO.File.AppendAllText(@\"{eventPathLiteral}\", \"{eventName}\\n\");";
            StepSpec Hook(string key, string eventName, string? script = null) => new()
            {
                Key = key,
                Component = typeof(Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent).FullName!,
                Scripts = new() { ["ScriptFile"] = script ?? Script(eventName) }
            };
            var source = new DataSourceSpec
            {
                Key = "rows", Name = "Two rows", RowType = "Pixel.Generated.C4Lifecycle.ProcessDataModel",
                Code = "System.Collections.Generic.IEnumerable<ProcessDataModel> GetDataRows() { yield return new ProcessDataModel(); yield return new ProcessDataModel(); }"
            };
            AutomationSpec Workflow(string setupScript, bool selectedScopeOnly = false) => new()
            {
                Name = "C4 Lifecycle Runner", Namespace = "Pixel.Generated.C4Lifecycle", Version = "1.0.0.0",
                DataSources = [source],
                Fixtures = [new FixtureSpec
                {
                    Key = fixtureKey,
                    OneTimeSetup = [Hook("fixture-setup", "fixture-setup", setupScript)],
                    Setup = selectedScopeOnly ? [] : [Hook("row-setup", "row-setup")],
                    Teardown = selectedScopeOnly ? [] : [Hook("row-teardown", "row-teardown")],
                    OneTimeTeardown = selectedScopeOnly ? [] : [Hook("fixture-teardown", "fixture-teardown")],
                    Tests = []
                }]
            };
            var seed = new ProjectExporter().Scaffold(new AutomationSpec
            {
                Name = "C4 Lifecycle Runner", Namespace = "Pixel.Generated.C4Lifecycle", Version = "1.0.0.0",
                DataModels = new() { ["ProcessDataModel.cs"] = "namespace Pixel.Generated.C4Lifecycle; public class ProcessDataModel {}" }
            }, context, Path.Combine(scratch, "seed"));
            Assert.That(seed.Success, Is.True, string.Join(Environment.NewLine, seed.Diagnostics));
            var project = Path.GetDirectoryName(seed.ProjectFile!)!;
            var markdown = BuildFixtureMarkdown(fixtureKey, "33333333-3333-4333-8333-333333333333",
                ("setup once", "fixture-setup", "Run fixture setup."),
                ("setup for each data row", "row-setup", "Run row setup."),
                ("teardown for each data row", "row-teardown", "Run row teardown."),
                ("teardown once", "fixture-teardown", "Run fixture teardown."));
            var markdownPath = Path.Combine(scratch, "fixture.md");
            File.WriteAllText(markdownPath, markdown);
            var workflowPath = Path.Combine(scratch, "workflow.json");
            SpecJson.Write(workflowPath, Workflow(Script("fixture-setup")));
            var createArgs = new[] { "--project", project, "--version", "1.0.0.0", "--markdown", markdownPath,
                "--spec", workflowPath, "--context", contextDirectory };
            var createPlan = Path.Combine(scratch, "create-plan.json");
            var create = RunCli("fixture-spec-plan", [.. createArgs, "--out", createPlan]);
            Assert.That(create.ExitCode, Is.Zero, create.Output);
            var creation = SpecJson.Read<FixtureSpecificationPlan>(createPlan);
            var createApply = RunCli("fixture-spec-apply", [.. createArgs, "--plan", createPlan, "--out", Path.Combine(scratch, "create-report.json")]);
            Assert.That(createApply.ExitCode, Is.Zero, createApply.Output);
            var fixtureId = creation.FixtureId;
            SpecJson.Write(workflowPath, Workflow(Script("fixture-setup"), selectedScopeOnly: true));
            var fixture = new ProjectInspectionService().Inspect(project, "1.0.0.0").Fixtures.Single(item => item.Id == fixtureId);
            var serializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
            var fixtureMetadataPath = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".fixture");
            var metadata = serializer.Deserialize<Pixel.Automation.Core.TestData.TestFixture>(fixtureMetadataPath);
            var sourceId = new ProjectInspectionService().Inspect(project, "1.0.0.0").DataSources.Single().Id;
            var caseIds = new[] { Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D") };
            var caseNames = new[] { "C4 case one", "C4 case two" };
            for (var index = 0; index < caseIds.Length; index++)
            {
                var caseDirectory = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, caseIds[index]);
                Directory.CreateDirectory(caseDirectory);
                metadata.TestCases.Add(caseIds[index]);
                serializer.Serialize(Path.Combine(caseDirectory, caseIds[index] + ".test"), new Pixel.Automation.Core.TestData.TestCase
                {
                    FixtureId = fixtureId, TestCaseId = caseIds[index], DisplayName = caseNames[index], Order = index + 1,
                    TestDataId = sourceId, ScriptFile = $"TestCases/{fixtureId}/{caseIds[index]}/{caseIds[index]}.csx"
                });
                File.WriteAllText(Path.Combine(caseDirectory, caseIds[index] + ".csx"), "");
                serializer.Serialize(Path.Combine(caseDirectory, caseIds[index] + ".proc"), new Pixel.Automation.Core.Entity(caseNames[index], caseIds[index]));
            }
            serializer.Serialize(fixtureMetadataPath, metadata);
            Assert.That(new ProjectInspectionService().Inspect(project, "1.0.0.0").Fixtures.Single(item => item.Id == fixtureId)
                .Cases.Select(item => item.Name), Is.EquivalentTo(caseNames));

            var editedMarkdown = BuildFixtureMarkdown(fixtureKey, "33333333-3333-4333-8333-333333333333",
                ("setup once", "fixture-setup", "Run fixture setup and record the approved lifecycle change."),
                ("setup for each data row", "row-setup", "Run row setup."),
                ("teardown for each data row", "row-teardown", "Run row teardown."),
                ("teardown once", "fixture-teardown", "Run fixture teardown."));
            File.WriteAllText(markdownPath, editedMarkdown);
            SpecJson.Write(workflowPath, Workflow(Script("fixture-setup") + " // approved change", selectedScopeOnly: true));
            var successfulMarkdownPath = Path.Combine(scratch, "lifecycle-approved.md");
            var successfulWorkflowPath = Path.Combine(scratch, "lifecycle-approved.json");
            File.Copy(markdownPath, successfulMarkdownPath);
            File.Copy(workflowPath, successfulWorkflowPath);
            var lifecycleArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--scope", "setup once", "--markdown", markdownPath, "--spec", workflowPath, "--context", contextDirectory };
            var successfulLifecycleArgs = new[] { "--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--scope", "setup once", "--markdown", successfulMarkdownPath, "--spec", successfulWorkflowPath, "--context", contextDirectory };
            var approvalPath = Path.Combine(scratch, "lifecycle-approval.json");
            var planned = RunCli("fixture-lifecycle-plan", [.. successfulLifecycleArgs, "--out", approvalPath]);
            Assert.That(planned.ExitCode, Is.Zero, planned.Output);
            var approval = SpecJson.Read<FixtureLifecycleEditPlan>(approvalPath);
            Assert.That(approval.ConflictStatus, Is.EqualTo("clear"), approval.ConflictDetail);
            Assert.That(approval.Scope, Is.EqualTo("setup once"));
            Assert.That(approval.ExecutionFrequency, Is.EqualTo("once per fixture"));
            Assert.That(approval.AffectedCases.Select(item => item.CaseId), Is.EquivalentTo(caseIds));
            Assert.That(approval.AffectedCases.Select(item => item.Name), Is.EquivalentTo(caseNames));
            var lifecycleApplyReport = Path.Combine(scratch, "lifecycle-report.json");
            var applied = RunCli("fixture-lifecycle-apply", [.. successfulLifecycleArgs, "--plan", approvalPath, "--out", lifecycleApplyReport]);
            Assert.That(applied.ExitCode, Is.Zero, applied.Output);

            string RevisedMarkdown(string text) => BuildFixtureMarkdown(fixtureKey, "33333333-3333-4333-8333-333333333333",
                ("setup once", "fixture-setup", text), ("setup for each data row", "row-setup", "Run row setup."),
                ("teardown for each data row", "row-teardown", "Run row teardown."), ("teardown once", "fixture-teardown", "Run fixture teardown."));
            void SaveRequest(string text, string scriptComment)
            {
                File.WriteAllText(markdownPath, RevisedMarkdown(text));
                SpecJson.Write(workflowPath, Workflow(Script("fixture-setup") + " // " + scriptComment, selectedScopeOnly: true));
            }

            var invalidDestinationSnapshot = Snapshot(project);
            var invalidDestination = RunCli("fixture-lifecycle-plan", [.. lifecycleArgs, "--out", Path.Combine(project, "invalid-report.json")]);
            Assert.That(invalidDestination.ExitCode, Is.EqualTo(2), invalidDestination.Output);
            Assert.That(ReadDiagnosticCode(invalidDestination), Is.EqualTo("REPORT_DESTINATION_INVALID"));
            Assert.That(Snapshot(project), Is.EqualTo(invalidDestinationSnapshot));

            SaveRequest("Approved second lifecycle change.", "second change");
            var alteredPlanPath = Path.Combine(scratch, "altered-approval.json");
            var alteredPlanned = RunCli("fixture-lifecycle-plan", [.. lifecycleArgs, "--out", alteredPlanPath]);
            Assert.That(alteredPlanned.ExitCode, Is.Zero, alteredPlanned.Output);
            var alteredPlan = SpecJson.Read<FixtureLifecycleEditPlan>(alteredPlanPath) with { StagedNativeProcessJson = "altered" };
            SpecJson.Write(alteredPlanPath, alteredPlan);
            var beforeAlteredApply = Snapshot(project);
            var alteredApply = RunCli("fixture-lifecycle-apply", [.. lifecycleArgs, "--plan", alteredPlanPath, "--out", Path.Combine(scratch, "altered-report.json")]);
            Assert.That(alteredApply.ExitCode, Is.EqualTo(2), alteredApply.Output);
            Assert.That(ReadDiagnosticCode(alteredApply), Is.EqualTo("FIXTURE_LIFECYCLE_PLAN_MISMATCH"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeAlteredApply));

            SaveRequest("Approved third lifecycle change.", "third change");
            var stalePlanPath = Path.Combine(scratch, "stale-approval.json");
            var stalePlanned = RunCli("fixture-lifecycle-plan", [.. lifecycleArgs, "--out", stalePlanPath]);
            Assert.That(stalePlanned.ExitCode, Is.Zero, stalePlanned.Output);
            var staleMarker = Path.Combine(project, "1.0.0.0", "c4-stale-revision-marker.txt");
            File.WriteAllText(staleMarker, "advance revision");
            var beforeStaleApply = Snapshot(project);
            var staleApply = RunCli("fixture-lifecycle-apply", [.. lifecycleArgs, "--plan", stalePlanPath, "--out", Path.Combine(scratch, "stale-report.json")]);
            Assert.That(staleApply.ExitCode, Is.EqualTo(2), staleApply.Output);
            Assert.That(ReadDiagnosticCode(staleApply), Is.EqualTo("STALE_REVISION"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeStaleApply));
            File.Delete(staleMarker);

            SaveRequest("Approved fourth lifecycle change.", "fourth change");
            var selectedOwnerId = approval.StagedBaseline.Scopes.Single(item => item.Scope == "setup once").Steps.Single().NativeComponentId;
            var lifecycleProcessPath = Path.Combine(project, "1.0.0.0", "TestCases", fixtureId, fixtureId + ".proc");
            var priorName = FindNativeNode(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(lifecycleProcessPath))!, selectedOwnerId)?["Name"]?.GetValue<string>()
                ?? throw new AssertionException("Selected lifecycle native component name is missing.");
            SetNativeName(lifecycleProcessPath, selectedOwnerId, "Designer changed the setup hook");
            var conflictPlanPath = Path.Combine(scratch, "conflict-plan.json");
            var conflictPlanResult = RunCli("fixture-lifecycle-plan", [.. lifecycleArgs, "--out", conflictPlanPath]);
            Assert.That(conflictPlanResult.ExitCode, Is.Zero, conflictPlanResult.Output);
            Assert.That(SpecJson.Read<FixtureLifecycleEditPlan>(conflictPlanPath).ConflictStatus, Is.EqualTo("conflict"));
            var beforeConflictApply = Snapshot(project);
            var conflictApply = RunCli("fixture-lifecycle-apply", [.. lifecycleArgs, "--plan", conflictPlanPath, "--out", Path.Combine(scratch, "conflict-report.json")]);
            Assert.That(conflictApply.ExitCode, Is.EqualTo(2), conflictApply.Output);
            Assert.That(ReadDiagnosticCode(conflictApply), Is.EqualTo("FIXTURE_LIFECYCLE_CONFLICT"));
            Assert.That(Snapshot(project), Is.EqualTo(beforeConflictApply));
            SetNativeName(lifecycleProcessPath, selectedOwnerId, priorName);

            SaveRequest("Approved report publication scenario.", "report publication scenario");
            var reportFailurePlanPath = Path.Combine(scratch, "report-failure-plan.json");
            var reportFailurePlanned = RunCli("fixture-lifecycle-plan", [.. lifecycleArgs, "--out", reportFailurePlanPath]);
            Assert.That(reportFailurePlanned.ExitCode, Is.Zero, reportFailurePlanned.Output);
            var reportFailurePath = Path.Combine(scratch, "report-failure.json");
            var reportFailureApply = RunCli("fixture-lifecycle-apply", [.. lifecycleArgs, "--plan", reportFailurePlanPath, "--out", reportFailurePath],
                new Dictionary<string, string> { ["PIXEL_AUTHORING_TEST_FAIL_FIXTURE_LIFECYCLE_REPORT_WRITE"] = "1" });
            Assert.That(reportFailureApply.ExitCode, Is.EqualTo(1), reportFailureApply.Output);
            using (var diagnostic = JsonDocument.Parse(reportFailureApply.Output))
            {
                Assert.That(diagnostic.RootElement.GetProperty("outcome").GetString(), Is.EqualTo("committed"));
                Assert.That(diagnostic.RootElement.GetProperty("fixtureId").GetString(), Is.EqualTo(fixtureId));
                Assert.That(diagnostic.RootElement.GetProperty("readback").GetString(), Does.Contain("spec-read"));
            }
            Assert.That(File.Exists(reportFailurePath), Is.False);
            var readPath = Path.Combine(scratch, "fixture-read.json");
            var read = RunCli("spec-read", ["--project", project, "--version", "1.0.0.0", "--fixture-id", fixtureId, "--out", readPath]);
            Assert.That(read.ExitCode, Is.Zero, read.Output);
            Assert.That(new SpecificationStore().ReadFixtureLifecycleBaseline(project, "1.0.0.0", fixtureId).Status,
                Is.EqualTo(FixtureLifecycleBaselineStatus.Available));
            Assert.That(File.ReadAllText(Path.Combine(project, "1.0.0.0", "Specifications", "Fixtures", fixtureId, "applied.md")),
                Is.EqualTo(RevisedMarkdown("Approved report publication scenario.")));
            Assert.That(Directory.GetFiles(Path.Combine(project, "1.0.0.0", "TestCases", fixtureId), "*.csx")
                .Any(path => File.ReadAllText(path).Contains("report publication scenario", StringComparison.Ordinal)), Is.True);

            var runWorkspace = Path.Combine(scratch, "runner-workspace");
            var runReportPath = Path.Combine(runWorkspace, "runner-result.json");
            var run = RunCli("run-local", ["--project", project, "--version", "1.0.0.0", "--fixture", fixtureId,
                "--runner", runner, "--workspace", runWorkspace, "--out", runReportPath], timeoutMilliseconds: 180_000);
            Assert.That(run.ExitCode, Is.Zero, run.Output);
            var report = SpecJson.Read<LocalRunReport>(runReportPath);
            Assert.That(report.ExecutedRows, Is.GreaterThanOrEqualTo(4), JsonSerializer.Serialize(report, SpecJson.Options));
            Assert.That(report.Outcome, Is.EqualTo("passed"), JsonSerializer.Serialize(report, SpecJson.Options));
            Assert.That(report.Rows.Select(item => item.CaseId).Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(2));
            var events = File.ReadAllLines(eventPath);
            Assert.That(events.Count(item => item == "fixture-setup"), Is.EqualTo(1), string.Join(",", events));
            Assert.That(events.Count(item => item == "fixture-teardown"), Is.EqualTo(1), string.Join(",", events));
            Assert.That(events.Count(item => item == "row-setup"), Is.EqualTo(report.ExecutedRows), string.Join(",", events));
            Assert.That(events.Count(item => item == "row-teardown"), Is.EqualTo(report.ExecutedRows), string.Join(",", events));
            Assert.That(events.First(), Is.EqualTo("fixture-setup"));
            Assert.That(events.Last(), Is.EqualTo("fixture-teardown"));
            Assert.That(events.Length, Is.EqualTo(2 + report.ExecutedRows * 2), string.Join(",", events));
            for (var index = 1; index < events.Length - 1; index += 2)
            {
                Assert.That(events[index], Is.EqualTo("row-setup"), string.Join(",", events));
                Assert.That(events[index + 1], Is.EqualTo("row-teardown"), string.Join(",", events));
            }
            var commandEvidence = Path.Combine(scratch, "cli-commands.txt");
            var cliDll = Path.Combine(AppContext.BaseDirectory, "Pixel.Automation.Authoring.Cli.dll");
            File.WriteAllLines(commandEvidence, [
                $"dotnet \"{cliDll}\" fixture-lifecycle-plan {string.Join(' ', successfulLifecycleArgs)} --out {approvalPath}",
                $"dotnet \"{cliDll}\" fixture-lifecycle-apply {string.Join(' ', successfulLifecycleArgs)} --plan {approvalPath} --out {lifecycleApplyReport}",
                $"dotnet \"{cliDll}\" spec-read --project {project} --version 1.0.0.0 --fixture-id {fixtureId} --out {readPath}",
                $"dotnet \"{cliDll}\" run-local --project {project} --version 1.0.0.0 --fixture {fixtureId} --runner {runner} --workspace {runWorkspace} --out {runReportPath}"
            ]);
            TestContext.Progress.WriteLine($"M3-C4 runner evidence: fixture={fixtureId}; cases={string.Join(',', caseIds)}; names={string.Join(',', fixture.Cases.Select(item => item.Name))}; caseCount={fixture.Cases.Count}; rows={report.ExecutedRows}; outcome={report.Outcome}; events={string.Join(',', events)}; eventPath={eventPath}; reportPath={runReportPath}; workspace={runWorkspace}; commands={commandEvidence}");
        }
        finally
        {
            TestContext.Progress.WriteLine($"M3-C4 retained artifacts: {scratch}");
        }
    }

    private static void SetNativeName(string path, string id, string name)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(path))!;
        var node = FindNativeNode(root, id) ?? throw new AssertionException($"Native component '{id}' was not found in '{path}'.");
        node["Name"] = name;
        File.WriteAllText(path, root.ToJsonString(SpecJson.Options));
    }

    private static string WithLifecycleExpectation(string markdown, string stepKey, string expected) =>
        markdown.Replace("Fixture lifecycle test specification.",
            $"Fixture lifecycle test specification.\n\n| Step key | Observe | Compare | Expected |\n| --- | --- | --- | --- |\n| `{stepKey}` | fixture status | equals | Literal: \"{expected}\" |",
            StringComparison.Ordinal);

    private static void AddUnmappedLifecycleComponent(string path, string scopeType, string templateId, string name)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(path))!;
        var template = FindNativeNode(root, templateId) ?? throw new AssertionException($"Native component '{templateId}' was not found.");
        var scope = FindNativeTypeNode(root, scopeType) ?? throw new AssertionException($"Native lifecycle scope '{scopeType}' was not found.");
        var clone = (System.Text.Json.Nodes.JsonObject)template.DeepClone();
        clone["Id"] = Guid.NewGuid().ToString("D");
        clone["Name"] = name;
        clone["ProcessOrder"] = 99;
        (scope["Components"] as System.Text.Json.Nodes.JsonArray ?? throw new AssertionException("Scope has no Components array."))
            .Add(clone);
        File.WriteAllText(path, root.ToJsonString(SpecJson.Options));
    }

    private static System.Text.Json.Nodes.JsonNode? FindNativeTypeNode(System.Text.Json.Nodes.JsonNode node, string typeName)
    {
        if (node is System.Text.Json.Nodes.JsonObject obj)
        {
            var type = obj["$type"]?.GetValue<string>() ?? "";
            if (type.Contains(typeName, StringComparison.Ordinal)) return obj;
            foreach (var child in obj.Select(pair => pair.Value))
                if (child is not null && FindNativeTypeNode(child, typeName) is { } found) return found;
        }
        else if (node is System.Text.Json.Nodes.JsonArray array)
            foreach (var child in array)
                if (child is not null && FindNativeTypeNode(child, typeName) is { } found) return found;
        return null;
    }

    private static string EmptyLifecycleFixtureMarkdown(string fixtureKey, string applicationId = "33333333-3333-4333-8333-333333333333") =>
        BuildFixtureMarkdown(fixtureKey, applicationId);

    private static string BuildFixtureMarkdown(string fixtureKey, string applicationId,
        params (string Scope, string Key, string Text)[] steps)
    {
        var scopes = new[] { "setup once", "setup for each data row", "teardown for each data row", "teardown once" };
        var lines = new List<string> { "# Stock Search", "", $"<!-- pixel-spec v1 fixture {fixtureKey} -->", "" };
        var associations = new List<string>();
        foreach (var scope in scopes)
        {
            lines.Add("## " + (scope switch
            {
                "setup once" => "Setup once",
                "setup for each data row" => "Setup for each data row",
                "teardown for each data row" => "Teardown for each data row",
                _ => "Teardown once"
            }));
            lines.Add("");
            var scopeSteps = steps.Where(step => step.Scope == scope).ToArray();
            for (var index = 0; index < scopeSteps.Length; index++)
            {
                var step = scopeSteps[index];
                lines.Add($"{index + 1}. {step.Text}");
                var fingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope + "\n" + step.Text)));
                associations.Add($"| {step.Key} | {scope}, step {index + 1} | `{fingerprint}` |");
            }
            lines.Add("");
        }
        lines.AddRange(["## Agent step map", "", "Fingerprints are SHA-256 of the exact step text plus its lifecycle scope.", "",
            "| Step key | Source | Fingerprint |", "| --- | --- | --- |"]);
        lines.AddRange(associations);
        lines.AddRange(["", "## Review details", "", "Fixture lifecycle test specification.", "", "## Controls and prefabs", "",
            "### Application: Fixture application", "", $"Application ID: `{applicationId}`", "", "#### Controls", "",
            "| Logical key | Label | Used by step keys | Native control ID |", "| --- | --- | --- | --- |"]);
        return string.Join("\n", lines);
    }

    private static string WithLifecycleControlBinding(string markdown, string controlId, string stepKey) =>
        markdown.Replace("| Logical key | Label | Used by step keys | Native control ID |\n| --- | --- | --- | --- |",
            "| Logical key | Label | Used by step keys | Native control ID |\n| --- | --- | --- | --- |\n" +
            $"| lifecycle-target | Lifecycle button | {stepKey} | `{controlId}` |", StringComparison.Ordinal);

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

    private static System.Text.Json.Nodes.JsonNode? FindNativeNode(System.Text.Json.Nodes.JsonNode? node, string id)
    {
        if (node is System.Text.Json.Nodes.JsonObject obj)
        {
            if (obj["Id"]?.GetValue<string>() == id) return obj;
            foreach (var child in obj.Select(pair => pair.Value))
                if (FindNativeNode(child, id) is { } found) return found;
        }
        else if (node is System.Text.Json.Nodes.JsonArray array)
            foreach (var child in array)
                if (FindNativeNode(child, id) is { } found) return found;
        return null;
    }

    private static SortedDictionary<string, string> HashCaseTrees(string project, string version, string fixture, params string[] caseIds)
    {
        var hashes = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var caseId in caseIds)
        foreach (var root in new[]
                 {
                     Path.Combine(project, version, "TestCases", fixture, caseId),
                     Path.Combine(project, version, "Specifications", "Fixtures", fixture, "Cases", caseId)
                 })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                hashes[Path.GetRelativePath(project, file).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        }
        return hashes;
    }

    private static (int ExitCode, string Output) RunCli(string command, IEnumerable<string> options,
        IReadOnlyDictionary<string, string>? environment = null, int timeoutMilliseconds = 30_000)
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
        if (!process.WaitForExit(timeoutMilliseconds))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The authoring CLI did not exit within 30 seconds.");
        }
        Task.WaitAll(stdout, stderr);
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private sealed class LocalHttpCapture : IDisposable
    {
        private readonly TcpListener listener;
        private readonly string html;
        private readonly Task serving;
        private readonly CancellationTokenSource cancellation = new();

        private LocalHttpCapture(TcpListener listener, string url, string html)
        {
            this.listener = listener;
            Url = url;
            this.html = html;
            serving = Task.Run(ServeAsync);
        }

        public string Url { get; }

        public static LocalHttpCapture Start(string html)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            var url = $"http://127.0.0.1:{endpoint.Port}/";
            return new LocalHttpCapture(listener, url, html);
        }

        private async Task ServeAsync()
        {
            var body = Encoding.UTF8.GetBytes(html);
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            while (!cancellation.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(cancellation.Token); }
                catch (OperationCanceledException) { return; }
                catch (SocketException) when (cancellation.IsCancellationRequested) { return; }
                using (client)
                {
                    var stream = client.GetStream();
                    using (var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true))
                    {
                        string? line;
                        while ((line = await reader.ReadLineAsync()) is not null && line.Length != 0) { }
                    }
                    await stream.WriteAsync(header, cancellation.Token);
                    await stream.WriteAsync(body, cancellation.Token);
                }
            }
        }

        public void Dispose()
        {
            cancellation.Cancel();
            listener.Stop();
            try { serving.Wait(TimeSpan.FromSeconds(3)); }
            catch (AggregateException) { }
            cancellation.Dispose();
        }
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
