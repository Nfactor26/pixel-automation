using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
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

    private static (int ExitCode, string Output) RunCli(string command, IEnumerable<string> options)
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
