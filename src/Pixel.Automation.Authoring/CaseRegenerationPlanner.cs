using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pixel.Automation.Authoring;

public interface ICaseOperationApproval
{
    string Operation { get; }
}

/// <summary>Prior evidence for a referenced script affected by case replacement.</summary>
public sealed record CaseRegenerationScriptEvidence(
    string VersionRelativePath,
    string PriorSha256,
    IReadOnlyList<string> OtherNativeReferences,
    bool ReplacementAllowed);

/// <summary>A full-case replacement proposal. Its operation discriminator is distinct from a scoped edit approval.</summary>
public sealed record CaseRegenerationPlan(
    int SchemaVersion,
    string Operation,
    string ProjectDirectory,
    string ProjectId,
    string Version,
    string BaseRevision,
    string FixtureId,
    string CaseId,
    string ReplacementScope,
    bool BaselineMissing,
    string? ExistingEditableMarkdown,
    string? ExistingAppliedMarkdown,
    IReadOnlyDictionary<string, string> ExistingNativeContentToReplace,
    string ExistingNativeProcessJson,
    IReadOnlyList<CaseRegenerationScriptEvidence> PriorScriptEvidence,
    IReadOnlyList<DraftCheck> OldChecks,
    IReadOnlyList<DraftCheck> NewChecks,
    InspectedDataSource SelectedDataSource,
    IReadOnlyList<ResolvedAttachmentControlPin> ResolvedControlPins,
    IReadOnlyList<AppendFileChange> ProposedWrites,
    string MarkdownSha256,
    string WorkflowSha256,
    string StagedNativeProcessJson,
    CaseWorkflowBaseline StagedBaseline,
    IReadOnlyDictionary<string, string> ProposedWriteContents,
    string ApprovalSha256 = "",
    IReadOnlyList<ControlCaptureEvidence>? SelectedControlCaptures = null) : ICaseOperationApproval;

/// <summary>Plans and transactionally applies an explicit full replacement of one existing native case.</summary>
public sealed class CaseRegenerationPlanner
{
    private const string OperationKind = "case-regeneration";
    private const string ScopeDescription = "Replace the complete native workflow and approved Markdown for this case";

    public CaseRegenerationPlan PlanRegeneration(string projectDirectory, string version, string fixtureId, string caseId,
        string enrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context,
        string fileName = "<case-regeneration>")
    {
        ArgumentNullException.ThrowIfNull(context);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        CaseEditPlanner.RequireActiveVersion(root, version);
        var workflowDigest = CaseEditPlanner.DigestWorkflow(proposedWorkflow);
        if (proposedWorkflow?.Fixtures is not { Count: 1 } || proposedWorkflow.Fixtures[0]?.Tests is not { Count: 1 })
            throw new AuthoringException("CASE_REGENERATION_WORKFLOW_INVALID", "A replacement workflow with one fixture and one case is required.");
        var controlResolution = ControlCaptureBindingResolver.Resolve(root, version, proposedWorkflow, context);
        proposedWorkflow = controlResolution.Specification;
        context = controlResolution.Context;
        var draft = MarkdownDraftReader.ReadEnriched(enrichedMarkdown, fileName);
        if (draft.Kind != DraftKind.Case)
            throw new AuthoringException("SPEC_CASE_REQUIRED", "Case regeneration requires an enriched case Markdown document.", property: "markdown");
        var fixtureSpec = proposedWorkflow.Fixtures[0];
        var testSpec = fixtureSpec.Tests[0];
        if (!string.Equals(fixtureSpec.Key, draft.FixtureSpecKey, StringComparison.Ordinal) ||
            !string.Equals(testSpec.Key, draft.SpecificationKey, StringComparison.Ordinal))
            throw new AuthoringException("CASE_REGENERATION_KEY_MISMATCH", "Replacement workflow fixture and case keys must match the enriched Markdown.");
        if (draft.FixtureNativeId is not null && !string.Equals(draft.FixtureNativeId, fixtureId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SPEC_CASE_FIXTURE_MISMATCH", "The Markdown fixture ID does not match the selected native fixture.");

        var inspection = new ProjectInspectionService().Inspect(root, version);
        var fixture = inspection.Fixtures.SingleOrDefault(item => item.Id.Equals(fixtureId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("SPEC_FIXTURE_NOT_FOUND", $"Fixture '{fixtureId}' was not found.");
        var nativeCase = fixture.Cases.SingleOrDefault(item => item.Id.Equals(caseId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("SPEC_CASE_NOT_FOUND", $"Case '{caseId}' was not found under fixture '{fixtureId}'.");
        if (!string.Equals(nativeCase.FixtureId, fixtureId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SPEC_CASE_FIXTURE_MISMATCH", $"Native case '{caseId}' metadata does not belong to fixture '{fixtureId}'.");
        var markdownSource = draft.DataSource?.NativeId;
        if (string.IsNullOrWhiteSpace(markdownSource) || !string.Equals(markdownSource, testSpec.DataSource, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CASE_REGENERATION_DATA_SOURCE_MISMATCH", "The approved Markdown and replacement workflow must select the same registered data source.");
        var source = inspection.DataSources.SingleOrDefault(item => item.Id.Equals(markdownSource, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("CASE_REGENERATION_DATA_SOURCE_MISMATCH", $"Data source '{markdownSource}' is not registered in the selected version.");
        var markdownUses = MarkdownBindings(draft);
        var workflowUses = WorkflowBindings(testSpec.Steps, context);
        if (!markdownUses.SetEquals(workflowUses))
            throw new AuthoringException("CASE_EDIT_CONTROL_BINDING_MISMATCH", "Replacement Markdown bindings must match the workflow by step, application ID, and control ID.");

        var store = new SpecificationStore();
        var documents = store.ReadCase(root, version, fixtureId, caseId);
        var baselineRead = store.ReadCaseWorkflowBaseline(root, version, fixtureId, caseId);
        if (baselineRead.Status is not (CaseWorkflowBaselineStatus.Available or CaseWorkflowBaselineStatus.Missing))
            throw new AuthoringException("CASE_REGENERATION_BASELINE_INVALID", "The saved workflow baseline is invalid; inspect or repair it before explicit regeneration.");
        var baselineMissing = baselineRead.Status == CaseWorkflowBaselineStatus.Missing;
        var oldDraft = documents.AppliedSnapshot?.Draft ?? documents.EditableDocument?.Draft;
        var oldChecks = oldDraft?.Checks ?? [];
        var newChecks = draft.Checks ?? [];
        var relativeProcess = $"{version}/TestCases/{fixtureId}/{caseId}/{caseId}.proc";
        var processPath = Path.Combine(root, relativeProcess.Replace('/', Path.DirectorySeparatorChar));
        var processBytes = File.ReadAllBytes(processPath);
        using var process = JsonDocument.Parse(processBytes);
        var existingContent = IndexNativeContent(process.RootElement);
        var priorScripts = CapturePriorScripts(root, version, fixtureId, caseId, process.RootElement);
        var markdownRoot = $"{version}/Specifications/Fixtures/{fixtureId}/Cases/{caseId}";
        var editableRelative = markdownRoot + "/editable.md";
        var appliedRelative = markdownRoot + "/applied.md";
        var baselineRelative = markdownRoot + "/workflow-baseline.json";
        var beforeRevision = inspection.Revision;
        var stageParent = Path.GetDirectoryName(root)!;
        var scratch = Path.Combine(stageParent, ".pixel-case-regeneration-plan-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyProject(root, scratch);
            var sourceIds = new Dictionary<string, string>(StringComparer.Ordinal) { [source.Id] = source.Id };
            var replaceableScripts = priorScripts.Where(item => item.ReplacementAllowed)
                .Select(item => Path.Combine(scratch, version, item.VersionRelativePath.Replace('/', Path.DirectorySeparatorChar))).ToArray();
            new ProjectExporter().BuildUpdateArtifacts(proposedWorkflow, context, scratch, version, fixtureId, caseId, sourceIds, replaceableScripts);
            var stagedProcessPath = Path.Combine(scratch, relativeProcess.Replace('/', Path.DirectorySeparatorChar));
            using var stagedProcess = JsonDocument.Parse(File.ReadAllBytes(stagedProcessPath));
            NativeProjectVerifier.VerifyVersion(scratch, version, context);
            var stagedInspection = new ProjectInspectionService().Inspect(scratch, version);
            var stagedCase = stagedInspection.Fixtures.Single(item => item.Id.Equals(fixtureId, StringComparison.OrdinalIgnoreCase))
                .Cases.SingleOrDefault(item => item.Id.Equals(caseId, StringComparison.OrdinalIgnoreCase))
                ?? throw new AuthoringException("CASE_REGENERATION_TARGET_CHANGED", "Staging did not preserve the selected native case ID.");
            if (!string.Equals(stagedCase.DataSourceId, source.Id, StringComparison.OrdinalIgnoreCase))
                throw new AuthoringException("CASE_REGENERATION_DATA_SOURCE_MISMATCH", "The staged replacement uses a different data source than the approved Markdown.");
            var nativeControls = stagedCase.Controls.Select(control => (control.ApplicationId.ToUpperInvariant(), control.ControlId.ToUpperInvariant())).ToHashSet();
            var reviewedControls = markdownUses.Select(use => (use.ApplicationId, use.ControlId)).ToHashSet();
            if (!nativeControls.SetEquals(reviewedControls))
                throw new AuthoringException("CASE_EDIT_CONTROL_BINDING_MISMATCH", "Replacement Markdown bindings do not match controls in the staged native case.");
            var pins = ResolvePins(draft, markdownUses, inspection, stagedInspection, context);

            var editablePath = Path.Combine(scratch, editableRelative.Replace('/', Path.DirectorySeparatorChar));
            var appliedPath = Path.Combine(scratch, appliedRelative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(editablePath)!);
            File.WriteAllText(editablePath, enrichedMarkdown);
            File.WriteAllText(appliedPath, enrichedMarkdown);
            CaseWorkflowBaselineCapture.Write(scratch, version, fixtureId, caseId, appliedRelative);
            var baselinePath = Path.Combine(scratch, baselineRelative.Replace('/', Path.DirectorySeparatorChar));
            var baseline = SpecJson.Read<CaseWorkflowBaseline>(baselinePath);
            var readback = store.ReadCaseWorkflowBaseline(scratch, version, fixtureId, caseId);
            if (readback.Status != CaseWorkflowBaselineStatus.Available || readback.Baseline is null)
                throw new AuthoringException("CASE_REGENERATION_BASELINE_INVALID", "The replacement baseline could not be read back before approval.");
            baseline = readback.Baseline;

            if (!string.Equals(ProjectAppendService.CalculateRevision(root, version), beforeRevision, StringComparison.Ordinal))
                throw new AuthoringException("STALE_REVISION", "The live project changed while the replacement was being staged. Create a new plan.");
            var allowedWrites = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                relativeProcess, $"{version}/TestCases/{fixtureId}/{caseId}/{caseId}.test", $"{version}/References.ref",
                $"{version}/Temp/provenance.json", editableRelative, appliedRelative, baselineRelative
            };
            var caseNativeRoot = $"{version}/TestCases/{fixtureId}/{caseId}/";
            foreach (var file in Directory.GetFiles(Path.Combine(scratch, version, "TestCases", fixtureId, caseId), "*", SearchOption.AllDirectories))
                allowedWrites.Add(Path.GetRelativePath(scratch, file).Replace('\\', '/'));
            var writes = ChangedFiles(root, scratch);
            var outOfScope = writes.Where(write => !allowedWrites.Contains(write.Path) && !write.Path.StartsWith(caseNativeRoot, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (outOfScope.Length != 0)
                throw new AuthoringException("CASE_REGENERATION_WRITE_SCOPE", $"Replacement staging emitted writes outside the selected case and its dependencies: {string.Join(", ", outOfScope.Select(item => item.Path))}.");
            var contents = writes.ToDictionary(item => item.Path,
                item => Convert.ToBase64String(File.ReadAllBytes(Path.Combine(scratch, item.Path.Replace('/', Path.DirectorySeparatorChar)))), StringComparer.Ordinal);
            var plan = new CaseRegenerationPlan(1, OperationKind, root, inspection.ProjectId, version, beforeRevision, fixtureId, caseId,
                ScopeDescription, baselineMissing, documents.EditableDocument?.SourceText, documents.AppliedSnapshot?.SourceText,
                existingContent, Encoding.UTF8.GetString(processBytes), priorScripts, oldChecks, newChecks, source, pins, writes,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(enrichedMarkdown))), workflowDigest,
                File.ReadAllText(stagedProcessPath), baseline, contents, SelectedControlCaptures: controlResolution.Evidence);
            return plan with { ApprovalSha256 = ComputeApprovalDigest(plan) };
        }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
    }

    /// <summary>Applies only an explicit full-case regeneration approval.</summary>
    public CaseRegenerationPlan ApplyRegeneration(string projectDirectory, string version, string fixtureId, string caseId,
        string enrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context, ICaseOperationApproval approved,
        string fileName = "<case-regeneration>")
    {
        if (approved is not CaseRegenerationPlan replacement || replacement.Operation != OperationKind)
            throw new AuthoringException("CASE_REGENERATION_APPROVAL_REQUIRED", "A full-case regeneration approval is required; scoped edit approvals cannot authorize replacement.");
        return ApplyCore(projectDirectory, version, fixtureId, caseId, enrichedMarkdown, proposedWorkflow,
            context, replacement, fileName, null);
    }

    internal CaseRegenerationPlan ApplyRegenerationWithPublicationHook(string projectDirectory, string version,
        string fixtureId, string caseId, string enrichedMarkdown, AutomationSpec proposedWorkflow,
        AuthoringContext context, ICaseOperationApproval approved, Action<int> afterPublish,
        string fileName = "<case-regeneration>")
    {
        // Route through the same validator and transaction while keeping the hook private to tests.
        if (approved is not CaseRegenerationPlan plan)
            throw new AuthoringException("CASE_REGENERATION_APPROVAL_REQUIRED", "A full-case regeneration approval is required.");
        return ApplyCore(projectDirectory, version, fixtureId, caseId, enrichedMarkdown, proposedWorkflow,
            context, plan, fileName, afterPublish);
    }

    private CaseRegenerationPlan ApplyCore(string projectDirectory, string version, string fixtureId, string caseId,
        string enrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context, CaseRegenerationPlan approved,
        string fileName, Action<int>? afterPublish)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        if (approved.Operation != OperationKind || approved.SchemaVersion != 1 ||
            !string.Equals(approved.ProjectDirectory, root, StringComparison.OrdinalIgnoreCase) || approved.Version != version ||
            approved.FixtureId != fixtureId || approved.CaseId != caseId)
            throw new AuthoringException("CASE_REGENERATION_PLAN_MISMATCH", "The approval does not match this full replacement target.");
        if (approved.MarkdownSha256 != Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(enrichedMarkdown))) ||
            approved.WorkflowSha256 != CaseEditPlanner.DigestWorkflow(proposedWorkflow))
            throw new AuthoringException("CASE_REGENERATION_PLAN_MISMATCH", "The approved Markdown or workflow changed after replacement planning.");
        if (approved.ApprovalSha256 != ComputeApprovalDigest(approved))
            throw new AuthoringException("CASE_REGENERATION_PLAN_MISMATCH", "The saved replacement approval was altered after planning.");
        var transaction = new ProjectWriteTransaction(root);
        using var locked = transaction.Lock();
        transaction.RequireClean();
        CaseEditPlanner.RequireActiveVersion(root, version);
        if (ProjectAppendService.CalculateRevision(root, version) != approved.BaseRevision)
            throw new AuthoringException("STALE_REVISION", "The project changed after replacement approval. Create a new plan.");
        var actual = PlanRegeneration(root, version, fixtureId, caseId, enrichedMarkdown, proposedWorkflow, context, fileName);
        ControlCaptureBindingResolver.RequireSameApprovalEvidence(approved.SelectedControlCaptures,
            actual.SelectedControlCaptures, "case regeneration");
        var changedApprovalFields = CompareApproval(approved, actual);
        if (changedApprovalFields.Count != 0)
            throw new AuthoringException("CASE_REGENERATION_PLAN_MISMATCH", $"The approved replacement fields changed: {string.Join(", ", changedApprovalFields)}. Create a new plan.");
        var stage = Path.Combine(Path.GetDirectoryName(root)!, ".pixel-case-regeneration-apply-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            ValidateApprovedPayload(root, version, fixtureId, caseId, enrichedMarkdown, context, approved, stage);
            var entries = new List<ProjectWriteTransaction.Entry>();
            foreach (var write in approved.ProposedWrites.OrderBy(item =>
                         item.Path.EndsWith("/editable.md", StringComparison.Ordinal) ? 5 :
                         item.Path.EndsWith("/applied.md", StringComparison.Ordinal) ? 6 :
                         item.Path.EndsWith("/workflow-baseline.json", StringComparison.Ordinal) ? 7 : 1)
                     .ThenBy(item => item.Path, StringComparer.Ordinal))
            {
                if (write.Operation is not ("add" or "update") || !approved.ProposedWriteContents.TryGetValue(write.Path, out var encoded))
                    throw new AuthoringException("CASE_REGENERATION_WRITE_SCOPE", $"Approved write '{write.Path}' has no supported replacement content.");
                var bytes = Convert.FromBase64String(encoded);
                var stagedPath = Path.Combine(stage, write.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                File.WriteAllBytes(stagedPath, bytes);
                var destination = Path.Combine(root, write.Path.Replace('/', Path.DirectorySeparatorChar));
                entries.Add(new(write.Path, ProjectWriteTransaction.HashIfPresent(destination), Convert.ToHexString(SHA256.HashData(bytes))));
            }
            if (ProjectAppendService.CalculateRevision(root, version) != approved.BaseRevision)
                throw new AuthoringException("STALE_REVISION", "The project changed while replacement was staged. Create a new plan.");
            ControlCaptureBindingResolver.RecheckApprovedEvidence(root, version, proposedWorkflow, context,
                approved.SelectedControlCaptures, "case regeneration");
            transaction.Publish(stage, version, entries, afterPublish);
            return actual;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
    }

    private static HashSet<(string StepKey, string ApplicationId, string ControlId)> MarkdownBindings(MarkdownDraft draft) =>
        (draft.Applications ?? []).SelectMany(app => app.Controls.SelectMany(binding => binding.UsedByStepKeys.Select(key =>
            (key, app.NativeApplicationId.ToUpperInvariant(), binding.NativeControlId.ToUpperInvariant())))).ToHashSet();

    private static IReadOnlyList<string> CompareApproval(CaseRegenerationPlan approved, CaseRegenerationPlan actual)
    {
        static string Json<T>(T value) => SpecJson.Serialize(value);
        var changed = new List<string>();
        void Check<T>(string name, T left, T right)
        { if (!string.Equals(Json(left), Json(right), StringComparison.Ordinal)) changed.Add(name); }
        Check(nameof(approved.SchemaVersion), approved.SchemaVersion, actual.SchemaVersion);
        Check(nameof(approved.Operation), approved.Operation, actual.Operation);
        Check(nameof(approved.ProjectDirectory), approved.ProjectDirectory, actual.ProjectDirectory);
        Check(nameof(approved.ProjectId), approved.ProjectId, actual.ProjectId);
        Check(nameof(approved.Version), approved.Version, actual.Version);
        Check(nameof(approved.BaseRevision), approved.BaseRevision, actual.BaseRevision);
        Check(nameof(approved.FixtureId), approved.FixtureId, actual.FixtureId);
        Check(nameof(approved.CaseId), approved.CaseId, actual.CaseId);
        Check(nameof(approved.ReplacementScope), approved.ReplacementScope, actual.ReplacementScope);
        Check(nameof(approved.BaselineMissing), approved.BaselineMissing, actual.BaselineMissing);
        Check(nameof(approved.ExistingEditableMarkdown), approved.ExistingEditableMarkdown, actual.ExistingEditableMarkdown);
        Check(nameof(approved.ExistingAppliedMarkdown), approved.ExistingAppliedMarkdown, actual.ExistingAppliedMarkdown);
        Check(nameof(approved.ExistingNativeContentToReplace), approved.ExistingNativeContentToReplace, actual.ExistingNativeContentToReplace);
        Check(nameof(approved.ExistingNativeProcessJson), approved.ExistingNativeProcessJson, actual.ExistingNativeProcessJson);
        Check(nameof(approved.PriorScriptEvidence), approved.PriorScriptEvidence, actual.PriorScriptEvidence);
        Check(nameof(approved.OldChecks), approved.OldChecks, actual.OldChecks);
        Check(nameof(approved.NewChecks), approved.NewChecks, actual.NewChecks);
        Check(nameof(approved.SelectedDataSource), approved.SelectedDataSource, actual.SelectedDataSource);
        Check(nameof(approved.ResolvedControlPins), approved.ResolvedControlPins, actual.ResolvedControlPins);
        Check(nameof(approved.SelectedControlCaptures), approved.SelectedControlCaptures, actual.SelectedControlCaptures);
        Check(nameof(approved.ProposedWrites), approved.ProposedWrites, actual.ProposedWrites);
        Check(nameof(approved.MarkdownSha256), approved.MarkdownSha256, actual.MarkdownSha256);
        Check(nameof(approved.WorkflowSha256), approved.WorkflowSha256, actual.WorkflowSha256);
        if (!string.Equals(NormalizeNativeProcess(approved.StagedNativeProcessJson), NormalizeNativeProcess(actual.StagedNativeProcessJson), StringComparison.Ordinal))
            changed.Add(nameof(approved.StagedNativeProcessJson));
        return changed;
    }

    private static string ComputeApprovalDigest(CaseRegenerationPlan plan) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SpecJson.Serialize(plan with { ApprovalSha256 = "" }))));

    private static string NormalizeNativeProcess(string process)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(process)!;
        Normalize(root);
        return root.ToJsonString(SpecJson.Options);
        static void Normalize(System.Text.Json.Nodes.JsonNode? node)
        {
            if (node is System.Text.Json.Nodes.JsonObject obj)
            {
                if ((obj["$type"]?.GetValue<string>() ?? "").Contains("PlaceHolderEntity", StringComparison.Ordinal))
                    obj["Id"] = $"slot:{obj["Name"]?.GetValue<string>()}:{obj["ProcessOrder"]?.GetValue<int>()}";
                foreach (var child in obj.Select(pair => pair.Value)) Normalize(child);
            }
            else if (node is System.Text.Json.Nodes.JsonArray array) foreach (var child in array) Normalize(child);
        }
    }

    private static void ValidateApprovedPayload(string project, string version, string fixtureId, string caseId,
        string enrichedMarkdown, AuthoringContext context, CaseRegenerationPlan approved, string staging)
    {
        if (approved.ProposedWrites.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != approved.ProposedWrites.Count ||
            !approved.ProposedWrites.Select(item => item.Path).ToHashSet(StringComparer.Ordinal).SetEquals(approved.ProposedWriteContents.Keys))
            throw new AuthoringException("CASE_REGENERATION_PLAN_MISMATCH", "The approved replacement write list and byte payload do not match.");
        foreach (var write in approved.ProposedWrites)
        {
            if (write.Operation is not ("add" or "update") || !approved.ProposedWriteContents.TryGetValue(write.Path, out var encoded))
                throw new AuthoringException("CASE_REGENERATION_WRITE_SCOPE", $"Replacement write '{write.Path}' has an invalid operation or no content.");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); }
            catch (FormatException ex) { throw new AuthoringException("CASE_REGENERATION_PLAN_MISMATCH", $"Replacement write '{write.Path}' is not valid base64: {ex.Message}"); }
            var target = Path.Combine(staging, write.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, bytes);
        }
        var relativeProcess = $"{version}/TestCases/{fixtureId}/{caseId}/{caseId}.proc";
        var relativeEditable = $"{version}/Specifications/Fixtures/{fixtureId}/Cases/{caseId}/editable.md";
        var relativeApplied = $"{version}/Specifications/Fixtures/{fixtureId}/Cases/{caseId}/applied.md";
        var relativeBaseline = $"{version}/Specifications/Fixtures/{fixtureId}/Cases/{caseId}/workflow-baseline.json";
        string Read(string relative) => File.ReadAllText(Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!string.Equals(Read(relativeProcess), approved.StagedNativeProcessJson, StringComparison.Ordinal) ||
            !string.Equals(Read(relativeEditable), enrichedMarkdown, StringComparison.Ordinal) ||
            !string.Equals(Read(relativeApplied), enrichedMarkdown, StringComparison.Ordinal))
            throw new AuthoringException("CASE_REGENERATION_PLAN_MISMATCH", "The approved native process or Markdown bytes do not match the reviewed replacement.");
        var savedBaseline = SpecJson.Read<CaseWorkflowBaseline>(Path.Combine(staging, relativeBaseline.Replace('/', Path.DirectorySeparatorChar)));
        if (!string.Equals(SpecJson.Serialize(savedBaseline), SpecJson.Serialize(approved.StagedBaseline), StringComparison.Ordinal))
            throw new AuthoringException("CASE_REGENERATION_PLAN_MISMATCH", "The approved baseline differs from its exact proposed file bytes.");

        var validation = Path.Combine(Path.GetDirectoryName(project)!, ".pixel-case-regeneration-validation-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyProject(project, validation);
            foreach (var write in approved.ProposedWrites)
            {
                var destination = Path.Combine(validation, write.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(staging, write.Path.Replace('/', Path.DirectorySeparatorChar)), destination, overwrite: true);
            }
            NativeProjectVerifier.VerifyVersion(validation, version, context);
            var inspection = new ProjectInspectionService().Inspect(validation, version);
            if (!inspection.Fixtures.SingleOrDefault(item => item.Id.Equals(fixtureId, StringComparison.OrdinalIgnoreCase))?.Cases
                    .Any(item => item.Id.Equals(caseId, StringComparison.OrdinalIgnoreCase)) ?? true)
                throw new AuthoringException("CASE_REGENERATION_TARGET_CHANGED", "The approved replacement payload does not contain the selected native case ID.");
            var readback = new SpecificationStore().ReadCaseWorkflowBaseline(validation, version, fixtureId, caseId);
            if (readback.Status != CaseWorkflowBaselineStatus.Available || readback.Baseline is null ||
                !string.Equals(SpecJson.Serialize(readback.Baseline), SpecJson.Serialize(approved.StagedBaseline), StringComparison.Ordinal))
                throw new AuthoringException("CASE_REGENERATION_BASELINE_INVALID", "The approved replacement payload does not contain a readable baseline for the selected case.");
        }
        finally { if (Directory.Exists(validation)) Directory.Delete(validation, recursive: true); }
    }

    private static HashSet<(string StepKey, string ApplicationId, string ControlId)> WorkflowBindings(IEnumerable<StepSpec> steps, AuthoringContext context)
    {
        var result = new HashSet<(string, string, string)>();
        foreach (var step in Flatten(steps))
        {
            var stepKey = string.IsNullOrWhiteSpace(step.ScenarioStepKey) ? step.Key : step.ScenarioStepKey;
            if (step.Control is not null) Add(step.Control);
            foreach (var path in step.ControlPath) Add(path.Resource);
            void Add(string alias)
            { var control = context.Control(alias); result.Add((stepKey, control.ApplicationId.ToUpperInvariant(), control.Id.ToUpperInvariant())); }
        }
        return result;
    }

    private static IReadOnlyList<ResolvedAttachmentControlPin> ResolvePins(MarkdownDraft draft,
        HashSet<(string StepKey, string ApplicationId, string ControlId)> markdownUses, ProjectInspection live,
        ProjectInspection staged, AuthoringContext context)
    {
        var pins = new List<ResolvedAttachmentControlPin>();
        foreach (var use in markdownUses.Select(item => (item.ApplicationId, item.ControlId)).Distinct())
        {
            var stagedPin = staged.ControlPins.SingleOrDefault(item => item.ApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) && item.ControlId.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(stagedPin?.Version))
                throw new AuthoringException("CASE_EDIT_CONTROL_PIN_MISMATCH", $"Replacement control '{use.ControlId}' has no central version pin.");
            var livePin = live.ControlPins.SingleOrDefault(item => item.ApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) && item.ControlId.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase));
            var resource = context.Controls.SingleOrDefault(item => item.ApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                item.Id.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase) && item.Version.Equals(stagedPin.Version, StringComparison.OrdinalIgnoreCase));
            if (resource is null) throw new AuthoringException("CASE_EDIT_CONTROL_PIN_MISMATCH", $"Staged control pin '{stagedPin.Version}' is not present in the catalog for application '{use.ApplicationId}', control '{use.ControlId}'.");
            if (!string.Equals(stagedPin.Version, resource.Version.ToString(), StringComparison.Ordinal))
                throw new AuthoringException("CASE_EDIT_CONTROL_PIN_MISMATCH", $"Reviewed replacement pin '{stagedPin.Version}' differs from control version '{resource.Version}'.");
            foreach (var binding in (draft.Applications ?? []).SelectMany(app => app.Controls.Where(item =>
                         app.NativeApplicationId.Equals(use.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                         item.NativeControlId.Equals(use.ControlId, StringComparison.OrdinalIgnoreCase))))
                pins.Add(new(binding.LogicalKey, binding.Label, stagedPin.ApplicationId, stagedPin.ControlId,
                    livePin?.Version, stagedPin.Version!, livePin is null ? "add" : "existing"));
        }
        return pins;
    }

    private static IReadOnlyDictionary<string, string> IndexNativeContent(JsonElement root)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        Visit(root);
        return result;
        void Visit(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("Id", out var id) && id.ValueKind == JsonValueKind.String &&
                    node.TryGetProperty("$type", out var type) && type.ValueKind == JsonValueKind.String &&
                    (type.GetString()!.Contains("Entity", StringComparison.Ordinal) || type.GetString()!.Contains("Component", StringComparison.Ordinal)))
                    result[id.GetString()!] = node.GetRawText();
                foreach (var property in node.EnumerateObject()) if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Visit(property.Value);
            }
            else if (node.ValueKind == JsonValueKind.Array) foreach (var child in node.EnumerateArray()) Visit(child);
        }
    }

    private static IReadOnlyList<CaseRegenerationScriptEvidence> CapturePriorScripts(string project, string version,
        string fixtureId, string caseId, JsonElement process)
    {
        var scripts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Find(process);
        var versionRoot = Path.Combine(project, version);
        var casePrefix = "TestCases/" + fixtureId + "/" + caseId + "/";
        var allNative = Directory.GetFiles(versionRoot, "*.proc", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(versionRoot, "*.test", SearchOption.AllDirectories)).ToArray();
        var result = new List<CaseRegenerationScriptEvidence>();
        foreach (var script in scripts.OrderBy(item => item, StringComparer.Ordinal))
        {
            var normalized = script.Replace('\\', '/').TrimStart('/');
            var fullPath = Path.GetFullPath(Path.Combine(versionRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(Path.GetFullPath(versionRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                throw new AuthoringException("CASE_REGENERATION_SCRIPT_INVALID", $"Referenced script '{normalized}' is missing or outside the selected version.");
            var otherReferences = allNative.Where(path =>
            {
                var relativeNative = Path.GetRelativePath(versionRoot, path).Replace('\\', '/');
                if (relativeNative.StartsWith(casePrefix, StringComparison.OrdinalIgnoreCase)) return false;
                return File.ReadAllText(path).Replace('\\', '/').Contains(normalized, StringComparison.OrdinalIgnoreCase);
            }).Select(path => Path.GetRelativePath(versionRoot, path).Replace('\\', '/')).OrderBy(item => item, StringComparer.Ordinal).ToArray();
            var caseOwned = normalized.StartsWith(casePrefix, StringComparison.OrdinalIgnoreCase);
            result.Add(new(normalized, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fullPath))),
                otherReferences, caseOwned && otherReferences.Length == 0));
        }
        return result;

        void Find(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in node.EnumerateObject())
                {
                    if (property.NameEquals("ScriptFile") && property.Value.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(property.Value.GetString())) scripts.Add(property.Value.GetString()!);
                    if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Find(property.Value);
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
                foreach (var child in node.EnumerateArray()) Find(child);
        }
    }

    private static IEnumerable<StepSpec> Flatten(IEnumerable<StepSpec> steps)
    { foreach (var step in steps) { yield return step; foreach (var child in Flatten(step.Slots.Values.SelectMany(items => items))) yield return child; } }

    private static List<AppendFileChange> ChangedFiles(string beforeRoot, string afterRoot)
    {
        static Dictionary<string, string> Hashes(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(root, path).Equals(ProjectWriteTransaction.LockName, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(path => Path.GetRelativePath(root, path).Replace('\\', '/'),
                path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparer.OrdinalIgnoreCase);
        var before = Hashes(beforeRoot); var after = Hashes(afterRoot);
        return after.Where(pair => !before.TryGetValue(pair.Key, out var oldHash) || oldHash != pair.Value)
            .Select(pair => new AppendFileChange(pair.Key, before.ContainsKey(pair.Key) ? "update" : "add"))
            .OrderBy(item => item.Path, StringComparer.Ordinal).ToList();
    }

    private static void CopyProject(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos()) Copy(entry, destination, true);
        static void Copy(FileSystemInfo item, string targetRoot, bool rootChild)
        {
            if (rootChild && item.Name.Equals(ProjectWriteTransaction.LockName, StringComparison.OrdinalIgnoreCase)) return;
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Project path '{item.FullName}' is a link or junction.");
            var target = Path.Combine(targetRoot, item.Name);
            if ((item.Attributes & FileAttributes.Directory) != 0)
            { Directory.CreateDirectory(target); foreach (var child in new DirectoryInfo(item.FullName).EnumerateFileSystemInfos()) Copy(child, target, false); }
            else File.Copy(item.FullName, target);
        }
    }
}
