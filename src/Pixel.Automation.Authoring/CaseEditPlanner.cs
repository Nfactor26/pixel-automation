using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring;

public sealed record CaseEditPlan(int SchemaVersion, string ProjectDirectory, string ProjectId, string Version,
    string BaseRevision, string FixtureId, string CaseId, string ChangedStepKey, IReadOnlyList<StepSpec> ProposedSteps,
    IReadOnlyList<string> NativeTargetIds, IReadOnlyList<string> PreservedNativeComponentIds,
    IReadOnlyDictionary<string, string> PreservedNativeComponentContent,
    IReadOnlyList<AppendFileChange> ProposedWrites, IReadOnlyList<DraftCheck> OldChecks,
    IReadOnlyList<DraftCheck> NewChecks, InspectedDataSource SelectedDataSource,
    IReadOnlyList<ResolvedAttachmentControlPin> ResolvedControlPins, string ConflictStatus, string? ConflictDetail,
    string StagedNativeProcessJson, CaseWorkflowBaseline StagedBaseline,
    string ApprovedMarkdownSha256 = "", string ProposedWorkflowSha256 = "",
    IReadOnlyDictionary<string, string>? ProposedWriteContents = null,
    IReadOnlyList<ControlCaptureEvidence>? SelectedControlCaptures = null) : ICaseOperationApproval
{
    public string Operation => "scoped-edit";
}

/// <summary>Creates a read-only, ownership-scoped edit proposal for one existing native case.</summary>
public sealed class CaseEditPlanner
{
    private static readonly HashSet<string> StructuralProperties = new(StringComparer.OrdinalIgnoreCase)
    { "Id", "ProcessOrder", "Components", "Entities", "Slots", "Parent" };

    public CaseEditPlan Plan(string projectDirectory, string version, string fixtureId, string caseId,
        string revisedEnrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context,
        string fileName = "<case-edit>")
    {
        ArgumentNullException.ThrowIfNull(context);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        RequireActiveVersion(root, version);
        var markdownDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revisedEnrichedMarkdown)));
        var workflowDigest = DigestWorkflow(proposedWorkflow);
        var store = new SpecificationStore();
        var documents = store.ReadCase(root, version, fixtureId, caseId);
        if (documents.AppliedSnapshot is null)
            throw new AuthoringException("CASE_EDIT_APPLIED_MISSING", "The applied case Markdown is required for scoped edit planning.");
        var baselineRead = store.ReadCaseWorkflowBaseline(root, version, fixtureId, caseId);
        if (baselineRead.Status != CaseWorkflowBaselineStatus.Available || baselineRead.Baseline is null)
            throw new AuthoringException("CASE_EDIT_BASELINE_MISSING", "A workflow baseline is required to approve a scoped case edit.");
        var baseline = baselineRead.Baseline;

        if (proposedWorkflow?.Fixtures is not { Count: 1 } || proposedWorkflow.Fixtures[0]?.Tests is not { Count: 1 })
            throw new AuthoringException("CASE_EDIT_WORKFLOW_INVALID", "A proposed workflow with one fixture and one case is required.");
        var controlResolution = ControlCaptureBindingResolver.Resolve(root, version, proposedWorkflow, context);
        proposedWorkflow = controlResolution.Specification;
        context = controlResolution.Context;
        var fixtureInput = proposedWorkflow.Fixtures[0];
        var test = fixtureInput.Tests[0];
        var oldDraft = documents.AppliedSnapshot.Draft;
        var revisedDraft = MarkdownDraftReader.ReadEnriched(revisedEnrichedMarkdown, fileName);
        var comparison = MarkdownDraftReader.Compare(documents.AppliedSnapshot.SourceText, revisedEnrichedMarkdown, fileName);
        var (changedKey, rewrittenLine) = IdentifySingleRewrite(comparison);
        ValidateStableSteps(oldDraft, revisedDraft, changedKey, rewrittenLine);

        var inspection = new ProjectInspectionService().Inspect(root, version);
        var fixture = inspection.Fixtures.SingleOrDefault(item => item.Id.Equals(fixtureId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("SPEC_FIXTURE_NOT_FOUND", $"Fixture '{fixtureId}' was not found.");
        var nativeCase = fixture.Cases.SingleOrDefault(item => item.Id.Equals(caseId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("SPEC_CASE_NOT_FOUND", $"Case '{caseId}' was not found under fixture '{fixtureId}'.");
        var markdownSourceId = revisedDraft.DataSource?.NativeId;
        var sourceId = test.DataSource;
        if (string.IsNullOrWhiteSpace(markdownSourceId) || !string.Equals(markdownSourceId, sourceId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(sourceId, nativeCase.DataSourceId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CASE_EDIT_DATA_SOURCE_MISMATCH",
                $"The revised Markdown source '{markdownSourceId}', proposed workflow source '{sourceId}', and live case source '{nativeCase.DataSourceId}' must identify the same registered source.");
        var registeredSource = inspection.DataSources.SingleOrDefault(source => source.Id.Equals(sourceId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("CASE_EDIT_DATA_SOURCE_MISMATCH", $"Data source '{sourceId}' is not registered in the selected project version.");
        var liveTestPath = Path.Combine(root, version, "TestCases", fixtureId, caseId, caseId + ".test");
        var liveTestMetadata = new Pixel.Automation.RunTime.Serialization.JsonSerializer().Deserialize<Pixel.Automation.Core.TestData.TestCase>(liveTestPath);
        if (!string.IsNullOrWhiteSpace(test.Name) && !string.Equals(test.Name, nativeCase.Name, StringComparison.Ordinal) ||
            !string.Equals(test.Initialization, ReadInitialization(root, version, liveTestMetadata.ScriptFile), StringComparison.Ordinal))
            throw new AuthoringException("CASE_EDIT_OUTSIDE_STEP_CHANGE", "The proposed workflow changes case display name or initialization outside the selected step.");

        var ownerSteps = baseline.Steps.Where(step => step.SpecStepKey == changedKey).OrderBy(step => step.ComponentOrder).ToArray();
        if (ownerSteps.Length == 0 || ownerSteps.SelectMany(step => step.OwnedComponents).GroupBy(component => component.NativeComponentId, StringComparer.Ordinal).Any(group => group.Count() != 1))
            throw new AuthoringException("CASE_EDIT_OWNERSHIP_AMBIGUOUS", $"Baseline ownership for step '{changedKey}' is missing or ambiguous; no scoped plan can be approved.");
        var allProposedSteps = Flatten(test.Steps).ToArray();
        var proposedSteps = allProposedSteps.Where(step => StableKey(step) == changedKey).ToArray();
        if (proposedSteps.Length == 0 || proposedSteps.Any(step => step.ScenarioStepKey is not null && step.ScenarioStepKey != changedKey))
            throw new AuthoringException("CASE_EDIT_WORKFLOW_STEP_MISMATCH", $"Proposed workflow must associate its changed action with stable step '{changedKey}'.");
        var expectedActionKeys = ownerSteps.Select(step => ProvenanceSuffix(step.ProvenanceKey, caseId)).Order(StringComparer.Ordinal).ToArray();
        var proposedActionKeys = proposedSteps.Select(step => step.Key).Order(StringComparer.Ordinal).ToArray();
        if (!expectedActionKeys.SequenceEqual(proposedActionKeys, StringComparer.Ordinal))
            throw new AuthoringException("CASE_EDIT_WORKFLOW_STEP_MISMATCH", $"The proposed actions for '{changedKey}' do not match the baseline's stable action ownership.");
        var expectedAllActionKeys = baseline.Steps.Select(step => ProvenanceSuffix(step.ProvenanceKey, caseId)).ToHashSet(StringComparer.Ordinal);
        var proposedAllActionKeys = allProposedSteps.Where(step => !IsSequence(step)).Select(step => step.Key).ToHashSet(StringComparer.Ordinal);
        var addedActionKeys = proposedAllActionKeys.Except(expectedAllActionKeys, StringComparer.Ordinal).ToArray();
        if (addedActionKeys.Length != 0)
            throw new AuthoringException("CASE_EDIT_OUTSIDE_STEP_CHANGE",
                $"The proposed workflow adds action(s) outside the saved mapped case scope: {string.Join(", ", addedActionKeys)}.");

        var markdownBindings = MarkdownBindings(revisedDraft, changedKey);
        var proposedBindings = WorkflowBindings(proposedSteps, context);
        if (!markdownBindings.SetEquals(proposedBindings))
            throw new AuthoringException("CASE_EDIT_CONTROL_BINDING_MISMATCH",
                $"Markdown bindings for '{changedKey}' do not match the proposed workflow by application ID, control ID, and stable step key.");
        ValidateUnchangedContracts(oldDraft, revisedDraft, changedKey);

        var relativeProcess = $"{version}/TestCases/{fixtureId}/{caseId}/{caseId}.proc";
        var processPath = Path.Combine(root, relativeProcess.Replace('/', Path.DirectorySeparatorChar));
        var liveProcessBytes = File.ReadAllBytes(processPath);
        using var liveProcess = JsonDocument.Parse(liveProcessBytes);
        var liveGraph = IndexComponents(liveProcess.RootElement);
        var liveConflicts = CompareOwnedSnapshots(root, version, ownerSteps, baseline.Steps, liveGraph, changedKey);
        var invalidLiveTopology = ownerSteps.SelectMany(step => step.OwnedComponents).Any(saved =>
            !liveGraph.TryGetValue(saved.NativeComponentId, out var current) ||
            !SameSlotIdentity(saved, current, liveGraph));
        if (invalidLiveTopology)
        {
            var oldChecks = oldDraft.Checks?.Where(check => check.StepKey == changedKey).ToArray() ?? [];
            var newChecks = revisedDraft.Checks?.Where(check => check.StepKey == changedKey).ToArray() ?? [];
            return new CaseEditPlan(1, root, inspection.ProjectId, version, inspection.Revision, fixtureId, caseId,
                changedKey, proposedSteps, ownerSteps.SelectMany(step => step.OwnedComponents).Select(component => component.NativeComponentId).Distinct().ToArray(),
                liveGraph.Keys.Except(ownerSteps.SelectMany(step => step.OwnedComponents).Select(component => component.NativeComponentId), StringComparer.Ordinal).ToArray(),
                liveGraph.ToDictionary(pair => pair.Key, pair => pair.Value.Json, StringComparer.Ordinal), [], oldChecks, newChecks,
                registeredSource, ResolveCurrentPins(markdownBindings, revisedDraft, context, inspection), "conflict",
                string.Join(Environment.NewLine, liveConflicts), Encoding.UTF8.GetString(liveProcessBytes), baseline,
                markdownDigest, workflowDigest, new Dictionary<string, string>(StringComparer.Ordinal), controlResolution.Evidence);
        }

        var previousRevision = inspection.Revision;
        var stageParent = Path.GetDirectoryName(root)!;
        var scratch = Path.Combine(stageParent, ".pixel-case-edit-plan-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyProject(root, scratch);
            // The live versions of owned scripts are checked against the baseline above. Remove their
            // scratch copies before export so the compiler can materialize the approved proposal even
            // when a conflicting live edit occupies the same content-addressed filename.
            foreach (var script in ownerSteps.SelectMany(step => step.OwnedComponents).SelectMany(component => component.ReferencedScripts)
                         .Select(script => script.VersionRelativePath).Distinct(StringComparer.Ordinal))
            {
                var ownedScriptPath = Path.GetFullPath(Path.Combine(scratch, version, script.Replace('/', Path.DirectorySeparatorChar)));
                var versionPrefix = Path.GetFullPath(Path.Combine(scratch, version)) + Path.DirectorySeparatorChar;
                if (!ownedScriptPath.StartsWith(versionPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new AuthoringException("CASE_EDIT_SCRIPT_INVALID", $"Baseline script path '{script}' is outside the selected version.");
                if (File.Exists(ownedScriptPath)) File.Delete(ownedScriptPath);
            }
            var sourceIds = new Dictionary<string, string>(StringComparer.Ordinal) { [sourceId] = sourceId };
            new ProjectExporter().BuildUpdateArtifacts(proposedWorkflow, context, scratch, version, fixtureId, caseId, sourceIds);
            var stagedProcessPath = Path.Combine(scratch, relativeProcess.Replace('/', Path.DirectorySeparatorChar));
            using var stagedProcess = JsonDocument.Parse(File.ReadAllBytes(stagedProcessPath));
            var stagedGraph = IndexComponents(stagedProcess.RootElement);
            var outsideScopeChanges = CompareOwnedSnapshots(scratch, version,
                baseline.Steps.Where(step => step.SpecStepKey != changedKey).ToArray(), baseline.Steps, stagedGraph, changedKey,
                ignoreGeneratedPlaceholderIds: true);
            if (outsideScopeChanges.Count != 0)
                throw new AuthoringException("CASE_EDIT_OUTSIDE_STEP_CHANGE",
                    $"The proposed workflow changes native ownership outside selected step '{changedKey}': {string.Join(" ", outsideScopeChanges)}");
            var targetIds = ownerSteps.SelectMany(step => step.OwnedComponents).Select(component => component.NativeComponentId)
                .Distinct(StringComparer.Ordinal).ToArray();
            var mergedRoot = JsonNode.Parse(liveProcessBytes) ?? throw new AuthoringException("CASE_EDIT_STAGE_INVALID", "Could not parse the live native case process.");
            var liveNodes = IndexNodes(mergedRoot);
            var stagedNodes = IndexNodes(JsonNode.Parse(File.ReadAllBytes(stagedProcessPath))!);
            foreach (var id in targetIds)
            {
                if (!liveNodes.TryGetValue(id, out var liveNode) || !stagedNodes.TryGetValue(id, out var stagedNode) ||
                    !liveGraph.TryGetValue(id, out var liveItem) || !stagedGraph.TryGetValue(id, out var stagedItem))
                    throw new AuthoringException("CASE_EDIT_STAGE_OWNERSHIP", $"Staged workflow cannot resolve owned native component '{id}' for '{changedKey}'.");
                if (!SameSlotIdentity(liveItem, stagedItem, liveGraph, stagedGraph) || liveItem.Order != stagedItem.Order)
                    throw new AuthoringException("CASE_EDIT_STAGE_TOPOLOGY", $"The proposed step changes parent, slot, or execution order for native component '{id}'. A structural workflow change is outside a one-step content edit.");
                MergeComponentState(liveNode, stagedNode);
            }
            var mergedJson = mergedRoot.ToJsonString(SpecJson.Options);
            File.WriteAllText(stagedProcessPath, mergedJson);
            NativeProjectVerifier.VerifyVersion(scratch, version, context);

            var stagedInspection = new ProjectInspectionService().Inspect(scratch, version);
            var stagedCase = stagedInspection.Fixtures.Single(item => item.Id.Equals(fixtureId, StringComparison.OrdinalIgnoreCase))
                .Cases.Single(item => item.Id.Equals(caseId, StringComparison.OrdinalIgnoreCase));
            if (!string.Equals(stagedCase.DataSourceId, sourceId, StringComparison.OrdinalIgnoreCase))
                throw new AuthoringException("CASE_EDIT_DATA_SOURCE_MISMATCH", "Staged native case data source differs from the selected registered source.");
            var selectedControls = WorkflowBindings(proposedSteps, context).Select(use => (use.ApplicationId, use.ControlId)).ToHashSet();
            var stagedPinsById = stagedInspection.ControlPins.ToDictionary(pin => (pin.ApplicationId.ToUpperInvariant(), pin.ControlId.ToUpperInvariant()), pin => pin.Version);
            foreach (var livePin in inspection.ControlPins.Where(pin => !selectedControls.Contains((pin.ApplicationId.ToUpperInvariant(), pin.ControlId.ToUpperInvariant()))))
                if (!stagedPinsById.TryGetValue((livePin.ApplicationId.ToUpperInvariant(), livePin.ControlId.ToUpperInvariant()), out var stagedVersion) || stagedVersion != livePin.Version)
                    throw new AuthoringException("CASE_EDIT_OUTSIDE_STEP_CHANGE", $"Staging changes the central pin for out-of-scope control '{livePin.ControlId}'.");
            var stagedOrigins = ProvenanceMetadata.Read(scratch, version, stagedGraph.Keys.ToHashSet(StringComparer.Ordinal));
            VerifyStagedControlBindings(proposedSteps, stagedOrigins, stagedGraph, context, caseId);
            var pins = ResolvePins(markdownBindings, revisedDraft, context, inspection, stagedInspection);

            var durableRoot = $"{version}/Specifications/Fixtures/{fixtureId}/Cases/{caseId}";
            var editablePath = Path.Combine(scratch, (durableRoot + "/editable.md").Replace('/', Path.DirectorySeparatorChar));
            var appliedPath = Path.Combine(scratch, (durableRoot + "/applied.md").Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(editablePath)!);
            File.WriteAllText(editablePath, revisedEnrichedMarkdown);
            File.WriteAllText(appliedPath, revisedEnrichedMarkdown);
            CaseWorkflowBaselineCapture.Write(scratch, version, fixtureId, caseId, durableRoot + "/applied.md");
            var capturedBaselinePath = Path.Combine(scratch, (durableRoot + "/workflow-baseline.json").Replace('/', Path.DirectorySeparatorChar));
            var capturedBaseline = SpecJson.Read<CaseWorkflowBaseline>(capturedBaselinePath);
            var advancedBaseline = capturedBaseline with
            {
                Steps = [.. baseline.Steps.Where(step => step.SpecStepKey != changedKey),
                    .. capturedBaseline.Steps.Where(step => step.SpecStepKey == changedKey)]
            };
            SpecJson.Write(capturedBaselinePath, advancedBaseline);
            var stagedBaselineReadback = new SpecificationStore().ReadCaseWorkflowBaseline(scratch, version, fixtureId, caseId);
            if (stagedBaselineReadback.Status != CaseWorkflowBaselineStatus.Available || stagedBaselineReadback.Baseline is null)
                throw new AuthoringException("CASE_EDIT_STAGE_BASELINE_INVALID", "The staged scoped workflow did not produce a readable ownership baseline.");
            var stagedBaseline = stagedBaselineReadback.Baseline;

            if (!string.Equals(ProjectAppendService.CalculateRevision(root, version), previousRevision, StringComparison.Ordinal))
                throw new AuthoringException("STALE_REVISION", "The live project changed while the scoped edit was being staged. Create a new plan.");
            var editableRelative = durableRoot + "/editable.md";
            var appliedRelative = durableRoot + "/applied.md";
            var baselineRelative = durableRoot + "/workflow-baseline.json";
            var allowedWrites = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                relativeProcess, $"{version}/TestCases/{fixtureId}/{caseId}/{caseId}.test", $"{version}/References.ref",
                $"{version}/Temp/provenance.json", editableRelative, appliedRelative, baselineRelative
            };
            foreach (var script in stagedBaseline.Steps.Where(step => step.SpecStepKey == changedKey)
                         .SelectMany(step => step.OwnedComponents).SelectMany(component => component.ReferencedScripts))
                allowedWrites.Add($"{version}/{script.VersionRelativePath}");
            var actualChanges = ChangedFiles(root, scratch);
            var outOfScopeWrites = actualChanges.Where(change => !allowedWrites.Contains(change.Path)).ToArray();
            if (outOfScopeWrites.Length != 0)
                throw new AuthoringException("CASE_EDIT_WRITE_SCOPE", $"Scratch staging emitted files outside the merged step and its dependencies: {string.Join(", ", outOfScopeWrites.Select(change => change.Path))}.");
            var writeContents = actualChanges.ToDictionary(change => change.Path,
                change => Convert.ToBase64String(File.ReadAllBytes(Path.Combine(scratch, change.Path.Replace('/', Path.DirectorySeparatorChar)))),
                StringComparer.Ordinal);
            var writes = actualChanges;
            return new CaseEditPlan(1, root, inspection.ProjectId, version, previousRevision, fixtureId, caseId,
                changedKey, proposedSteps, targetIds.Order(StringComparer.Ordinal).ToArray(),
                liveGraph.Keys.Where(id => !targetIds.Contains(id, StringComparer.Ordinal)).Order(StringComparer.Ordinal).ToArray(),
                liveGraph.Where(pair => !targetIds.Contains(pair.Key, StringComparer.Ordinal))
                    .ToDictionary(pair => pair.Key, pair => pair.Value.Json, StringComparer.Ordinal),
                writes, oldDraft.Checks?.Where(check => check.StepKey == changedKey).ToArray() ?? [],
                revisedDraft.Checks?.Where(check => check.StepKey == changedKey).ToArray() ?? [], registeredSource, pins,
                liveConflicts.Count == 0 ? "clear" : "conflict", liveConflicts.Count == 0 ? null : string.Join(Environment.NewLine, liveConflicts), mergedJson, stagedBaseline,
                markdownDigest, workflowDigest, writeContents, controlResolution.Evidence);
        }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
    }

    public CaseEditPlan Apply(string projectDirectory, string version, string fixtureId, string caseId,
        string revisedEnrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context, CaseEditPlan approved,
        string fileName = "<case-edit>") =>
        ApplyCore(projectDirectory, version, fixtureId, caseId, revisedEnrichedMarkdown, proposedWorkflow, context, approved, fileName, null);

    internal CaseEditPlan ApplyWithPublicationHook(string projectDirectory, string version, string fixtureId, string caseId,
        string revisedEnrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context, CaseEditPlan approved,
        Action<int> afterPublish, string fileName = "<case-edit>") =>
        ApplyCore(projectDirectory, version, fixtureId, caseId, revisedEnrichedMarkdown, proposedWorkflow, context, approved, fileName, afterPublish);

    private CaseEditPlan ApplyCore(string projectDirectory, string version, string fixtureId, string caseId,
        string revisedEnrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context, CaseEditPlan approved,
        string fileName, Action<int>? afterPublish)
    {
        if (approved is null) throw new AuthoringException("CASE_EDIT_PLAN_REQUIRED", "An approved scoped case edit plan is required.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        if (approved.ConflictStatus != "clear")
            throw new AuthoringException("CASE_EDIT_CONFLICT", approved.ConflictDetail ?? "Resolve the scoped edit conflict before applying.");
        if (approved.SchemaVersion != 1 || !string.Equals(approved.ProjectDirectory, root, StringComparison.OrdinalIgnoreCase) ||
            approved.Version != version || approved.FixtureId != fixtureId || approved.CaseId != caseId)
            throw new AuthoringException("CASE_EDIT_PLAN_MISMATCH", "The approved plan does not match the project version and native case target.");
        if (approved.ApprovedMarkdownSha256 != Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revisedEnrichedMarkdown))) ||
            approved.ProposedWorkflowSha256 != DigestWorkflow(proposedWorkflow))
            throw new AuthoringException("CASE_EDIT_PLAN_MISMATCH", "The approved Markdown or proposed workflow has changed since planning.");

        var transaction = new ProjectWriteTransaction(root);
        using var locked = transaction.Lock();
        transaction.RequireClean();
        RequireActiveVersion(root, version);
        var revision = ProjectAppendService.CalculateRevision(root, version);
        if (!string.Equals(revision, approved.BaseRevision, StringComparison.Ordinal))
            throw new AuthoringException("STALE_REVISION", "The project changed after the scoped edit was approved. Create a new plan.");

        // Rebuild the complete B1 proposal under the lock. This revalidates the baseline,
        // live ownership, registered source, staged bindings and pins, and exact write set.
        var actual = Plan(root, version, fixtureId, caseId, revisedEnrichedMarkdown, proposedWorkflow, context, fileName);
        ControlCaptureBindingResolver.RequireSameApprovalEvidence(approved.SelectedControlCaptures,
            actual.SelectedControlCaptures, "scoped case edit");
        if (actual.ConflictStatus != "clear")
            throw new AuthoringException("CASE_EDIT_CONFLICT", actual.ConflictDetail ?? "The approved step now overlaps a live edit.");
        ValidateApproval(approved, actual);

        var parent = Path.GetDirectoryName(root) ?? throw new AuthoringException("PROJECT_INVALID", "The project directory must have a parent for transactional staging.");
        var stage = Path.Combine(parent, ".pixel-case-edit-apply-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var writes = new List<ProjectWriteTransaction.Entry>();
            foreach (var change in actual.ProposedWrites.OrderBy(change =>
                         change.Path.EndsWith("/workflow-baseline.json", StringComparison.Ordinal) ? 4 :
                         change.Path.EndsWith("/editable.md", StringComparison.Ordinal) ? 5 :
                         change.Path.EndsWith("/applied.md", StringComparison.Ordinal) ? 6 : 1)
                     .ThenBy(change => change.Path, StringComparer.Ordinal))
            {
                if (change.Operation is not ("add" or "update") || actual.ProposedWriteContents is null ||
                    !actual.ProposedWriteContents.TryGetValue(change.Path, out var encoded))
                    throw new AuthoringException("CASE_EDIT_WRITE_SCOPE", $"Approved write '{change.Path}' has no staged content or has an unsupported operation.");
                var bytes = Convert.FromBase64String(encoded);
                var stagedPath = Path.Combine(stage, change.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                File.WriteAllBytes(stagedPath, bytes);
                var destination = Path.Combine(root, change.Path.Replace('/', Path.DirectorySeparatorChar));
                var before = ProjectWriteTransaction.HashIfPresent(destination);
                var after = Convert.ToHexString(SHA256.HashData(bytes));
                writes.Add(new(change.Path, before, after));
            }
            if (!string.Equals(ProjectAppendService.CalculateRevision(root, version), approved.BaseRevision, StringComparison.Ordinal))
                throw new AuthoringException("STALE_REVISION", "The project changed while the scoped edit was being staged. Create a new plan.");
            ControlCaptureBindingResolver.RecheckApprovedEvidence(root, version, proposedWorkflow, context,
                approved.SelectedControlCaptures, "scoped case edit");
            transaction.Publish(stage, version, writes, afterPublish);
            return actual;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
    }

    private static void ValidateApproval(CaseEditPlan approved, CaseEditPlan actual)
    {
        static string Json<T>(T value) => JsonSerializer.Serialize(value, SpecJson.Options);
        static bool SameDictionary(IReadOnlyDictionary<string, string>? left, IReadOnlyDictionary<string, string>? right) =>
            left is not null && right is not null && left.Count == right.Count &&
            left.OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(right.OrderBy(pair => pair.Key, StringComparer.Ordinal));

        if (approved.SchemaVersion != actual.SchemaVersion || approved.ProjectId != actual.ProjectId ||
            approved.BaseRevision != actual.BaseRevision || approved.ChangedStepKey != actual.ChangedStepKey ||
            approved.ApprovedMarkdownSha256 != actual.ApprovedMarkdownSha256 || approved.ProposedWorkflowSha256 != actual.ProposedWorkflowSha256 ||
            !approved.NativeTargetIds.SequenceEqual(actual.NativeTargetIds, StringComparer.Ordinal) ||
            !approved.PreservedNativeComponentIds.SequenceEqual(actual.PreservedNativeComponentIds, StringComparer.Ordinal) ||
            !SameDictionary(approved.PreservedNativeComponentContent, actual.PreservedNativeComponentContent) ||
            !approved.ProposedWrites.SequenceEqual(actual.ProposedWrites) ||
            !SameDictionary(approved.ProposedWriteContents, actual.ProposedWriteContents) ||
            Json(approved.ProposedSteps) != Json(actual.ProposedSteps) ||
            Json(approved.OldChecks) != Json(actual.OldChecks) || Json(approved.NewChecks) != Json(actual.NewChecks) ||
            Json(approved.SelectedDataSource) != Json(actual.SelectedDataSource) ||
            Json(approved.ResolvedControlPins) != Json(actual.ResolvedControlPins) ||
            !ControlCaptureBindingResolver.SameEvidence(approved.SelectedControlCaptures, actual.SelectedControlCaptures) ||
            approved.StagedNativeProcessJson != actual.StagedNativeProcessJson ||
            Json(approved.StagedBaseline) != Json(actual.StagedBaseline))
            throw new AuthoringException("CASE_EDIT_PLAN_MISMATCH", "The approved scoped edit, bindings, baseline, or exact staged writes differ from the current proposal.");
    }

    internal static string DigestWorkflow(AutomationSpec workflow) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(workflow, SpecJson.Options)));

    internal static void RequireActiveVersion(string projectDirectory, string version)
    {
        if (!Version.TryParse(version, out var parsedVersion) || parsedVersion.ToString() != version)
            throw new AuthoringException("VERSION_INVALID", "Specify the native project version exactly as shown in the project.");
        var projectFile = Directory.GetFiles(projectDirectory, "*.atm", SearchOption.TopDirectoryOnly);
        if (projectFile.Length != 1)
            throw new AuthoringException("PROJECT_INVALID", $"Expected one native .atm file in '{projectDirectory}'.");
        var metadata = new NativeSerializer().Deserialize<Pixel.Automation.Core.Models.AutomationProject>(projectFile[0]);
        var versionInfo = metadata.AvailableVersions.SingleOrDefault(item => item.Version == parsedVersion);
        if (versionInfo is null || !Directory.Exists(Path.Combine(projectDirectory, version)))
            throw new AuthoringException("VERSION_NOT_FOUND", $"Project '{metadata.ProjectId}' has no local version '{version}'.");
        if (!versionInfo.IsActive)
            throw new AuthoringException("VERSION_READ_ONLY", $"Project version '{version}' is published and cannot be edited.");
    }

    private static (string Key, DraftStep Step) IdentifySingleRewrite(MarkdownDraftComparison comparison)
    {
        var changes = comparison.Changes.Where(item => item.Kind == DraftRevisionChangeKind.UncertainRewrite).ToArray();
        var previousItems = changes.Where(item => item.Previous?.Key is not null).ToArray();
        var currentItems = changes.Where(item => item.Current is not null && item.Current.Key is null).ToArray();
        if (changes.Length != 2 || previousItems.Length != 1 || currentItems.Length != 1 ||
            previousItems[0].Previous?.Key is not { } key || currentItems[0].Current is null ||
            comparison.Changes.Count != 2 || comparison.Clarifications.Count != 1)
            throw new AuthoringException("CASE_EDIT_STEP_MATCH_AMBIGUOUS", "M1 step matching must identify exactly one rewritten step and no additions, removals, or ambiguous associations.");
        return (key, currentItems[0].Current!.Step);
    }

    private static void ValidateStableSteps(MarkdownDraft oldDraft, MarkdownDraft revisedDraft, string changedKey, DraftStep rewritten)
    {
        var old = MappedSteps(oldDraft); var revised = MappedSteps(revisedDraft);
        if (old.Count != revised.Count || old.Where((item, index) => item.Key != revised[index].Key ||
                (item.Key != changedKey && item.Step.Text != revised[index].Step.Text) ||
                (item.Key == changedKey && (rewritten.Text != revised[index].Step.Text || revised[index].Step.Text == item.Step.Text))).Any())
            throw new AuthoringException("CASE_EDIT_STEP_ORDER_OR_SCOPE_MISMATCH",
                "The revised Markdown must keep every stable step key and its order, rewrite exactly the selected line, and leave all other step text unchanged. " +
                $"Applied={string.Join(" | ", old.Select(item => $"{item.Key}:{item.Step.Text}"))}; revised={string.Join(" | ", revised.Select(item => $"{item.Key}:{item.Step.Text}"))}; selected={changedKey}:{rewritten.Text}");
        if (old.Count(item => item.Key == changedKey) != 1)
            throw new AuthoringException("CASE_EDIT_STEP_MATCH_AMBIGUOUS", $"Stable step key '{changedKey}' must identify exactly one applied Markdown line.");
    }

    private static List<(string Key, DraftStep Step)> MappedSteps(MarkdownDraft draft)
    {
        var result = new List<(string, DraftStep)>();
        foreach (var step in draft.Steps)
        {
            var scope = step.LifecycleScope?.ToString() ?? "case";
            var fingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope + "\n" + step.Text)));
            var key = draft.Associations?.SingleOrDefault(item => item.Fingerprint == fingerprint)?.Key;
            if (key is null) throw new AuthoringException("CASE_EDIT_STEP_KEY_REQUIRED", $"Revised step at line {step.SourceLine} must retain its reviewed stable key.");
            result.Add((key, step));
        }
        return result;
    }

    private static void ValidateUnchangedContracts(MarkdownDraft oldDraft, MarkdownDraft revised, string changedKey)
    {
        var oldChecks = (oldDraft.Checks ?? []).Where(check => check.StepKey != changedKey).ToArray();
        var newChecks = (revised.Checks ?? []).Where(check => check.StepKey != changedKey).ToArray();
        if (!SameChecks(oldChecks, newChecks))
            throw new AuthoringException("CASE_EDIT_OUTSIDE_STEP_CHANGE", "Scenario checks outside the selected step must remain unchanged.");
        var oldBindings = BindingDetails(oldDraft).Where(binding => binding.StepKey != changedKey)
            .OrderBy(binding => binding.StepKey, StringComparer.Ordinal).ThenBy(binding => binding.ApplicationId, StringComparer.Ordinal)
            .ThenBy(binding => binding.ControlId, StringComparer.Ordinal).ThenBy(binding => binding.LogicalKey, StringComparer.Ordinal)
            .ThenBy(binding => binding.Label, StringComparer.Ordinal).ToArray();
        var newBindings = BindingDetails(revised).Where(binding => binding.StepKey != changedKey)
            .OrderBy(binding => binding.StepKey, StringComparer.Ordinal).ThenBy(binding => binding.ApplicationId, StringComparer.Ordinal)
            .ThenBy(binding => binding.ControlId, StringComparer.Ordinal).ThenBy(binding => binding.LogicalKey, StringComparer.Ordinal)
            .ThenBy(binding => binding.Label, StringComparer.Ordinal).ToArray();
        if (!oldBindings.SequenceEqual(newBindings))
            throw new AuthoringException("CASE_EDIT_OUTSIDE_STEP_CHANGE", "Control bindings outside the selected step must remain unchanged.");
    }

    private static bool SameChecks(IReadOnlyList<DraftCheck> left, IReadOnlyList<DraftCheck> right) =>
        left.Count == right.Count && left.Zip(right).All(pair =>
            pair.First.Key == pair.Second.Key && pair.First.StepKey == pair.Second.StepKey &&
            pair.First.Observable == pair.Second.Observable && pair.First.Comparison == pair.Second.Comparison &&
            pair.First.ExpectedKind == pair.Second.ExpectedKind && pair.First.RowField == pair.Second.RowField &&
            JsonValuesEqual(pair.First.Literal, pair.Second.Literal));

    private static bool JsonValuesEqual(JsonElement? left, JsonElement? right) =>
        left is null ? right is null : right is not null && JsonElement.DeepEquals(left.Value, right.Value);

    private static HashSet<(string StepKey, string ApplicationId, string ControlId)> MarkdownBindings(MarkdownDraft draft, string stepKey) =>
        BindingTuples(draft).Where(binding => binding.StepKey == stepKey).ToHashSet();

    private static IEnumerable<(string StepKey, string ApplicationId, string ControlId)> BindingTuples(MarkdownDraft draft) =>
        (draft.Applications ?? []).SelectMany(app => app.Controls.SelectMany(binding => binding.UsedByStepKeys.Select(stepKey =>
            (stepKey, app.NativeApplicationId.ToUpperInvariant(), binding.NativeControlId.ToUpperInvariant()))));

    private static IEnumerable<(string StepKey, string ApplicationId, string ControlId, string LogicalKey, string Label)> BindingDetails(MarkdownDraft draft) =>
        (draft.Applications ?? []).SelectMany(app => app.Controls.SelectMany(binding => binding.UsedByStepKeys.Select(stepKey =>
            (stepKey, app.NativeApplicationId.ToUpperInvariant(), binding.NativeControlId.ToUpperInvariant(), binding.LogicalKey, binding.Label))));

    private static HashSet<(string StepKey, string ApplicationId, string ControlId)> WorkflowBindings(IEnumerable<StepSpec> steps, AuthoringContext context)
    {
        var uses = new HashSet<(string, string, string)>();
        foreach (var step in steps)
        {
            var key = StableKey(step);
            if (step.Control is not null) Add(step.Control);
            foreach (var path in step.ControlPath) Add(path.Resource);
            void Add(string alias)
            {
                var control = context.Control(alias);
                uses.Add((key, control.ApplicationId.ToUpperInvariant(), control.Id.ToUpperInvariant()));
            }
        }
        return uses;
    }

    private static IReadOnlyList<ResolvedAttachmentControlPin> ResolvePins(HashSet<(string StepKey, string ApplicationId, string ControlId)> uses,
        MarkdownDraft draft, AuthoringContext context, ProjectInspection live, ProjectInspection staged)
    {
        var result = new List<ResolvedAttachmentControlPin>();
        foreach (var use in uses.OrderBy(item => item.ApplicationId, StringComparer.Ordinal).ThenBy(item => item.ControlId, StringComparer.Ordinal))
        {
            var stagedPin = staged.ControlPins.SingleOrDefault(pin => pin.ApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                pin.ControlId.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(stagedPin?.Version))
                throw new AuthoringException("CASE_EDIT_CONTROL_PIN_MISMATCH", $"Staged workflow has no central version pin for control '{use.ControlId}' in application '{use.ApplicationId}'.");
            var livePin = live.ControlPins.SingleOrDefault(pin => pin.ApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                pin.ControlId.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase));
            var resource = context.Controls.SingleOrDefault(control => control.Id.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase) &&
                control.ApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                control.Version.Equals(stagedPin.Version, StringComparison.OrdinalIgnoreCase));
            if (resource is null)
                throw new AuthoringException("CASE_EDIT_CONTROL_PIN_MISMATCH", $"Staged control pin '{stagedPin.Version}' is not present in the catalog for application '{use.ApplicationId}', control '{use.ControlId}'.");
            if (!string.Equals(stagedPin.Version, resource.Version.ToString(), StringComparison.Ordinal))
                throw new AuthoringException("CASE_EDIT_CONTROL_PIN_MISMATCH", $"Reviewed pin '{stagedPin.Version}' differs from staged workflow control version '{resource.Version}'.");
            foreach (var binding in (draft.Applications ?? []).SelectMany(app => app.Controls.Where(item =>
                         app.NativeApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                         item.NativeControlId.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase) && item.UsedByStepKeys.Contains(use.StepKey, StringComparer.Ordinal))))
                result.Add(new(binding.LogicalKey, binding.Label, stagedPin.ApplicationId, stagedPin.ControlId,
                    livePin?.Version, stagedPin.Version!, livePin is null ? "add" : "existing"));
        }
        return result;
    }

    private static IReadOnlyList<ResolvedAttachmentControlPin> ResolveCurrentPins(
        HashSet<(string StepKey, string ApplicationId, string ControlId)> uses, MarkdownDraft draft,
        AuthoringContext context, ProjectInspection inspection)
    {
        var result = new List<ResolvedAttachmentControlPin>();
        foreach (var use in uses)
        {
            var pin = inspection.ControlPins.SingleOrDefault(item => item.ApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                item.ControlId.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase));
            var resource = pin?.Version == null
                ? context.Controls.Where(item => item.ApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                    item.Id.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase)).OrderByDescending(item => ParseNativeVersion(item.Version)).FirstOrDefault()
                : context.Controls.SingleOrDefault(item => item.ApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                    item.Id.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase) && item.Version.Equals(pin.Version, StringComparison.OrdinalIgnoreCase));
            var version = pin?.Version ?? resource?.Version.ToString() ?? "";
            foreach (var binding in (draft.Applications ?? []).SelectMany(app => app.Controls.Where(item =>
                         app.NativeApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                         item.NativeControlId.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase) && item.UsedByStepKeys.Contains(use.StepKey, StringComparer.Ordinal))))
                result.Add(new(binding.LogicalKey, binding.Label, use.ApplicationId, use.ControlId, pin?.Version, version, pin is null ? "add" : "existing"));
        }
        return result;
    }

    private static List<string> CompareOwnedSnapshots(string project, string version,
        IReadOnlyList<CaseWorkflowBaselineStep> targetSteps, IReadOnlyList<CaseWorkflowBaselineStep> allSteps,
        IReadOnlyDictionary<string, ComponentInfo> live, string key, bool ignoreGeneratedPlaceholderIds = false)
    {
        var conflicts = new List<string>();
        var targetIds = targetSteps.SelectMany(step => step.OwnedComponents).Select(component => component.NativeComponentId).ToHashSet(StringComparer.Ordinal);
        foreach (var savedStep in targetSteps)
        foreach (var saved in savedStep.OwnedComponents)
        {
            if (!live.TryGetValue(saved.NativeComponentId, out var current))
            { conflicts.Add($"Step '{savedStep.SpecStepKey}' component '{saved.NativeComponentId}' is missing; Baseline: {saved.NativeContentJson}; Live: <missing>."); continue; }
            var separatelyMapped = allSteps.Where(step => step.SpecStepKey != savedStep.SpecStepKey).SelectMany(step => step.OwnedComponents)
                .Where(child => IsDescendant(child.NativeComponentId, saved.NativeComponentId, live))
                .Select(child => child.NativeComponentId).ToHashSet(StringComparer.Ordinal);
            var projected = StripOwnedDescendants(current.Json, separatelyMapped);
            if (!EquivalentJson(NormalizePlaceholderIds(projected), NormalizePlaceholderIds(saved.NativeContentJson)))
                conflicts.Add($"Step '{savedStep.SpecStepKey}' component '{saved.NativeComponentId}' content differs; Baseline: {saved.NativeContentJson}; Live: {projected}.");
            var refs = ReadScriptEvidence(projected, project, version);
            if (!ScriptEvidenceEqual(saved.ReferencedScripts, refs))
                conflicts.Add($"Step '{savedStep.SpecStepKey}' component '{saved.NativeComponentId}' scripts differ; Baseline: {JsonSerializer.Serialize(saved.ReferencedScripts)}; Live: {JsonSerializer.Serialize(refs)}.");
            var parentIsTransientSlot = current.ParentId is { } parentId && live.TryGetValue(parentId, out var parent) && parent.Type.Contains("PlaceHolderEntity", StringComparison.Ordinal);
            if ((current.ParentId != saved.ParentComponentId && !(ignoreGeneratedPlaceholderIds && parentIsTransientSlot)) ||
                current.Slot != saved.ParentSlotName || current.Order != saved.ProcessOrder)
                conflicts.Add($"Step '{savedStep.SpecStepKey}' component '{saved.NativeComponentId}' parent/slot/order differs; Baseline: {saved.ParentComponentId}/{saved.ParentSlotName}/{saved.ProcessOrder}; Live: {current.ParentId}/{current.Slot}/{current.Order}.");
        }
        return conflicts;
    }

    private static bool IsDescendant(string id, string ancestor, IReadOnlyDictionary<string, ComponentInfo> graph)
    { var current = graph.GetValueOrDefault(id); while (current?.ParentId is { } parent) { if (parent == ancestor) return true; current = graph.GetValueOrDefault(parent); } return false; }

    private static bool SameSlotIdentity(CaseWorkflowBaselineComponent saved, ComponentInfo current,
        IReadOnlyDictionary<string, ComponentInfo> graph)
    {
        var expected = SlotIdentity(saved.ParentComponentId, saved.ParentSlotName, graph);
        var actual = SlotIdentity(current.ParentId, current.Slot, graph);
        return expected == actual;
    }

    private static bool SameSlotIdentity(ComponentInfo live, ComponentInfo staged,
        IReadOnlyDictionary<string, ComponentInfo> liveGraph, IReadOnlyDictionary<string, ComponentInfo> stagedGraph) =>
        SlotIdentity(live.ParentId, live.Slot, liveGraph) == SlotIdentity(staged.ParentId, staged.Slot, stagedGraph);

    private static (string? OwnerId, string? Slot) SlotIdentity(string? parentId, string? slot,
        IReadOnlyDictionary<string, ComponentInfo> graph)
    {
        if (parentId is not null && graph.TryGetValue(parentId, out var parent) && parent.Type.Contains("PlaceHolderEntity", StringComparison.Ordinal))
            return (parent.ParentId, parent.Name);
        return (parentId, slot);
    }

    private static bool ScriptEvidenceEqual(IReadOnlyList<CaseWorkflowBaselineScript> saved, IReadOnlyList<CaseWorkflowBaselineScript> current) =>
        saved.OrderBy(item => item.Reference, StringComparer.Ordinal).SequenceEqual(current.OrderBy(item => item.Reference, StringComparer.Ordinal));

    private static List<CaseWorkflowBaselineScript> ReadScriptEvidence(string componentJson, string project, string version)
    {
        using var document = JsonDocument.Parse(componentJson); var scripts = new List<CaseWorkflowBaselineScript>(); Visit(document.RootElement, ""); return scripts;
        void Visit(JsonElement node, string prefix)
        {
            if (node.ValueKind == JsonValueKind.Object)
                foreach (var property in node.EnumerateObject())
                {
                    var reference = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
                    if (property.Name.Equals("ScriptFile", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                    {
                        var relative = property.Value.GetString()!.Replace('\\', '/');
                        var path = Path.GetFullPath(Path.Combine(project, version, relative.Replace('/', Path.DirectorySeparatorChar)));
                        var versionRoot = Path.GetFullPath(Path.Combine(project, version)) + Path.DirectorySeparatorChar;
                        if (!path.StartsWith(versionRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                            throw new AuthoringException("CASE_EDIT_SCRIPT_INVALID", $"Referenced live script '{relative}' is missing or outside the selected version.");
                        scripts.Add(new CaseWorkflowBaselineScript { Reference = reference, VersionRelativePath = relative,
                            Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) });
                    }
                    if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Visit(property.Value, reference);
                }
            else if (node.ValueKind == JsonValueKind.Array) { var index = 0; foreach (var item in node.EnumerateArray()) Visit(item, $"{prefix}[{index++}]"); }
        }
    }

    private static string StripOwnedDescendants(string json, IReadOnlySet<string> childIds)
    {
        var root = JsonNode.Parse(json)!;
        JsonNode? Strip(JsonNode? node, bool isRoot)
        {
            if (node is JsonObject obj)
            {
                if (!isRoot && obj["Id"] is JsonValue idNode && idNode.TryGetValue<string>(out var id) && childIds.Contains(id)) return null;
                foreach (var name in obj.Select(pair => pair.Key).ToArray())
                    if (Strip(obj[name], false) is null && obj[name] is not null) obj[name] = null;
            }
            else if (node is JsonArray array) for (var i = 0; i < array.Count; i++) if (Strip(array[i], false) is null && array[i] is not null) array[i] = null;
            return node;
        }
        return Strip(root, true)!.ToJsonString(SpecJson.Options);
    }

    private static void MergeComponentState(JsonNode live, JsonNode staged)
    {
        if (live is not JsonObject liveObject || staged is not JsonObject stagedObject)
            throw new AuthoringException("CASE_EDIT_STAGE_INVALID", "Native component state must be a JSON object.");
        foreach (var pair in stagedObject)
        {
            if (StructuralProperties.Contains(pair.Key)) continue;
            liveObject[pair.Key] = pair.Value?.DeepClone();
        }
    }

    private static bool EquivalentJson(string left, string right)
    { using var a = JsonDocument.Parse(left); using var b = JsonDocument.Parse(right); return JsonElement.DeepEquals(a.RootElement, b.RootElement); }

    private static string NormalizePlaceholderIds(string json)
    {
        var root = JsonNode.Parse(json)!;
        void Visit(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                var type = obj["$type"]?.GetValue<string>() ?? "";
                if (type.Contains("PlaceHolderEntity", StringComparison.Ordinal))
                    obj["Id"] = $"slot:{obj["Name"]?.GetValue<string>()}:{obj["ProcessOrder"]?.GetValue<int>()}";
                foreach (var value in obj.Select(pair => pair.Value)) Visit(value);
            }
            else if (node is JsonArray array) foreach (var value in array) Visit(value);
        }
        Visit(root); return root.ToJsonString(SpecJson.Options);
    }

    private static Dictionary<string, ComponentInfo> IndexComponents(JsonElement root)
    {
        var result = new Dictionary<string, ComponentInfo>(StringComparer.Ordinal); var hierarchy = 0;
        Visit(root, null, null, 0); return result;
        void Visit(JsonElement node, string? parentId, string? slot, int order)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                var id = node.TryGetProperty("Id", out var idElement) && idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : null;
                var processOrder = node.TryGetProperty("ProcessOrder", out var orderElement) && orderElement.TryGetInt32(out var value) ? value : order;
                var childSlot = TypeOf(node).Contains("PlaceHolderEntity", StringComparison.Ordinal) && node.TryGetProperty("Name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : slot;
                if (id is not null)
                {
                    var componentName = node.TryGetProperty("Name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String ? nameElement.GetString() : null;
                    result[id] = new(id, node.GetRawText(), parentId, slot, processOrder, hierarchy++, TypeOf(node), componentName);
                    parentId = id;
                }
                foreach (var property in node.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Array) { var i = 0; foreach (var item in property.Value.EnumerateArray()) Visit(item, id ?? parentId, childSlot is not null && property.Name == "Components" ? childSlot : property.Name, i++); }
                    else if (property.Value.ValueKind == JsonValueKind.Object) Visit(property.Value, id ?? parentId, childSlot is not null && property.Name == "Components" ? childSlot : property.Name, 0);
                }
            }
        }
    }

    private static Dictionary<string, JsonNode> IndexNodes(JsonNode root)
    {
        var result = new Dictionary<string, JsonNode>(StringComparer.Ordinal); Visit(root); return result;
        void Visit(JsonNode? node)
        {
            if (node is JsonObject obj)
            { if (obj["Id"] is JsonValue id && id.TryGetValue<string>(out var value)) result[value] = obj; foreach (var child in obj.Select(pair => pair.Value)) Visit(child); }
            else if (node is JsonArray array) foreach (var child in array) Visit(child);
        }
    }

    private static IEnumerable<StepSpec> Flatten(IEnumerable<StepSpec> steps)
    { foreach (var step in steps) { yield return step; foreach (var child in Flatten(step.Slots.Values.SelectMany(items => items))) yield return child; } }
    private static bool IsSequence(StepSpec step) => string.Equals(step.Component, typeof(Pixel.Automation.Core.Components.Sequences.SequenceEntity).FullName, StringComparison.Ordinal);
    private static string StableKey(StepSpec step) => string.IsNullOrWhiteSpace(step.ScenarioStepKey) ? step.Key : step.ScenarioStepKey;
    private static Version ParseNativeVersion(string value) => Version.TryParse(value, out var parsed) ? parsed : new Version(0, 0);
    private static string ProvenanceSuffix(string key, string caseId) => key.StartsWith(caseId + "/", StringComparison.Ordinal) ? key[(caseId.Length + 1)..] : key;
    private static string TypeOf(JsonElement node) => new[] { "$type", "Type", "ComponentType", "TypeName" }.Select(name => node.TryGetProperty(name, out var value) ? value.GetString() : null).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";

    private static string ReadInitialization(string project, string version, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(project, version, relative.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = Path.GetFullPath(Path.Combine(project, version)) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new AuthoringException("CASE_EDIT_INITIALIZATION_INVALID", "The live case initialization script is missing or outside the selected version.");
        return File.ReadAllText(path);
    }

    private static void VerifyStagedControlBindings(IReadOnlyList<StepSpec> steps,
        IReadOnlyDictionary<string, StepOrigin> origins, IReadOnlyDictionary<string, ComponentInfo> graph,
        AuthoringContext context, string caseId)
    {
        foreach (var step in steps)
        {
            var expected = new List<(string App, string Control)>();
            if (step.Control is not null) Add(step.Control);
            foreach (var path in step.ControlPath) Add(path.Resource);
            if (expected.Count == 0) continue;
            var provenanceKey = caseId + "/" + step.Key;
            if (!origins.TryGetValue(provenanceKey, out var origin) || !graph.ContainsKey(origin.ComponentId))
                throw new AuthoringException("CASE_EDIT_STAGE_OWNERSHIP", $"Staged workflow has no native action for '{provenanceKey}'.");
            var actual = new HashSet<(string App, string Control)>();
            var current = graph[origin.ComponentId];
            while (current.ParentId is { } parentId && graph.TryGetValue(parentId, out current))
            {
                using var node = JsonDocument.Parse(current.Json);
                if (!node.RootElement.TryGetProperty("ApplicationId", out var appValue) || !node.RootElement.TryGetProperty("ControlId", out var controlValue)) continue;
                var app = appValue.GetString();
                var control = controlValue.GetString();
                if (app is not null && control is not null) actual.Add((app.ToUpperInvariant(), control.ToUpperInvariant()));
            }
            if (!expected.ToHashSet().IsSubsetOf(actual))
                throw new AuthoringException("CASE_EDIT_CONTROL_BINDING_MISMATCH", $"Staged native wrappers for step '{StableKey(step)}' do not contain the proposed application/control IDs.");
            void Add(string alias)
            { var control = context.Control(alias); expected.Add((control.ApplicationId.ToUpperInvariant(), control.Id.ToUpperInvariant())); }
        }
    }

    private static void CopyProject(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos()) Copy(entry, destination, isRootChild: true);
        static void Copy(FileSystemInfo item, string targetRoot, bool isRootChild)
        {
            if (isRootChild && item.Name.Equals(ProjectWriteTransaction.LockName, StringComparison.OrdinalIgnoreCase)) return;
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Project path '{item.FullName}' is a link or junction.");
            var target = Path.Combine(targetRoot, item.Name);
            if ((item.Attributes & FileAttributes.Directory) != 0)
            { Directory.CreateDirectory(target); foreach (var child in new DirectoryInfo(item.FullName).EnumerateFileSystemInfos()) Copy(child, target, isRootChild: false); }
            else File.Copy(item.FullName, target);
        }
    }

    private static List<AppendFileChange> ChangedFiles(string beforeRoot, string afterRoot)
    {
        static Dictionary<string, string> Hashes(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(root, path).Equals(ProjectWriteTransaction.LockName, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(path => Path.GetRelativePath(root, path).Replace('\\', '/'), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparer.OrdinalIgnoreCase);
        var before = Hashes(beforeRoot); var after = Hashes(afterRoot); var result = new List<AppendFileChange>();
        foreach (var pair in after)
            if (!before.TryGetValue(pair.Key, out var oldHash) || oldHash != pair.Value) result.Add(new(pair.Key, before.ContainsKey(pair.Key) ? "update" : "add"));
        return result.OrderBy(item => item.Path, StringComparer.Ordinal).ToList();
    }

    private sealed record ComponentInfo(string Id, string Json, string? ParentId, string? Slot, int Order, int HierarchyOrder, string Type, string? Name);
}
