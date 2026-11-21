using System.Security.Cryptography;
using System.Text;
using Pixel.Automation.Core;
using NativeSerializer = Pixel.Automation.Authoring.InstallationAwareNativeSerializer;

namespace Pixel.Automation.Authoring;

/// <summary>A read-only proposal for creating a native fixture from an enriched Markdown specification.</summary>
public sealed record FixtureSpecificationPlan(
    int SchemaVersion,
    string ProjectDirectory,
    string ProjectId,
    string Version,
    string BaseRevision,
    string NativeRequestHash,
    string FixtureId,
    string FixtureName,
    string MarkdownDigest,
    IReadOnlyList<AppendFileChange> NativeChanges,
    string EditableMarkdownPath,
    string AppliedSnapshotPath,
    IReadOnlyList<ControlCaptureEvidence>? SelectedControlCaptures = null);

public sealed record CaseSpecificationPlan(
    int SchemaVersion, string ProjectDirectory, string ProjectId, string Version, string BaseRevision,
    string NativeRequestHash, string FixtureId, string CaseId, string CaseName, string MarkdownDigest,
    IReadOnlyList<AppendFileChange> NativeChanges, string EditableMarkdownPath, string AppliedSnapshotPath,
    IReadOnlyList<ControlCaptureEvidence>? SelectedControlCaptures = null);

public sealed record ResolvedAttachmentControlPin(string LogicalKey, string Label, string ApplicationId,
    string ControlId, string? ExistingVersion, string ProposedVersion, string Disposition);

public sealed record CaseSpecificationAttachmentPlan(int SchemaVersion, string ProjectDirectory, string ProjectId,
    string Version, string BaseRevision, string NativeRequestHash, string FixtureId, string CaseId,
    string ExistingCaseName, string ProposedCaseName, bool RenameRequested,
    string MarkdownDigest, TestSpec ProposedWorkflow, InspectedDataSource SelectedDataSource,
    IReadOnlyList<ResolvedAttachmentControlPin> ResolvedControlPins,
    IReadOnlyList<AppendFileChange> ProposedNativeWrites, IReadOnlyList<AppendFileChange> ProposedMarkdownWrites,
    string EditableMarkdownPath, string AppliedSnapshotPath, ProjectAppendPlan NativePlan,
    IReadOnlyList<ControlCaptureEvidence>? SelectedControlCaptures = null);

/// <summary>Plans creation of an empty native fixture without publishing native or Markdown files.</summary>
public sealed class FixtureSpecificationPlanner
{
    private readonly ProjectAppendService appendPlanner;

    public FixtureSpecificationPlanner(ProjectAppendService? appendPlanner = null) =>
        this.appendPlanner = appendPlanner ?? new ProjectAppendService();

    public FixtureSpecificationPlan Plan(string projectDirectory, string version, string enrichedMarkdown,
        AutomationSpec nativeInput, AuthoringContext context, string fileName = "<fixture-specification>")
    {
        if (enrichedMarkdown is null)
            throw new AuthoringException("SPEC_FIXTURE_MARKDOWN_REQUIRED", "An enriched fixture Markdown document is required.", property: "markdown");
        if (nativeInput is null || context is null)
            throw new AuthoringException("FIXTURE_PLAN_INPUT_INVALID", "Native authoring input and runtime context are required.");

        var draft = MarkdownDraftReader.ReadEnriched(enrichedMarkdown, fileName);
        if (draft.Kind != DraftKind.Fixture)
            throw new AuthoringException("SPEC_FIXTURE_REQUIRED", "Fixture planning requires an enriched fixture document.", property: "markdown");
        if (string.IsNullOrWhiteSpace(draft.SpecificationKey))
            throw new AuthoringException("SPEC_FIXTURE_KEY_REQUIRED", "The enriched fixture document must declare a stable fixture key.", property: "markdown");
        if (nativeInput.Fixtures is not { Count: 1 } || nativeInput.Fixtures[0] is null)
            throw new AuthoringException("FIXTURE_PLAN_SHAPE", "Native fixture planning requires exactly one fixture input.", property: "fixtures");

        var requestedFixture = nativeInput.Fixtures[0];
        if (!string.Equals(requestedFixture.Key, draft.SpecificationKey, StringComparison.Ordinal))
            throw new AuthoringException("SPEC_FIXTURE_KEY_MISMATCH",
                $"Native fixture key '{requestedFixture.Key}' does not match Markdown stable key '{draft.SpecificationKey}'.", property: "fixtures[0].key");
        if (requestedFixture.Tests is null)
            throw new AuthoringException("FIXTURE_PLAN_INPUT_INVALID", "The native fixture input must contain a test list.", property: "fixtures[0].tests");
        if (requestedFixture.Tests.Count != 0)
            throw new AuthoringException("FIXTURE_PLAN_CASES_UNSUPPORTED",
                "Fixture creation plans cannot include cases. Plan the fixture first, then add cases in a separate operation.", property: "fixtures[0].tests");

        var planInput = CopyForPlanning(nativeInput, requestedFixture, draft.Title);
        var nativePlan = appendPlanner.PlanEmptyFixture(projectDirectory, version, planInput, context);
        var fixtureFileChanges = nativePlan.Changes.Where(change => change.Operation == "add" &&
            change.Path.EndsWith(".fixture", StringComparison.OrdinalIgnoreCase)).ToArray();
        var fixtureIds = fixtureFileChanges.Select(change => FixtureIdFromNativePath(change.Path, version))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (fixtureIds.Length != 1)
            throw new AuthoringException("FIXTURE_PLAN_INVALID", "The native append planner did not produce exactly one new fixture metadata path.");

        var fixtureId = fixtureIds[0];
        var durableRoot = $"{version}/Specifications/Fixtures/{fixtureId}";
        var proposedWrites = nativePlan.Changes.Concat([new AppendFileChange(
            FixtureLifecycleBaselineCapture.RelativePath(version, fixtureId), "add")]).ToArray();
        return new FixtureSpecificationPlan(
            1,
            nativePlan.ProjectDirectory,
            nativePlan.ProjectId,
            nativePlan.Version,
            nativePlan.BaseRevision,
            nativePlan.RequestHash,
            fixtureId,
            planInput.Fixtures[0].Name,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(enrichedMarkdown))),
            proposedWrites,
            durableRoot + "/editable.md",
            durableRoot + "/applied.md",
            nativePlan.SelectedControlCaptures);
    }

    public CaseSpecificationPlan PlanCase(string projectDirectory, string version, string fixtureId,
        string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context,
        string fileName = "<case-specification>")
        => PlanCaseCore(projectDirectory, version, fixtureId, enrichedMarkdown, nativeInput, context, fileName, null);

    /// <summary>Plans attaching a reviewed specification to an existing empty native case without publishing changes.</summary>
    public CaseSpecificationAttachmentPlan PlanAttachCase(string projectDirectory, string version, string fixtureId,
        string caseId, string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context,
        string fileName = "<case-specification>")
    {
        if (nativeInput is null || context is null)
            throw new AuthoringException("CASE_ATTACHMENT_INPUT_INVALID", "Native authoring input and runtime context are required.");
        if (!Guid.TryParseExact(fixtureId, "D", out _) || !Guid.TryParseExact(caseId, "D", out _))
            throw new AuthoringException("CASE_ATTACHMENT_ID_INVALID", "Specify fixture and case IDs in GUID form.");
        var draft = MarkdownDraftReader.ReadEnriched(enrichedMarkdown, fileName);
        if (draft.Kind != DraftKind.Case)
            throw new AuthoringException("SPEC_CASE_REQUIRED", "Case attachment requires an enriched case document.", property: "markdown");
        if (draft.FixtureNativeId is not null && !string.Equals(draft.FixtureNativeId, fixtureId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SPEC_CASE_FIXTURE_MISMATCH", "The Markdown fixture ID does not match the selected native fixture.", property: "markdown.fixture");
        if (nativeInput.Fixtures is not { Count: 1 } || nativeInput.Fixtures[0] is null ||
            !string.Equals(nativeInput.Fixtures[0].Key, draft.FixtureSpecKey, StringComparison.Ordinal) ||
            nativeInput.Fixtures[0].Tests is not { Count: 1 } || nativeInput.Fixtures[0].Tests[0] is null ||
            !string.Equals(nativeInput.Fixtures[0].Tests[0].Key, draft.SpecificationKey, StringComparison.Ordinal))
            throw new AuthoringException("SPEC_CASE_KEY_MISMATCH", "Native input must contain one fixture and case matching the enriched Markdown keys.", property: "fixtures");
        if (nativeInput.DataSources.Any(source => !AutomationSpecDefaults.IsCanonicalEmptyDataSource(source)))
            throw new AuthoringException("CASE_DATA_SOURCE_CREATION_UNSUPPORTED", "Attachment planning can reuse registered data sources only.", property: "dataSources");
        if (draft.DataSourceSelection != DraftDataSourceSelection.Selected || draft.DataSource is null)
            throw new AuthoringException("SPEC_DATA_SOURCE_REQUIRED", "Select a registered data source before planning this attachment.", property: "dataSource");

        var inspection = new ProjectInspectionService().Inspect(projectDirectory, version);
        var fixture = inspection.Fixtures.SingleOrDefault(item => string.Equals(item.Id, fixtureId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("FIXTURE_NOT_FOUND", $"Fixture '{fixtureId}' does not exist in project version '{version}'.");
        var selectedCase = fixture.Cases.SingleOrDefault(item => string.Equals(item.Id, caseId, StringComparison.OrdinalIgnoreCase));
        if (selectedCase is null)
        {
            var actualFixture = inspection.Fixtures.SingleOrDefault(item => item.Cases.Any(test =>
                string.Equals(test.Id, caseId, StringComparison.OrdinalIgnoreCase)));
            if (actualFixture is not null)
                throw new AuthoringException("CASE_FIXTURE_MISMATCH", $"Case '{caseId}' belongs to fixture '{actualFixture.Id}', not selected fixture '{fixtureId}'.");
            throw new AuthoringException("CASE_NOT_FOUND", $"Case '{caseId}' does not exist in fixture '{fixtureId}'.");
        }
        if (!string.Equals(selectedCase.FixtureId, fixture.Id, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CASE_FIXTURE_MISMATCH", $"Case '{caseId}' metadata does not belong to selected fixture '{fixtureId}'.");
        var registeredSource = inspection.DataSources.SingleOrDefault(source =>
            string.Equals(source.Id, draft.DataSource.NativeId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("DATA_SOURCE_NOT_FOUND", $"Data source '{draft.DataSource.NativeId}' is not registered in project version '{version}'.", property: "dataSource.nativeId");
        if (!string.Equals(nativeInput.Fixtures[0].Tests[0].DataSource, registeredSource.Id, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SPEC_DATA_SOURCE_MISMATCH", "Native input data source must match the Markdown-selected registered source.", property: "fixtures[0].tests[0].dataSource");

        var caseRoot = Path.Combine(Path.GetFullPath(projectDirectory), version, "TestCases", fixtureId, caseId);
        var caseProcessPath = Path.Combine(caseRoot, caseId + ".proc");
        if (!File.Exists(caseProcessPath))
            throw new AuthoringException("TEST_INVALID", $"Case '{caseId}' has no native process file.");
        var caseMetadataPath = Path.Combine(caseRoot, caseId + ".test");
        if (!File.Exists(caseMetadataPath))
            throw new AuthoringException("TEST_INVALID", $"Case '{caseId}' has no native metadata file.");
        var nativeMetadata = new NativeSerializer().Deserialize<Pixel.Automation.Core.TestData.TestCase>(caseMetadataPath);
        if (!string.Equals(nativeMetadata.TestCaseId, selectedCase.Id, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(nativeMetadata.FixtureId, fixture.Id, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CASE_FIXTURE_MISMATCH", $"Case '{caseId}' native metadata does not belong to selected fixture '{fixtureId}'.");
        if (string.IsNullOrWhiteSpace(nativeMetadata.ScriptFile) || Path.IsPathRooted(nativeMetadata.ScriptFile))
            throw new AuthoringException("CASE_INITIALIZATION_INVALID", $"Case '{caseId}' does not reference a safe initialization script.");
        var versionRoot = Path.GetFullPath(Path.Combine(Path.GetFullPath(projectDirectory), version));
        var initializationPath = Path.GetFullPath(Path.Combine(versionRoot, nativeMetadata.ScriptFile.Replace('/', Path.DirectorySeparatorChar)));
        var relativeInitializationPath = Path.GetRelativePath(versionRoot, initializationPath);
        if (relativeInitializationPath == ".." || relativeInitializationPath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            Path.IsPathRooted(relativeInitializationPath))
            throw new AuthoringException("CASE_INITIALIZATION_INVALID", $"Case '{caseId}' initialization script points outside its native project version.");
        ApplicationAuthoringService.ValidateNoLinks(initializationPath);
        if (!File.Exists(initializationPath))
            throw new AuthoringException("CASE_INITIALIZATION_MISSING", $"Case '{caseId}' initialization script '{nativeMetadata.ScriptFile}' is missing.");
        if (!string.IsNullOrWhiteSpace(File.ReadAllText(initializationPath)))
            throw new AuthoringException("CASE_NOT_EMPTY", $"Case '{caseId}' already contains initialization script content.");
        var nativeCaseRoot = new NativeSerializer().Deserialize<Entity>(caseProcessPath);
        if (nativeCaseRoot.Entities.Any() || nativeCaseRoot.Components.Count != 0)
            throw new AuthoringException("CASE_NOT_EMPTY", $"Case '{caseId}' already contains native workflow content.");

        var existingName = selectedCase.Name;
        var requestedName = nativeInput.Fixtures[0].Tests[0].Name;
        var proposedName = string.IsNullOrWhiteSpace(requestedName) ? existingName : requestedName;
        var proposed = NormalizeAttachmentInput(nativeInput, nativeInput.Fixtures[0], draft.Title,
            registeredSource.Id, proposedName);
        var bindingResolution = ControlCaptureBindingResolver.Resolve(projectDirectory, version, proposed, context);
        proposed = bindingResolution.Specification;
        context = bindingResolution.Context;
        var stagedInspection = (ProjectInspection?)null;
        var nativePlan = appendPlanner.PlanAttachCase(projectDirectory, version, fixtureId, caseId,
            draft.SpecificationKey!, proposed, context,
            new Dictionary<string, string>(StringComparer.Ordinal) { [registeredSource.Id] = registeredSource.Id },
            stagedProject => stagedInspection = new ProjectInspectionService().Inspect(stagedProject, version));
        if (!string.Equals(nativePlan.BaseRevision, inspection.Revision, StringComparison.Ordinal))
            throw new AuthoringException("STALE_REVISION", "The project changed while attachment planning was validating its selected case. Create a new plan.");
        if (!string.Equals(nativePlan.ExistingFixtureId, fixtureId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(nativePlan.TestId, caseId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CASE_ATTACHMENT_PLAN_INVALID", "Native planning changed the selected fixture or case identity.");
        if (stagedInspection is null)
            throw new AuthoringException("CASE_ATTACHMENT_PLAN_INVALID", "Native staging did not return an inspection of the proposed case.");
        var stagedFixture = stagedInspection.Fixtures.SingleOrDefault(item => string.Equals(item.Id, fixtureId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("CASE_ATTACHMENT_PLAN_INVALID", "The staged workflow no longer contains the selected fixture.");
        var stagedCase = stagedFixture.Cases.SingleOrDefault(item => string.Equals(item.Id, caseId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("CASE_ATTACHMENT_PLAN_INVALID", "The staged workflow no longer contains the selected case.");
        if (!string.Equals(stagedCase.Name, proposedName, StringComparison.Ordinal))
            throw new AuthoringException("CASE_ATTACHMENT_PLAN_INVALID", $"The staged case name '{stagedCase.Name}' does not match proposed name '{proposedName}'.");
        if (!string.Equals(stagedCase.DataSourceId, registeredSource.Id, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CASE_ATTACHMENT_PLAN_INVALID", $"The staged case data source '{stagedCase.DataSourceId}' does not match selected source '{registeredSource.Id}'.");

        static IEnumerable<StepSpec> FlattenSteps(IEnumerable<StepSpec> steps)
        {
            foreach (var step in steps)
            {
                yield return step;
                foreach (var nested in FlattenSteps(step.Slots.Values.SelectMany(slot => slot))) yield return nested;
            }
        }
        var workflowUses = new HashSet<(string StepKey, string ApplicationId, string ControlId)>();
        foreach (var step in FlattenSteps(proposed.Fixtures[0].Tests[0].Steps))
        {
            var bindingStepKey = string.IsNullOrWhiteSpace(step.ScenarioStepKey) ? step.Key : step.ScenarioStepKey;
            if (step.Control is not null)
            {
                var control = context.Control(step.Control);
                workflowUses.Add((bindingStepKey, control.ApplicationId.ToUpperInvariant(), control.Id.ToUpperInvariant()));
            }
            foreach (var controlPath in step.ControlPath)
            {
                var control = context.Control(controlPath.Resource);
                workflowUses.Add((bindingStepKey, control.ApplicationId.ToUpperInvariant(), control.Id.ToUpperInvariant()));
            }
        }
        var markdownUses = new HashSet<(string StepKey, string ApplicationId, string ControlId)>();
        foreach (var application in draft.Applications ?? [])
        foreach (var binding in application.Controls)
        foreach (var stepKey in binding.UsedByStepKeys)
            markdownUses.Add((stepKey, application.NativeApplicationId.ToUpperInvariant(), binding.NativeControlId.ToUpperInvariant()));
        if (!markdownUses.SetEquals(workflowUses))
            throw new AuthoringException("CASE_CONTROL_BINDING_MISMATCH",
                "Markdown control IDs and step bindings must match the controls used by the proposed native workflow.");

        var actualUsedControls = stagedCase.Controls.Select(control =>
            (ApplicationId: control.ApplicationId.ToUpperInvariant(), ControlId: control.ControlId.ToUpperInvariant()))
            .ToHashSet();
        var reviewedControls = markdownUses.Select(use => (ApplicationId: use.ApplicationId, ControlId: use.ControlId)).ToHashSet();
        if (!actualUsedControls.SetEquals(reviewedControls))
            throw new AuthoringException("CASE_CONTROL_BINDING_MISMATCH",
                "Markdown control IDs do not match the stable control IDs present in the staged native workflow.");

        var pins = new List<ResolvedAttachmentControlPin>();
        foreach (var usedControl in actualUsedControls.OrderBy(control => control.ApplicationId, StringComparer.Ordinal)
                     .ThenBy(control => control.ControlId, StringComparer.Ordinal))
        {
            var stagedPin = stagedInspection.ControlPins.SingleOrDefault(pin =>
                string.Equals(pin.ApplicationId, usedControl.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(pin.ControlId, usedControl.ControlId, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(stagedPin?.Version))
                throw new AuthoringException("CONTROL_PIN_NOT_FOUND", $"Staged workflow control '{usedControl.ControlId}' has no resolved project version pin.");
            var existingPin = inspection.ControlPins.SingleOrDefault(pin =>
                string.Equals(pin.ApplicationId, usedControl.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(pin.ControlId, usedControl.ControlId, StringComparison.OrdinalIgnoreCase));
            var disposition = existingPin is null ? "add" : "existing";
            foreach (var binding in (draft.Applications ?? []).SelectMany(app => app.Controls
                         .Where(item => string.Equals(app.NativeApplicationId, usedControl.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                             string.Equals(item.NativeControlId, usedControl.ControlId, StringComparison.OrdinalIgnoreCase))))
                pins.Add(new(binding.LogicalKey, binding.Label, stagedPin.ApplicationId, stagedPin.ControlId,
                    existingPin?.Version, stagedPin.Version, disposition));
        }
        var markdownRoot = $"{version}/Specifications/Fixtures/{fixtureId}/Cases/{caseId}";
        var editablePath = markdownRoot + "/editable.md";
        var appliedPath = markdownRoot + "/applied.md";
        var baselinePath = markdownRoot + "/workflow-baseline.json";
        var projectRoot = Path.GetFullPath(projectDirectory);
        AppendFileChange MarkdownChange(string path) => new(path,
            File.Exists(Path.Combine(projectRoot, path.Replace('/', Path.DirectorySeparatorChar))) ? "update" : "add");
        var attachmentNativePlan = nativePlan with
        {
            Changes = nativePlan.Changes.Append(new AppendFileChange(baselinePath, "add")).ToArray()
        };
        return new CaseSpecificationAttachmentPlan(1, nativePlan.ProjectDirectory, nativePlan.ProjectId, nativePlan.Version,
            nativePlan.BaseRevision, nativePlan.RequestHash, fixtureId, caseId, existingName, proposedName,
            !string.IsNullOrWhiteSpace(requestedName) && !string.Equals(existingName, proposedName, StringComparison.Ordinal),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(enrichedMarkdown))), proposed.Fixtures[0].Tests[0],
            registeredSource, pins, attachmentNativePlan.Changes.ToArray(), [MarkdownChange(editablePath), MarkdownChange(appliedPath)],
            editablePath, appliedPath, attachmentNativePlan, attachmentNativePlan.SelectedControlCaptures);
    }

    /// <summary>Applies an approved attachment to its existing empty native case in one recoverable transaction.</summary>
    public CaseSpecificationAttachmentPlan ApplyAttachCase(string projectDirectory, string version, string fixtureId,
        string caseId, string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context,
        CaseSpecificationAttachmentPlan approved, string fileName = "<case-specification>") =>
        ApplyAttachCaseCore(projectDirectory, version, fixtureId, caseId, enrichedMarkdown, nativeInput, context,
            approved, fileName, null);

    internal CaseSpecificationAttachmentPlan ApplyAttachCaseWithPublicationHook(string projectDirectory, string version,
        string fixtureId, string caseId, string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context,
        CaseSpecificationAttachmentPlan approved, Action<int> afterPublish, string fileName = "<case-specification>",
        Action<CaseWorkflowBaseline>? beforeBaselineValidation = null) =>
        ApplyAttachCaseCore(projectDirectory, version, fixtureId, caseId, enrichedMarkdown, nativeInput, context,
            approved, fileName, afterPublish, beforeBaselineValidation);

    private CaseSpecificationAttachmentPlan ApplyAttachCaseCore(string projectDirectory, string version, string fixtureId,
        string caseId, string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context,
        CaseSpecificationAttachmentPlan approved, string fileName, Action<int>? afterPublish,
        Action<CaseWorkflowBaseline>? beforeBaselineValidation = null)
    {
        if (approved is null)
            throw new AuthoringException("CASE_ATTACHMENT_PLAN_REQUIRED", "An approved attachment plan is required.", property: "plan");
        var current = PlanAttachCase(projectDirectory, version, fixtureId, caseId, enrichedMarkdown, nativeInput, context, fileName);
        if (current.SelectedControlCaptures is { Count: > 0 } && approved.SelectedControlCaptures is null)
            throw new AuthoringException("CONTROL_CAPTURE_EVIDENCE_REQUIRED", "This attachment approval predates selected-capture evidence. Create a fresh plan before applying.");
        if (!SameControlCaptureEvidence(approved.SelectedControlCaptures, current.SelectedControlCaptures))
            throw new AuthoringException("CONTROL_CAPTURE_CHANGED", "A selected capture changed, disappeared, moved screens, or is no longer the selected unpinned version. Create a fresh plan.");
        if (!string.Equals(SpecJson.Serialize(current), SpecJson.Serialize(approved), StringComparison.Ordinal))
            throw new AuthoringException("CASE_ATTACHMENT_PLAN_MISMATCH", "The approved attachment differs from the current proposal. Create a new plan.");
        var markdownWrites = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [approved.EditableMarkdownPath] = enrichedMarkdown,
            [approved.AppliedSnapshotPath] = enrichedMarkdown
        };
        var normalizedInput = NormalizeAttachmentInput(nativeInput, nativeInput.Fixtures![0],
            MarkdownDraftReader.ReadEnriched(enrichedMarkdown, fileName).Title,
            approved.SelectedDataSource.Id, approved.ProposedWorkflow.Name);
        appendPlanner.ApplyAttachCase(projectDirectory, version, fixtureId, caseId, approved.ProposedWorkflow.Key, normalizedInput,
            context, approved.NativePlan,
            new Dictionary<string, string>(StringComparer.Ordinal) { [approved.SelectedDataSource.Id] = approved.SelectedDataSource.Id },
            markdownWrites, afterPublish,
            lockedProject => ValidateAttachmentCaseEmpty(lockedProject, version, fixtureId, caseId),
            stagedPlan =>
            {
                var nativeOnly = stagedPlan with
                {
                    Changes = stagedPlan.Changes.Where(change => change.Path != approved.EditableMarkdownPath &&
                        change.Path != approved.AppliedSnapshotPath).ToArray()
                };
                if (!string.Equals(SpecJson.Serialize(nativeOnly), SpecJson.Serialize(approved.NativePlan), StringComparison.Ordinal))
                    throw new AuthoringException("CASE_ATTACHMENT_PLAN_MISMATCH", "The staged native writes differ from the approved attachment.");
            }, (stagedProject, selectedCaseId) => CaseWorkflowBaselineCapture.Write(stagedProject, version, fixtureId,
                selectedCaseId, approved.AppliedSnapshotPath, beforeBaselineValidation));
        return current;
    }

    private static void ValidateAttachmentCaseEmpty(string project, string version, string fixtureId, string caseId)
    {
        var caseRoot = Path.Combine(project, version, "TestCases", fixtureId, caseId);
        var metadataPath = Path.Combine(caseRoot, caseId + ".test");
        var processPath = Path.Combine(caseRoot, caseId + ".proc");
        if (!File.Exists(metadataPath) || !File.Exists(processPath))
            throw new AuthoringException("TEST_INVALID", $"Case '{caseId}' is missing native metadata or process data.");
        var metadata = new NativeSerializer().Deserialize<Pixel.Automation.Core.TestData.TestCase>(metadataPath);
        if (!string.Equals(metadata.FixtureId, fixtureId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(metadata.TestCaseId, caseId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CASE_FIXTURE_MISMATCH", $"Case '{caseId}' does not belong to fixture '{fixtureId}'.");
        if (string.IsNullOrWhiteSpace(metadata.ScriptFile) || Path.IsPathRooted(metadata.ScriptFile))
            throw new AuthoringException("CASE_INITIALIZATION_INVALID", $"Case '{caseId}' does not reference a safe initialization script.");
        var versionRoot = Path.GetFullPath(Path.Combine(project, version));
        var script = Path.GetFullPath(Path.Combine(versionRoot, metadata.ScriptFile.Replace('/', Path.DirectorySeparatorChar)));
        var relative = Path.GetRelativePath(versionRoot, script);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new AuthoringException("CASE_INITIALIZATION_INVALID", $"Case '{caseId}' initialization script points outside its native project version.");
        ApplicationAuthoringService.ValidateNoLinks(script);
        if (!File.Exists(script)) throw new AuthoringException("CASE_INITIALIZATION_MISSING", $"Case '{caseId}' initialization script is missing.");
        var process = new NativeSerializer().Deserialize<Entity>(processPath);
        if (!string.IsNullOrWhiteSpace(File.ReadAllText(script)) || process.Entities.Any() || process.Components.Count != 0)
            throw new AuthoringException("CASE_NOT_EMPTY", $"Case '{caseId}' is no longer empty.");
    }

    internal CaseSpecificationPlan PlanCaseAndObserveStaging(string projectDirectory, string version, string fixtureId,
        string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context, Action<string> stagedProjectObserver,
        string fileName = "<case-specification>")
        => PlanCaseCore(projectDirectory, version, fixtureId, enrichedMarkdown, nativeInput, context, fileName, stagedProjectObserver);

    private CaseSpecificationPlan PlanCaseCore(string projectDirectory, string version, string fixtureId,
        string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context, string fileName,
        Action<string>? stagedProjectObserver)
    {
        if (nativeInput is null || context is null)
            throw new AuthoringException("CASE_PLAN_INPUT_INVALID", "Native authoring input and runtime context are required.");
        var draft = MarkdownDraftReader.ReadEnriched(enrichedMarkdown, fileName);
        if (draft.Kind != DraftKind.Case)
            throw new AuthoringException("SPEC_CASE_REQUIRED", "Case planning requires an enriched case document.", property: "markdown");
        if (!Guid.TryParseExact(fixtureId, "D", out _))
            throw new AuthoringException("FIXTURE_ID_INVALID", "Specify the selected fixture ID in GUID form.", property: "fixtureId");
        if (draft.FixtureNativeId != null && !string.Equals(draft.FixtureNativeId, fixtureId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SPEC_CASE_FIXTURE_MISMATCH", "The Markdown fixture ID does not match the selected native fixture.", property: "markdown.fixture");
        if (nativeInput.Fixtures is not { Count: 1 } || nativeInput.Fixtures[0] is null ||
            !string.Equals(nativeInput.Fixtures[0].Key, draft.FixtureSpecKey, StringComparison.Ordinal))
            throw new AuthoringException("SPEC_FIXTURE_KEY_MISMATCH", "Native input must contain exactly one fixture matching the Markdown fixture key.", property: "fixtures");
        var fixture = nativeInput.Fixtures[0];
        if (fixture.Tests is not { Count: 1 } || fixture.Tests[0] is null ||
            !string.Equals(fixture.Tests[0].Key, draft.SpecificationKey, StringComparison.Ordinal))
            throw new AuthoringException("SPEC_CASE_KEY_MISMATCH", "Native input must contain exactly one case matching the Markdown stable key.", property: "fixtures[0].tests");
        var inspection = new ProjectInspectionService().Inspect(projectDirectory, version);
        IReadOnlyDictionary<string, string>? existingSourceBindings = null;
        if (nativeInput.DataSources.Any(source => !AutomationSpecDefaults.IsCanonicalEmptyDataSource(source)))
            throw new AuthoringException("CASE_DATA_SOURCE_CREATION_UNSUPPORTED",
                "Case planning can reuse registered data sources only. Create and register the source before planning this case.", property: "dataSources");
        if (draft.DataSourceSelection == DraftDataSourceSelection.Selected)
        {
            var selectedSourceId = draft.DataSource!.NativeId;
            var registeredSource = inspection.DataSources.SingleOrDefault(source => string.Equals(source.Id, selectedSourceId, StringComparison.Ordinal));
            if (registeredSource is null && !inspection.DataSources.Any(source => string.Equals(source.Id, selectedSourceId, StringComparison.OrdinalIgnoreCase)))
                throw new AuthoringException("DATA_SOURCE_NOT_FOUND", $"Data source '{selectedSourceId}' is not registered in project version '{version}'.", property: "dataSource.nativeId");
            registeredSource ??= inspection.DataSources.Single(source => string.Equals(source.Id, selectedSourceId, StringComparison.OrdinalIgnoreCase));
            if (!string.Equals(fixture.Tests[0].DataSource, selectedSourceId, StringComparison.OrdinalIgnoreCase))
                throw new AuthoringException("SPEC_DATA_SOURCE_MISMATCH",
                    $"Native case data source '{fixture.Tests[0].DataSource}' does not match the Markdown-selected native source '{selectedSourceId}'.",
                    property: "fixtures[0].tests[0].dataSource");
            existingSourceBindings = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [registeredSource.Id] = registeredSource.Id
            };
        }
        if (draft.DataSourceSelection == DraftDataSourceSelection.Unspecified)
            throw new AuthoringException("SPEC_DATA_SOURCE_REQUIRED", "Finish selecting a registered data source before planning this case.", property: "dataSource");
        if (draft.DataSourceSelection == DraftDataSourceSelection.None)
            throw new AuthoringException("SPEC_DATA_SOURCE_REQUIRED", "Select an existing Empty Data Source by native ID for a case with no row input.", property: "dataSource");
        var fixtureInspection = inspection.Fixtures
            .SingleOrDefault(item => string.Equals(item.Id, fixtureId, StringComparison.OrdinalIgnoreCase));
        if (fixtureInspection is null)
            throw new AuthoringException("FIXTURE_NOT_FOUND", $"Fixture '{fixtureId}' does not exist in project version '{version}'.");
        var planInput = CopyCaseForPlanning(nativeInput, fixture, draft.Title,
            existingSourceBindings?.Values.SingleOrDefault());
        var nativePlan = existingSourceBindings == null
            ? appendPlanner.Plan(projectDirectory, version, fixtureId, planInput, context)
            : appendPlanner.PlanCase(projectDirectory, version, fixtureId, planInput, context, existingSourceBindings, stagedProjectObserver);
        var caseMetadata = nativePlan.Changes.Where(change => change.Operation == "add" &&
            change.Path.StartsWith($"{version}/TestCases/{fixtureId}/", StringComparison.OrdinalIgnoreCase) &&
            change.Path.EndsWith(".test", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (caseMetadata.Length != 1) throw new AuthoringException("CASE_PLAN_INVALID", "Native append planner did not produce exactly one new case metadata file.");
        var caseParts = caseMetadata[0].Path.Replace('\\', '/').Split('/');
        if (caseParts.Length != 5 || !Guid.TryParseExact(caseParts[3], "D", out _))
            throw new AuthoringException("CASE_PLAN_INVALID", "Native append planner returned an unexpected case metadata path.");
        var testId = caseParts[3];
        var root = $"{version}/Specifications/Fixtures/{fixtureId}/Cases/{testId}";
        var baselinePath = root + "/workflow-baseline.json";
        return new CaseSpecificationPlan(1, nativePlan.ProjectDirectory, nativePlan.ProjectId, nativePlan.Version,
            nativePlan.BaseRevision, nativePlan.RequestHash, fixtureId, testId,
            planInput.Fixtures[0].Tests[0].Name,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(enrichedMarkdown))),
            nativePlan.Changes.Concat(new[]
            {
                new AppendFileChange(root + "/editable.md", "add"),
                new AppendFileChange(root + "/applied.md", "add"),
                new AppendFileChange(baselinePath, "add")
            }).ToArray(),
            root + "/editable.md", root + "/applied.md", nativePlan.SelectedControlCaptures);
    }

    public CaseSpecificationPlan ApplyCase(string projectDirectory, string version, string fixtureId,
        string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context,
        CaseSpecificationPlan approved, string fileName = "<case-specification>") =>
        ApplyCaseCore(projectDirectory, version, fixtureId, enrichedMarkdown, nativeInput, context, approved, fileName, null);

    internal CaseSpecificationPlan ApplyCaseWithPublicationHook(string projectDirectory, string version, string fixtureId,
        string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context,
        CaseSpecificationPlan approved, Action<int> afterPublish, string fileName = "<case-specification>") =>
        ApplyCaseCore(projectDirectory, version, fixtureId, enrichedMarkdown, nativeInput, context, approved, fileName, afterPublish);

    private CaseSpecificationPlan ApplyCaseCore(string projectDirectory, string version, string fixtureId,
        string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context, CaseSpecificationPlan approved,
        string fileName, Action<int>? afterPublish)
    {
        if (approved is null)
            throw new AuthoringException("CASE_PLAN_REQUIRED", "An approved case plan is required.", property: "plan");

        // Reuse the same validation and normalization path as planning. The actual
        // approval comparison runs again from the staged result while the project
        // write lock is held, immediately before the transaction is published.
        var current = PlanCaseCore(projectDirectory, version, fixtureId, enrichedMarkdown, nativeInput, context, fileName, null);
        var draft = MarkdownDraftReader.ReadEnriched(enrichedMarkdown, fileName);
        var inspected = new ProjectInspectionService().Inspect(projectDirectory, version);
        var registeredSource = inspected.DataSources.Single(source =>
            string.Equals(source.Id, draft.DataSource!.NativeId, StringComparison.OrdinalIgnoreCase));
        var existingSourceBindings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [registeredSource.Id] = registeredSource.Id
        };
        var normalizedInput = CopyCaseForPlanning(nativeInput, nativeInput.Fixtures![0], draft.Title, registeredSource.Id);
        if (approved.NativeChanges is null || approved.NativeChanges.Any(change => change is null))
            throw new AuthoringException("CASE_PLAN_MISMATCH", "The approved case plan has no proposed file list.");
        var nativeApproval = new ProjectAppendPlan(1, approved.ProjectDirectory, approved.ProjectId, approved.Version,
            approved.FixtureId, approved.BaseRevision, approved.NativeRequestHash,
            approved.NativeChanges.Where(change => change.Path != current.EditableMarkdownPath &&
                change.Path != current.AppliedSnapshotPath).ToArray(),
            SelectedControlCaptures: approved.SelectedControlCaptures);
        var markdownWrites = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [current.EditableMarkdownPath] = enrichedMarkdown,
            [current.AppliedSnapshotPath] = enrichedMarkdown
        };

        appendPlanner.ApplyCase(current.ProjectDirectory, current.Version, current.FixtureId, normalizedInput,
            context, nativeApproval, existingSourceBindings, markdownWrites, afterPublish,
            (stagedProject, selectedCaseId) => CaseWorkflowBaselineCapture.Write(stagedProject, current.Version,
                current.FixtureId, selectedCaseId, current.AppliedSnapshotPath),
            stagedPlan => ValidateCaseApproval(approved, CreateCasePlan(stagedPlan, enrichedMarkdown, current.FixtureId,
                current.CaseName, current.EditableMarkdownPath, current.AppliedSnapshotPath)));
        return current;
    }

    private static CaseSpecificationPlan CreateCasePlan(ProjectAppendPlan nativePlan, string markdown,
        string fixtureId, string caseName, string editablePath, string appliedPath)
    {
        var testFiles = nativePlan.Changes.Where(change => change.Operation == "add" &&
            change.Path.StartsWith($"{nativePlan.Version}/TestCases/{fixtureId}/", StringComparison.OrdinalIgnoreCase) &&
            change.Path.EndsWith(".test", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (testFiles.Length != 1)
            throw new AuthoringException("CASE_PLAN_INVALID", "The staged native append did not identify exactly one new case.");
        var pieces = testFiles[0].Path.Replace('\\', '/').Split('/');
        if (pieces.Length != 5 || !Guid.TryParseExact(pieces[3], "D", out _))
            throw new AuthoringException("CASE_PLAN_INVALID", "The staged native append returned an unexpected case metadata path.");
        var caseId = pieces[3];
        var root = $"{nativePlan.Version}/Specifications/Fixtures/{fixtureId}/Cases/{caseId}";
        if (editablePath != root + "/editable.md" || appliedPath != root + "/applied.md")
            throw new AuthoringException("CASE_PLAN_INVALID", "The staged specification destinations do not match the native case ID.");
        var changes = nativePlan.Changes.ToArray();
        if (changes.Count(change => change.Path == editablePath && change.Operation == "add") != 1 ||
            changes.Count(change => change.Path == appliedPath && change.Operation == "add") != 1 ||
            changes.Count(change => change.Path == root + "/workflow-baseline.json" && change.Operation == "add") != 1)
            throw new AuthoringException("CASE_PLAN_INVALID", "The staged append did not include both Markdown documents and the baseline destination as new files.");
        return new CaseSpecificationPlan(1, nativePlan.ProjectDirectory, nativePlan.ProjectId, nativePlan.Version,
            nativePlan.BaseRevision, nativePlan.RequestHash, fixtureId, caseId, caseName,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(markdown))), changes, editablePath, appliedPath,
            nativePlan.SelectedControlCaptures);
    }

    private static void ValidateCaseApproval(CaseSpecificationPlan approved, CaseSpecificationPlan actual)
    {
        static bool SameChanges(IReadOnlyList<AppendFileChange>? left, IReadOnlyList<AppendFileChange>? right) =>
            left is not null && right is not null && left.Count == right.Count &&
            left.OrderBy(change => change.Path, StringComparer.Ordinal).ThenBy(change => change.Operation, StringComparer.Ordinal)
                .SequenceEqual(right.OrderBy(change => change.Path, StringComparer.Ordinal).ThenBy(change => change.Operation, StringComparer.Ordinal));

        if (actual.SelectedControlCaptures is { Count: > 0 } && approved.SelectedControlCaptures is null)
            throw new AuthoringException("CONTROL_CAPTURE_EVIDENCE_REQUIRED", "This case approval predates selected-capture evidence. Create a fresh plan before applying.");
        if (!SameControlCaptureEvidence(approved.SelectedControlCaptures, actual.SelectedControlCaptures))
            throw new AuthoringException("CONTROL_CAPTURE_CHANGED", "A selected capture changed, disappeared, moved screens, or is no longer the selected unpinned version. Create a fresh plan.");
        if (approved.SchemaVersion != actual.SchemaVersion ||
            !string.Equals(approved.ProjectDirectory, actual.ProjectDirectory, StringComparison.OrdinalIgnoreCase) ||
            approved.ProjectId != actual.ProjectId || approved.Version != actual.Version ||
            approved.FixtureId != actual.FixtureId || approved.CaseId != actual.CaseId ||
            approved.CaseName != actual.CaseName || approved.BaseRevision != actual.BaseRevision ||
            approved.MarkdownDigest != actual.MarkdownDigest || approved.NativeRequestHash != actual.NativeRequestHash ||
            approved.EditableMarkdownPath != actual.EditableMarkdownPath ||
            approved.AppliedSnapshotPath != actual.AppliedSnapshotPath ||
            !SameChanges(approved.NativeChanges, actual.NativeChanges))
            throw new AuthoringException("CASE_PLAN_MISMATCH",
                "The approved case plan no longer matches the project revision, fixture, Markdown, native input, case ID, or complete proposed file list.");
    }

    public FixtureSpecificationPlan Apply(string projectDirectory, string version, string enrichedMarkdown,
        AutomationSpec nativeInput, AuthoringContext context, FixtureSpecificationPlan approved,
        string fileName = "<fixture-specification>")
        => ApplyCore(projectDirectory, version, enrichedMarkdown, nativeInput, context, approved, fileName, null);

    internal FixtureSpecificationPlan ApplyWithPublicationHook(string projectDirectory, string version,
        string enrichedMarkdown, AutomationSpec nativeInput, AuthoringContext context,
        FixtureSpecificationPlan approved, Action<int> afterPublish, string fileName = "<fixture-specification>") =>
        ApplyCore(projectDirectory, version, enrichedMarkdown, nativeInput, context, approved, fileName, afterPublish);

    private FixtureSpecificationPlan ApplyCore(string projectDirectory, string version, string enrichedMarkdown,
        AutomationSpec nativeInput, AuthoringContext context, FixtureSpecificationPlan approved,
        string fileName, Action<int>? afterPublish)
    {
        if (approved is null)
            throw new AuthoringException("FIXTURE_PLAN_REQUIRED", "An approved fixture plan is required.", property: "plan");
        var current = Plan(projectDirectory, version, enrichedMarkdown, nativeInput, context, fileName);
        if (current.SelectedControlCaptures is { Count: > 0 } && approved.SelectedControlCaptures is null)
            throw new AuthoringException("CONTROL_CAPTURE_EVIDENCE_REQUIRED", "This fixture approval predates selected-capture evidence. Create a fresh plan before applying.");
        if (!SameControlCaptureEvidence(approved.SelectedControlCaptures, current.SelectedControlCaptures))
            throw new AuthoringException("CONTROL_CAPTURE_CHANGED", "A selected capture changed, disappeared, moved screens, or is no longer the selected unpinned version. Create a fresh plan.");
        if (approved.SchemaVersion != current.SchemaVersion ||
            !string.Equals(approved.ProjectDirectory, current.ProjectDirectory, StringComparison.OrdinalIgnoreCase) ||
            approved.ProjectId != current.ProjectId || approved.Version != current.Version ||
            approved.BaseRevision != current.BaseRevision || approved.NativeRequestHash != current.NativeRequestHash ||
            approved.FixtureId != current.FixtureId || approved.MarkdownDigest != current.MarkdownDigest ||
            approved.FixtureName != current.FixtureName ||
            approved.NativeChanges is null || !approved.NativeChanges.SequenceEqual(current.NativeChanges) ||
            approved.EditableMarkdownPath != current.EditableMarkdownPath ||
            approved.AppliedSnapshotPath != current.AppliedSnapshotPath)
            throw new AuthoringException("FIXTURE_PLAN_MISMATCH", "The approved fixture plan no longer matches the project, Markdown, native input, or proposed paths.");

        var expected = new ProjectAppendPlan(1, current.ProjectDirectory, current.ProjectId, current.Version,
            null, current.BaseRevision, current.NativeRequestHash, current.NativeChanges,
            SelectedControlCaptures: current.SelectedControlCaptures);
        appendPlanner.ApplyEmptyFixture(current.ProjectDirectory, current.Version,
            CopyForPlanning(nativeInput, nativeInput.Fixtures![0], MarkdownDraftReader.ReadEnriched(enrichedMarkdown, fileName).Title),
            context, expected, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [current.EditableMarkdownPath] = enrichedMarkdown,
                [current.AppliedSnapshotPath] = enrichedMarkdown
            }, afterPublish, (stagedProject, fixtureId) => FixtureLifecycleBaselineCapture.Write(stagedProject,
                current.Version, fixtureId, current.AppliedSnapshotPath));
        return current;
    }

    private static bool SameControlCaptureEvidence(IReadOnlyList<ControlCaptureEvidence>? left,
        IReadOnlyList<ControlCaptureEvidence>? right) => (left ?? []).SequenceEqual(right ?? []);

    private static AutomationSpec CopyForPlanning(AutomationSpec source, FixtureSpec fixture, string markdownTitle)
    {
        var copiedFixture = new FixtureSpec
        {
            Key = fixture.Key,
            Name = string.IsNullOrWhiteSpace(fixture.Name) ? markdownTitle : fixture.Name,
            Initialization = fixture.Initialization,
            OneTimeSetup = fixture.OneTimeSetup,
            OneTimeTeardown = fixture.OneTimeTeardown,
            Setup = fixture.Setup,
            Teardown = fixture.Teardown,
            Tests = []
        };
        return new AutomationSpec
        {
            SchemaVersion = source.SchemaVersion,
            Name = source.Name,
            Namespace = source.Namespace,
            Version = source.Version,
            Applications = source.Applications,
            DataModels = source.DataModels,
            DataSources = source.DataSources,
            Initialization = source.Initialization,
            Setup = source.Setup,
            Teardown = source.Teardown,
            Fixtures = [copiedFixture],
            ScenarioEdits = source.ScenarioEdits,
            ScenarioChecks = source.ScenarioChecks,
            PreviousScenarioChecks = source.PreviousScenarioChecks,
            AcknowledgeMissingScenarioBaseline = source.AcknowledgeMissingScenarioBaseline
        };
    }

    private static AutomationSpec CopyCaseForPlanning(AutomationSpec source, FixtureSpec fixture, string markdownTitle,
        string? registeredDataSourceId)
    {
        var copiedFixture = new FixtureSpec
        {
            Key = fixture.Key,
            Name = fixture.Name,
            Initialization = fixture.Initialization,
            OneTimeSetup = fixture.OneTimeSetup,
            OneTimeTeardown = fixture.OneTimeTeardown,
            Setup = fixture.Setup,
            Teardown = fixture.Teardown,
            Tests = [new TestSpec
            {
                Key = fixture.Tests[0].Key,
                Name = string.IsNullOrWhiteSpace(fixture.Tests[0].Name) ? markdownTitle : fixture.Tests[0].Name,
                DataSource = registeredDataSourceId ?? fixture.Tests[0].DataSource,
                Initialization = fixture.Tests[0].Initialization,
                Steps = fixture.Tests[0].Steps
            }]
        };
        return new AutomationSpec
        {
            SchemaVersion = source.SchemaVersion,
            Name = source.Name,
            Namespace = source.Namespace,
            Version = source.Version,
            Applications = source.Applications,
            DataModels = source.DataModels,
            DataSources = source.DataSources,
            Initialization = source.Initialization,
            Setup = source.Setup,
            Teardown = source.Teardown,
            Fixtures = [copiedFixture],
            ScenarioEdits = source.ScenarioEdits,
            ScenarioChecks = source.ScenarioChecks,
            PreviousScenarioChecks = source.PreviousScenarioChecks,
            AcknowledgeMissingScenarioBaseline = source.AcknowledgeMissingScenarioBaseline
        };
    }

    private static AutomationSpec NormalizeAttachmentInput(AutomationSpec source, FixtureSpec fixture,
        string markdownTitle, string registeredDataSourceId, string proposedName)
    {
        var normalized = CopyCaseForPlanning(source, fixture, markdownTitle, registeredDataSourceId);
        // Attachment normalization acknowledges that no prior workflow was authored
        // for an unbound manual case. Stage still derives ScenarioBaselineAcknowledged
        // separately, so a usable saved check baseline can make that flag false.
        normalized.AcknowledgeMissingScenarioBaseline = true;
        normalized.Fixtures[0].Tests[0].Name = proposedName;
        return normalized;
    }

    private static string FixtureIdFromNativePath(string path, string version)
    {
        var parts = path.Replace('\\', '/').Split('/');
        if (parts.Length != 4 || parts[0] != version || parts[1] != "TestCases" ||
            !string.Equals(parts[2] + ".fixture", parts[3], StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(parts[2], "D", out _))
            throw new AuthoringException("FIXTURE_PLAN_INVALID", $"Unexpected native fixture path from append planner: '{path}'.");
        return parts[2];
    }
}
