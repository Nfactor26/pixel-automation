using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using NativeSerializer = Pixel.Automation.Authoring.InstallationAwareNativeSerializer;

namespace Pixel.Automation.Authoring;

public sealed record FixtureLifecycleCaseImpact(string CaseId, string Name);
public sealed record FixtureLifecycleStepChange(string StepKey, string Change, string? PreviousText, string? ProposedText,
    IReadOnlyList<DraftCheck>? PreviousChecks = null, IReadOnlyList<DraftCheck>? ProposedChecks = null);

public sealed record FixtureLifecycleEditPlan(int SchemaVersion, string ProjectDirectory, string ProjectId,
    string Version, string BaseRevision, string FixtureId, string Scope, string ExecutionFrequency,
    IReadOnlyList<FixtureLifecycleStepChange> ProposedChanges, IReadOnlyList<AppendFileChange> ProposedWrites,
    IReadOnlyList<FixtureLifecycleCaseImpact> AffectedCases, IReadOnlyList<DraftCheck> OldChecks,
    IReadOnlyList<DraftCheck> NewChecks, IReadOnlyList<ResolvedAttachmentControlPin> ResolvedControlPins,
    string ConflictStatus, string? ConflictDetail, string StagedNativeProcessJson,
    FixtureLifecycleBaseline StagedBaseline, string ApprovedMarkdownSha256, string ProposedWorkflowSha256,
    IReadOnlyDictionary<string, string> ProposedWriteContents,
    IReadOnlyList<ControlCaptureEvidence>? SelectedControlCaptures = null);

/// <summary>Read-only proposal for replacing one native fixture lifecycle scope.</summary>
public sealed class FixtureLifecyclePlanner
{
    private static readonly IReadOnlyDictionary<string, ScopeContract> Scopes = new Dictionary<string, ScopeContract>(StringComparer.Ordinal)
    {
        ["setup once"] = new("setup once", "fixtureSetup", "once per fixture", nameof(FixtureSpec.OneTimeSetup), "OneTimeSetUpEntity"),
        ["setup for each data row"] = new("setup for each data row", "testSetup", "per row", nameof(FixtureSpec.Setup), "SetUpEntity"),
        ["teardown for each data row"] = new("teardown for each data row", "testTeardown", "per row", nameof(FixtureSpec.Teardown), "TearDownEntity"),
        ["teardown once"] = new("teardown once", "fixtureTeardown", "once per fixture", nameof(FixtureSpec.OneTimeTeardown), "OneTimeTearDownEntity")
    };

    public FixtureLifecycleEditPlan Plan(string projectDirectory, string version, string fixtureId, string scope,
        string revisedEnrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context,
        string fileName = "<fixture-lifecycle-edit>")
    {
        if (!Scopes.TryGetValue(scope ?? "", out var selected))
            throw new AuthoringException("FIXTURE_LIFECYCLE_SCOPE_INVALID",
                "Select exactly one lifecycle scope: 'setup once', 'setup for each data row', 'teardown for each data row', or 'teardown once'.", property: "scope");
        ArgumentNullException.ThrowIfNull(context);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        var workflowDigest = DigestWorkflow(proposedWorkflow);
        var controlResolution = ControlCaptureBindingResolver.Resolve(root, version, proposedWorkflow, context);
        proposedWorkflow = controlResolution.Specification;
        context = controlResolution.Context;
        CaseEditPlanner.RequireActiveVersion(root, version);
        var inspection = new ProjectInspectionService().Inspect(root, version);
        var fixture = inspection.Fixtures.SingleOrDefault(item => item.Id.Equals(fixtureId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("FIXTURE_NOT_FOUND", $"Native fixture '{fixtureId}' is not present in version '{version}'.", property: "fixtureId");
        var store = new SpecificationStore();
        var documents = store.ReadFixture(root, version, fixtureId);
        if (documents.AppliedSnapshot is null)
            throw new AuthoringException("FIXTURE_LIFECYCLE_APPLIED_MISSING", "The applied fixture Markdown is required for lifecycle planning.");
        var baselineRead = store.ReadFixtureLifecycleBaseline(root, version, fixtureId);
        if (baselineRead.Status != FixtureLifecycleBaselineStatus.Available || baselineRead.Baseline is null)
            throw new AuthoringException("FIXTURE_LIFECYCLE_BASELINE_MISSING", "A lifecycle baseline is required for scoped fixture planning. This legacy fixture has no saved lifecycle ownership evidence.");
        var baseline = baselineRead.Baseline;
        var oldDraft = documents.AppliedSnapshot.Draft;
        var revised = MarkdownDraftReader.ReadEnriched(revisedEnrichedMarkdown, fileName);
        if (revised.Kind != DraftKind.Fixture || !string.Equals(revised.SpecificationKey, oldDraft.SpecificationKey, StringComparison.Ordinal))
            throw new AuthoringException("FIXTURE_LIFECYCLE_SPEC_MISMATCH", "The revised enriched fixture Markdown must retain the applied fixture's stable specification key.");
        if (!string.IsNullOrWhiteSpace(revised.FixtureNativeId) && !string.Equals(revised.FixtureNativeId, fixtureId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("FIXTURE_LIFECYCLE_SPEC_MISMATCH", "The revised fixture Markdown names a different native fixture ID.");

        var oldSteps = MappedSteps(oldDraft);
        var newSteps = MappedSteps(revised);
        ValidateUnselectedScopes(oldSteps, newSteps, oldDraft, revised, scope!);
        var prior = oldSteps.Where(step => step.Scope == scope).ToDictionary(step => step.Key, StringComparer.Ordinal);
        var current = newSteps.Where(step => step.Scope == scope).ToDictionary(step => step.Key, StringComparer.Ordinal);
        var oldChecks = (oldDraft.Checks ?? []).Where(check => ScopeForKey(oldDraft, check.StepKey) == scope).ToArray();
        var newChecks = (revised.Checks ?? []).Where(check => ScopeForKey(revised, check.StepKey) == scope).ToArray();
        var changes = BuildChanges(prior, current, scope!, oldChecks, newChecks);
        if (changes.Count == 0)
            throw new AuthoringException("FIXTURE_LIFECYCLE_NO_CHANGES", $"The revised fixture contains no changes in selected lifecycle scope '{scope}'.");

        if (proposedWorkflow?.Fixtures is not { Count: 1 } || proposedWorkflow.Fixtures[0] is null)
            throw new AuthoringException("FIXTURE_LIFECYCLE_WORKFLOW_INVALID", "A proposed workflow with exactly one fixture is required.");
        var workflowFixture = proposedWorkflow.Fixtures[0];
        if (!string.Equals(workflowFixture.Key, oldDraft.SpecificationKey, StringComparison.Ordinal) || workflowFixture.Tests is not { Count: 0 })
            throw new AuthoringException("FIXTURE_LIFECYCLE_WORKFLOW_INVALID", "The proposed workflow must target this fixture and contain no case workflows.");
        ValidateWorkflowScope(workflowFixture, selected);
        var stableKeys = current.Keys.ToHashSet(StringComparer.Ordinal);
        var actions = Flatten(Steps(workflowFixture, selected.PropertyName)).Where(step => !IsSequence(step)).ToArray();
        var actionKeys = actions.Select(StableKey).ToArray();
        if (actionKeys.Length != stableKeys.Count || !actionKeys.ToHashSet(StringComparer.Ordinal).SetEquals(stableKeys))
            throw new AuthoringException("FIXTURE_LIFECYCLE_WORKFLOW_STEP_MISMATCH",
                $"The proposed native steps for '{scope}' must map exactly to revised Markdown keys [{string.Join(", ", stableKeys.Order(StringComparer.Ordinal))}].");

        var markdownBindings = BindingTuples(revised).Where(item => stableKeys.Contains(item.StepKey)).ToHashSet();
        var workflowBindings = WorkflowBindingTuples(actions, context);
        if (!markdownBindings.SetEquals(workflowBindings))
            throw new AuthoringException("FIXTURE_LIFECYCLE_BINDING_MISMATCH",
                $"Markdown bindings and proposed workflow controls for '{scope}' differ by application ID, control ID, or stable step key.");

        var liveProcessPath = Path.Combine(root, version, "TestCases", fixtureId, fixtureId + ".proc");
        var liveProcessBytes = File.ReadAllBytes(liveProcessPath);
        using var liveProcessDocument = JsonDocument.Parse(liveProcessBytes);
        var liveMap = IndexComponents(liveProcessDocument.RootElement);
        var oldScope = baseline.Scopes.Single(item => item.Scope == scope);
        var conflicts = FindLiveConflicts(oldScope, liveMap, JsonNode.Parse(liveProcessBytes)!, selected.TypeName);
        var stagedProcessJson = Encoding.UTF8.GetString(liveProcessBytes);
        var stagedBaseline = baseline;
        var stagedInspection = inspection;
        var writes = new List<AppendFileChange>();
        var writeContents = new Dictionary<string, string>(StringComparer.Ordinal);
        if (conflicts.Count == 0)
        {
            var staged = Stage(root, version, fixtureId, oldDraft.SpecificationKey!, fixture.Name,
                selected, proposedWorkflow, context, liveProcessBytes, revisedEnrichedMarkdown, baseline);
            stagedProcessJson = staged.ProcessJson;
            stagedBaseline = staged.Baseline;
            stagedInspection = staged.Inspection;
            writes.AddRange(staged.Writes);
            foreach (var content in staged.WriteContents) writeContents[content.Key] = content.Value;
            conflicts.AddRange(staged.TopologyConflicts);
        }
        var pins = ResolvePins(markdownBindings, revised, context, inspection, stagedInspection);
        var oldApplied = File.ReadAllText(Path.Combine(root, version, "Specifications", "Fixtures", fixtureId, "applied.md"));
        var writeRoot = $"{version}/Specifications/Fixtures/{fixtureId}";
        if (oldApplied != revisedEnrichedMarkdown)
        {
            writes.Add(new(writeRoot + "/editable.md", File.Exists(Path.Combine(root, writeRoot, "editable.md")) ? "update" : "add"));
            writes.Add(new(writeRoot + "/applied.md", "update"));
            writes.Add(new(writeRoot + "/lifecycle-baseline.json", "update"));
        }
        if (conflicts.Count == 0 && oldApplied != revisedEnrichedMarkdown)
        {
            writeContents[writeRoot + "/editable.md"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(revisedEnrichedMarkdown));
            writeContents[writeRoot + "/applied.md"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(revisedEnrichedMarkdown));
            writeContents[writeRoot + "/lifecycle-baseline.json"] = Convert.ToBase64String(
                JsonSerializer.SerializeToUtf8Bytes(stagedBaseline, SpecJson.Options));
        }
        return new FixtureLifecycleEditPlan(1, root, inspection.ProjectId, version, inspection.Revision, fixtureId, scope!,
            selected.Frequency, changes, writes.DistinctBy(write => write.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            fixture.Cases.Select(item => new FixtureLifecycleCaseImpact(item.Id, item.Name)).ToArray(), oldChecks, newChecks, pins,
            conflicts.Count == 0 ? "clear" : "conflict", conflicts.Count == 0 ? null : string.Join(Environment.NewLine, conflicts),
            stagedProcessJson, stagedBaseline,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revisedEnrichedMarkdown))), workflowDigest, writeContents,
            controlResolution.Evidence);
    }

    public FixtureLifecycleEditPlan Apply(string projectDirectory, string version, string fixtureId, string scope,
        string revisedEnrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context,
        FixtureLifecycleEditPlan approved, string fileName = "<fixture-lifecycle-edit>") =>
        ApplyCore(projectDirectory, version, fixtureId, scope, revisedEnrichedMarkdown, proposedWorkflow, context,
            approved, fileName, null);

    internal FixtureLifecycleEditPlan ApplyWithPublicationHook(string projectDirectory, string version, string fixtureId, string scope,
        string revisedEnrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context,
        FixtureLifecycleEditPlan approved, Action<int> afterPublish, string fileName = "<fixture-lifecycle-edit>") =>
        ApplyCore(projectDirectory, version, fixtureId, scope, revisedEnrichedMarkdown, proposedWorkflow, context,
            approved, fileName, afterPublish);

    private FixtureLifecycleEditPlan ApplyCore(string projectDirectory, string version, string fixtureId, string scope,
        string revisedEnrichedMarkdown, AutomationSpec proposedWorkflow, AuthoringContext context,
        FixtureLifecycleEditPlan approved, string fileName, Action<int>? afterPublish)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(context);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        var transaction = new ProjectWriteTransaction(root);
        using var locked = transaction.Lock();
        transaction.RequireClean();
        CaseEditPlanner.RequireActiveVersion(root, version);
        if (approved.ConflictStatus != "clear")
            throw new AuthoringException("FIXTURE_LIFECYCLE_CONFLICT", approved.ConflictDetail ?? "Resolve selected-scope conflicts before applying.");
        if (approved.SchemaVersion != 1 || !approved.ProjectDirectory.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            approved.Version != version || !approved.FixtureId.Equals(fixtureId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(approved.Scope, scope, StringComparison.Ordinal) || !Scopes.ContainsKey(scope))
            throw new AuthoringException("FIXTURE_LIFECYCLE_PLAN_MISMATCH", "The approved plan does not match the project version, native fixture ID, and selected lifecycle scope.");
        if (approved.ApprovedMarkdownSha256 != Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revisedEnrichedMarkdown))) ||
            approved.ProposedWorkflowSha256 != DigestWorkflow(proposedWorkflow))
            throw new AuthoringException("FIXTURE_LIFECYCLE_PLAN_MISMATCH", "The approved fixture Markdown or proposed workflow changed after planning.");
        var revision = ProjectAppendService.CalculateRevision(root, version);
        if (!string.Equals(revision, approved.BaseRevision, StringComparison.Ordinal))
            throw new AuthoringException("STALE_REVISION", "The project changed after the lifecycle edit was approved. Create a new plan.");

        // Rebuild the complete read-only proposal under the write lock. This rechecks the
        // baseline, selected scope topology, Markdown/workflow associations, pins, and case impact.
        var actual = Plan(root, version, fixtureId, scope, revisedEnrichedMarkdown, proposedWorkflow, context, fileName);
        ControlCaptureBindingResolver.RequireSameApprovalEvidence(approved.SelectedControlCaptures,
            actual.SelectedControlCaptures, "fixture lifecycle edit");
        if (actual.ConflictStatus != "clear")
            throw new AuthoringException("FIXTURE_LIFECYCLE_CONFLICT", actual.ConflictDetail ?? "The selected lifecycle scope now overlaps a live edit.");
        ValidateApproval(approved, actual);

        var parent = Path.GetDirectoryName(root) ?? throw new AuthoringException("PROJECT_INVALID", "The project directory must have a parent for transactional staging.");
        var stage = Path.Combine(parent, ".pixel-fixture-lifecycle-apply-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var entries = new List<ProjectWriteTransaction.Entry>();
            foreach (var write in actual.ProposedWrites.OrderBy(write => PublishOrder(write.Path)).ThenBy(write => write.Path, StringComparer.Ordinal))
            {
                if (write.Operation is not ("add" or "update") || !IsPublishableLifecycleWrite(version, fixtureId, write.Path) ||
                    !actual.ProposedWriteContents.TryGetValue(write.Path, out var encoded))
                    throw new AuthoringException("FIXTURE_LIFECYCLE_WRITE_SCOPE", $"Approved write '{write.Path}' is outside the selected native lifecycle scope or has no staged bytes.");
                var bytes = Convert.FromBase64String(encoded);
                var stagedPath = Path.Combine(stage, write.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                File.WriteAllBytes(stagedPath, bytes);
                var destination = Path.Combine(root, write.Path.Replace('/', Path.DirectorySeparatorChar));
                entries.Add(new(write.Path, ProjectWriteTransaction.HashIfPresent(destination), Convert.ToHexString(SHA256.HashData(bytes))));
            }
            if (entries.Count == 0)
                throw new AuthoringException("FIXTURE_LIFECYCLE_NO_WRITES", "The approved fixture lifecycle edit contains no publishable writes.");
            if (!string.Equals(ProjectAppendService.CalculateRevision(root, version), approved.BaseRevision, StringComparison.Ordinal))
                throw new AuthoringException("STALE_REVISION", "The project changed while the lifecycle edit was staged. Create a new plan.");
            ControlCaptureBindingResolver.RecheckApprovedEvidence(root, version, proposedWorkflow, context,
                approved.SelectedControlCaptures, "fixture lifecycle edit");
            transaction.Publish(stage, version, entries, afterPublish);
            return actual;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
    }

    private static void ValidateApproval(FixtureLifecycleEditPlan approved, FixtureLifecycleEditPlan actual)
    {
        static string Json<T>(T value) => JsonSerializer.Serialize(value, SpecJson.Options);
        static bool SameContents(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right) =>
            left.Count == right.Count && left.OrderBy(item => item.Key, StringComparer.Ordinal)
                .SequenceEqual(right.OrderBy(item => item.Key, StringComparer.Ordinal));

        if (approved.SchemaVersion != actual.SchemaVersion || approved.ProjectDirectory != actual.ProjectDirectory ||
            approved.ProjectId != actual.ProjectId || approved.Version != actual.Version || approved.BaseRevision != actual.BaseRevision ||
            approved.FixtureId != actual.FixtureId || approved.Scope != actual.Scope || approved.ExecutionFrequency != actual.ExecutionFrequency ||
            approved.ApprovedMarkdownSha256 != actual.ApprovedMarkdownSha256 || approved.ProposedWorkflowSha256 != actual.ProposedWorkflowSha256 ||
            !approved.ProposedWrites.SequenceEqual(actual.ProposedWrites) || !SameContents(approved.ProposedWriteContents, actual.ProposedWriteContents) ||
            Json(approved.ProposedChanges) != Json(actual.ProposedChanges) || Json(approved.AffectedCases) != Json(actual.AffectedCases) ||
            Json(approved.OldChecks) != Json(actual.OldChecks) || Json(approved.NewChecks) != Json(actual.NewChecks) ||
            Json(approved.ResolvedControlPins) != Json(actual.ResolvedControlPins) || approved.ConflictStatus != actual.ConflictStatus ||
            !ControlCaptureBindingResolver.SameEvidence(approved.SelectedControlCaptures, actual.SelectedControlCaptures) ||
            approved.ConflictDetail != actual.ConflictDetail || approved.StagedNativeProcessJson != actual.StagedNativeProcessJson ||
            Json(approved.StagedBaseline) != Json(actual.StagedBaseline))
            throw new AuthoringException("FIXTURE_LIFECYCLE_PLAN_MISMATCH", "The approved lifecycle plan, affected cases, pins, baseline, or exact proposed writes differ from the current proposal.");
    }

    private static bool IsPublishableLifecycleWrite(string version, string fixtureId, string path)
    {
        var fixtureRoot = $"{version}/TestCases/{fixtureId}/";
        var specRoot = $"{version}/Specifications/Fixtures/{fixtureId}/";
        if (path == $"{version}/TestCases/{fixtureId}/{fixtureId}.proc" || path == $"{version}/Automation.proc") return true;
        if (path == specRoot + "editable.md" || path == specRoot + "applied.md" || path == specRoot + "lifecycle-baseline.json") return true;
        return path.StartsWith(fixtureRoot, StringComparison.OrdinalIgnoreCase) &&
            !path[fixtureRoot.Length..].Contains('/') && Path.GetExtension(path).Equals(".csx", StringComparison.OrdinalIgnoreCase);
    }

    private static int PublishOrder(string path) =>
        path.EndsWith("/lifecycle-baseline.json", StringComparison.Ordinal) ? 8 :
        path.EndsWith("/editable.md", StringComparison.Ordinal) ? 6 :
        path.EndsWith("/applied.md", StringComparison.Ordinal) ? 7 : 1;

    private static void ValidateWorkflowScope(FixtureSpec fixture, ScopeContract selected)
    {
        if (!string.IsNullOrWhiteSpace(fixture.Initialization) ||
            fixture.OneTimeSetup.Count != 0 && selected.PropertyName != nameof(FixtureSpec.OneTimeSetup) ||
            fixture.Setup.Count != 0 && selected.PropertyName != nameof(FixtureSpec.Setup) ||
            fixture.Teardown.Count != 0 && selected.PropertyName != nameof(FixtureSpec.Teardown) ||
            fixture.OneTimeTeardown.Count != 0 && selected.PropertyName != nameof(FixtureSpec.OneTimeTeardown))
            throw new AuthoringException("FIXTURE_LIFECYCLE_WORKFLOW_SCOPE", "The proposed workflow may populate only the selected lifecycle scope and may not change fixture initialization.");
    }

    private static List<FixtureLifecycleStepChange> BuildChanges(Dictionary<string, MappedStep> prior,
        Dictionary<string, MappedStep> current, string scope, IReadOnlyList<DraftCheck> oldChecks, IReadOnlyList<DraftCheck> newChecks)
    {
        foreach (var old in prior.Values)
        {
            var retagged = current.Values.FirstOrDefault(step => step.Text == old.Text && step.Key != old.Key);
            if (retagged is not null)
                throw new AuthoringException("FIXTURE_LIFECYCLE_STEP_KEY_CHANGED", $"Step '{old.Key}' in '{scope}' appears retagged as '{retagged.Key}'. Preserve stable step keys when editing lifecycle text.");
        }
        var result = new List<FixtureLifecycleStepChange>();
        foreach (var key in prior.Keys.Union(current.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var textChanged = !prior.TryGetValue(key, out var old) || !current.TryGetValue(key, out var next) || old.Text != next.Text;
            var beforeChecks = oldChecks.Where(check => check.StepKey == key).ToArray();
            var afterChecks = newChecks.Where(check => check.StepKey == key).ToArray();
            var checksChanged = !SameChecks(beforeChecks, afterChecks);
            if (!textChanged && !checksChanged) continue;
            var change = !prior.ContainsKey(key) ? "added" : !current.ContainsKey(key) ? "removed" : textChanged ? "rewritten" : "expectation changed";
            if (textChanged && checksChanged) change += "; expectation changed";
            result.Add(new FixtureLifecycleStepChange(key, change,
                textChanged ? prior.GetValueOrDefault(key)?.Text : null,
                textChanged ? current.GetValueOrDefault(key)?.Text : null,
                checksChanged ? beforeChecks : null, checksChanged ? afterChecks : null));
        }
        return result;
    }

    private static void ValidateUnselectedScopes(IReadOnlyList<MappedStep> oldSteps, IReadOnlyList<MappedStep> newSteps,
        MarkdownDraft oldDraft, MarkdownDraft revised, string selectedScope)
    {
        foreach (var scope in Scopes.Keys.Where(scope => scope != selectedScope))
        {
            var old = oldSteps.Where(item => item.Scope == scope).ToArray();
            var next = newSteps.Where(item => item.Scope == scope).ToArray();
            if (!old.Select(item => (item.Key, item.Text)).SequenceEqual(next.Select(item => (item.Key, item.Text))))
                throw new AuthoringException("FIXTURE_LIFECYCLE_OUT_OF_SCOPE_CHANGE", $"The revised fixture changes lifecycle scope '{scope}' outside the selected scope '{selectedScope}'.");
            if (!SameChecks(oldDraft.Checks?.Where(check => ScopeForKey(oldDraft, check.StepKey) == scope).ToArray() ?? [],
                    revised.Checks?.Where(check => ScopeForKey(revised, check.StepKey) == scope).ToArray() ?? []))
                throw new AuthoringException("FIXTURE_LIFECYCLE_OUT_OF_SCOPE_CHANGE", $"The revised fixture changes check expectations outside selected lifecycle scope '{selectedScope}'.");
            if (!BindingDetails(oldDraft).Where(item => item.Scope == scope).SequenceEqual(BindingDetails(revised).Where(item => item.Scope == scope)))
                throw new AuthoringException("FIXTURE_LIFECYCLE_OUT_OF_SCOPE_CHANGE", $"The revised fixture changes controls outside selected lifecycle scope '{selectedScope}'.");
        }
    }

    private static StageResult Stage(string root, string version, string fixtureId, string fixtureKey, string fixtureName,
        ScopeContract selected, AutomationSpec workflow, AuthoringContext context, byte[] liveFixtureProcess,
        string revisedMarkdown, FixtureLifecycleBaseline priorBaseline)
    {
        var scratch = Path.Combine(Path.GetDirectoryName(root)!, ".pixel-fixture-lifecycle-plan-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyProject(root, scratch);
            var fixtureDirectory = Path.Combine(scratch, version, "TestCases", fixtureId);
            var fixtureProc = Path.Combine(fixtureDirectory, fixtureId + ".proc");
            var fixtureMetadata = Path.Combine(fixtureDirectory, fixtureId + ".fixture");
            var serializer = new NativeSerializer();
            var oldMetadataBytes = File.ReadAllBytes(fixtureMetadata);
            var nativeFixtureMetadata = serializer.Deserialize<Pixel.Automation.Core.TestData.TestFixture>(fixtureMetadata);
            var fixtureInitializationPath = Path.Combine(scratch, version, nativeFixtureMetadata.ScriptFile.Replace('/', Path.DirectorySeparatorChar));
            var fixtureInitialization = File.Exists(fixtureInitializationPath) ? File.ReadAllText(fixtureInitializationPath) : "";
            var oldRootProcessBytes = File.ReadAllBytes(Path.Combine(scratch, version, "Automation.proc"));
            var referencesPath = Path.Combine(scratch, version, "References.ref");
            var references = serializer.Deserialize<Pixel.Automation.Core.Models.ProjectReferences>(referencesPath);
            var fixtureOrder = references.Fixtures.ToList();
            references.Fixtures.RemoveAll(id => id.Equals(fixtureId, StringComparison.OrdinalIgnoreCase));
            serializer.Serialize(referencesPath, references);
            RemoveFixtureEntity(Path.Combine(scratch, version, "Automation.proc"), fixtureId);
            var provenancePath = Path.Combine(scratch, version, "Temp", "provenance.json");
            var origins = SpecJson.Read<Dictionary<string, StepOrigin>>(provenancePath);
            var scopeNode = FindScopeNode(JsonNode.Parse(liveFixtureProcess)!, selected.TypeName)
                ?? throw new AuthoringException("FIXTURE_LIFECYCLE_SCOPE_MISSING", $"Native fixture process has no '{selected.TypeName}' scope node.");
            var scopedIds = DescendantIds(scopeNode).ToHashSet(StringComparer.Ordinal);
            foreach (var step in priorBaseline.Scopes.Single(item => item.Scope == selected.MarkdownScope).Steps)
                origins[step.ProvenanceKey] = new StepOrigin(step.NativeComponentId, [], step.ProvenanceScenarioStepKey,
                    Version: version, Scope: selected.NativeScope, FixtureId: fixtureId);
            SpecJson.Write(provenancePath, origins);
            var scripts = ReferencedScriptPaths(scopeNode);
            EnsureScriptsAreScopeOwned(scratch, version, fixtureId, scopedIds, scripts);
            foreach (var script in scripts)
            {
                var path = Path.Combine(scratch, version, script.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path)) File.Delete(path);
            }
            File.Delete(fixtureProc);
            File.Delete(fixtureMetadata);
            var heldFixtureEntries = Path.Combine(scratch, ".fixture-entries-held-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(heldFixtureEntries);
            foreach (var entry in Directory.GetFileSystemEntries(fixtureDirectory))
                FileSystemMove(entry, Path.Combine(heldFixtureEntries, Path.GetFileName(entry)));
            Directory.Delete(fixtureDirectory, recursive: true);

            var scopedWorkflow = Clone(workflow);
            var inputFixture = scopedWorkflow.Fixtures.Single();
            inputFixture.Key = fixtureKey;
            inputFixture.Name = fixtureName;
            inputFixture.Initialization = fixtureInitialization;
            inputFixture.Tests = [];
            scopedWorkflow.DataModels = [];
            scopedWorkflow.DataSources = [];
            scopedWorkflow.Initialization = "";
            scopedWorkflow.Setup = [];
            scopedWorkflow.Teardown = [];
            new ProjectExporter().BuildAppendArtifacts(scopedWorkflow, context, scratch, version, null, allowEmptyFixture: true);
            Directory.CreateDirectory(fixtureDirectory);
            foreach (var heldEntry in Directory.GetFileSystemEntries(heldFixtureEntries))
            {
                var target = Path.Combine(fixtureDirectory, Path.GetFileName(heldEntry));
                if (File.Exists(target))
                {
                    var heldBytes = File.ReadAllBytes(heldEntry);
                    if (!File.ReadAllBytes(target).SequenceEqual(heldBytes))
                        throw new AuthoringException("FIXTURE_LIFECYCLE_OUT_OF_SCOPE_WRITE", $"Staging altered preserved fixture dependency '{Path.GetFileName(heldEntry)}'.");
                    File.Delete(heldEntry);
                }
                else FileSystemMove(heldEntry, target);
            }
            Directory.Delete(heldFixtureEntries, recursive: true);
            var generatedId = fixtureId;
            var generatedProcPath = Path.Combine(scratch, version, "TestCases", generatedId, generatedId + ".proc");
            if (!File.Exists(generatedProcPath))
                throw new AuthoringException("FIXTURE_LIFECYCLE_WORKFLOW_TARGET_MISMATCH", "The proposed workflow stable key does not resolve to the selected native fixture ID.");
            var updatedReferences = serializer.Deserialize<Pixel.Automation.Core.Models.ProjectReferences>(referencesPath);
            updatedReferences.Fixtures.Clear();
            updatedReferences.Fixtures.AddRange(fixtureOrder);
            serializer.Serialize(referencesPath, updatedReferences);
            var generatedJson = JsonNode.Parse(File.ReadAllBytes(generatedProcPath))!;
            var liveJson = JsonNode.Parse(liveFixtureProcess)!;
            var generatedScope = FindScopeNode(generatedJson, selected.TypeName)
                ?? throw new AuthoringException("FIXTURE_LIFECYCLE_STAGE_INVALID", $"Staged native process has no '{selected.TypeName}' scope node.");
            var targetScope = FindScopeNode(liveJson, selected.TypeName)!;
            CopyScopeContents(targetScope, generatedScope);
            var stagedProcess = liveJson.ToJsonString(SpecJson.Options);
            File.WriteAllText(fixtureProc, stagedProcess);
            File.WriteAllBytes(fixtureMetadata, oldMetadataBytes);

            var rootJson = JsonNode.Parse(oldRootProcessBytes)!;
            var scratchRootJson = JsonNode.Parse(File.ReadAllBytes(Path.Combine(scratch, version, "Automation.proc")))!;
            var oldFixtureRoot = FindFixtureEntity(rootJson, fixtureId);
            var generatedFixtureRoot = FindFixtureEntity(scratchRootJson, fixtureId);
            if (oldFixtureRoot is not null && generatedFixtureRoot is not null)
            {
                var oldRootScope = FindScopeNode(oldFixtureRoot, selected.TypeName);
                var generatedRootScope = FindScopeNode(generatedFixtureRoot, selected.TypeName);
                if (oldRootScope is not null && generatedRootScope is not null) CopyScopeContents(oldRootScope, generatedRootScope);
                File.WriteAllText(Path.Combine(scratch, version, "Automation.proc"), rootJson.ToJsonString(SpecJson.Options));
            }

            var docRoot = Path.Combine(scratch, version, "Specifications", "Fixtures", fixtureId);
            var appliedPath = Path.Combine(docRoot, "applied.md");
            var editablePath = Path.Combine(docRoot, "editable.md");
            File.WriteAllText(appliedPath, revisedMarkdown);
            File.WriteAllText(editablePath, revisedMarkdown);
            var stagedGraph = IndexComponents(JsonDocument.Parse(File.ReadAllBytes(fixtureProc)).RootElement);
            var priorScope = priorBaseline.Scopes.Single(item => item.Scope == selected.MarkdownScope);
            var savedByKey = priorScope.Steps.ToDictionary(step => step.SpecStepKey, StringComparer.Ordinal);
            var revisedScopeSteps = new List<FixtureLifecycleBaselineStep>();
            foreach (var mapped in MappedSteps(MarkdownDraftReader.ReadEnriched(revisedMarkdown)).Where(item => item.Scope == selected.MarkdownScope))
            {
                if (!savedByKey.TryGetValue(mapped.Key, out var saved) || !stagedGraph.TryGetValue(saved.NativeComponentId, out var component))
                    throw new AuthoringException("FIXTURE_LIFECYCLE_OWNERSHIP_UNAVAILABLE", $"Selected scope '{selected.MarkdownScope}', step '{mapped.Key}' has no stable native component owner in the staged workflow.");
                revisedScopeSteps.Add(saved with
                {
                    ComponentOrder = revisedScopeSteps.Count,
                    NativeComponentType = component.Type,
                    ParentComponentId = component.ParentId,
                    ParentSlotName = component.Slot,
                    NativeOrder = component.Order,
                    NativeContentJson = component.Json
                });
            }
            var stagedBaseline = priorBaseline with
            {
                AppliedMarkdownSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revisedMarkdown))),
                Scopes = priorBaseline.Scopes.Select(item => item.Scope == selected.MarkdownScope
                    ? item with { Steps = revisedScopeSteps } : item).ToList()
            };
            SpecJson.Write(Path.Combine(docRoot, "lifecycle-baseline.json"), stagedBaseline);
            var stagedInspection = new ProjectInspectionService().Inspect(scratch, version);
            var baselineRead = new SpecificationStore().ReadFixtureLifecycleBaseline(scratch, version, fixtureId);
            if (baselineRead.Status != FixtureLifecycleBaselineStatus.Available || baselineRead.Baseline is null)
                throw new AuthoringException("FIXTURE_LIFECYCLE_STAGE_BASELINE_INVALID", "The merged staged fixture baseline could not be read back.");
            NativeProjectVerifier.VerifyVersion(scratch, version, context);
            var stagedWrites = ChangedFiles(root, scratch)
                .Where(change => IsPublishableLifecycleWrite(version, fixtureId, change.Path)).ToArray();
            var stagedContents = stagedWrites.ToDictionary(change => change.Path,
                change => Convert.ToBase64String(File.ReadAllBytes(Path.Combine(scratch, change.Path.Replace('/', Path.DirectorySeparatorChar)))),
                StringComparer.Ordinal);
            return new StageResult(stagedProcess, baselineRead.Baseline, stagedInspection, stagedWrites, stagedContents, []);
        }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
    }

    private static List<string> FindLiveConflicts(FixtureLifecycleBaselineScope scope,
        IReadOnlyDictionary<string, ComponentInfo> graph, JsonNode process, string scopeType)
    {
        var conflicts = new List<string>();
        var scopeNode = FindScopeNode(process, scopeType);
        if (scopeNode is null)
        {
            conflicts.Add($"Scope '{scope.Scope}': native scope '{scopeType}' is missing from the live fixture process.");
            return conflicts;
        }
        var scopeId = scopeNode["Id"]?.GetValue<string>();
        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in scope.Steps)
        {
            if (!graph.TryGetValue(step.NativeComponentId, out var live))
            { conflicts.Add($"Scope '{scope.Scope}', step '{step.SpecStepKey}': saved native component '{step.NativeComponentId}' is missing."); continue; }
            expected.Add(step.NativeComponentId);
            using (var saved = JsonDocument.Parse(step.NativeContentJson))
                foreach (var nestedId in DescendantIds(JsonNode.Parse(saved.RootElement.GetRawText())!)) expected.Add(nestedId);
            var ancestor = live.ParentId;
            while (ancestor is not null)
            {
                expected.Add(ancestor);
                if (string.Equals(ancestor, scopeId, StringComparison.Ordinal)) break;
                ancestor = graph.TryGetValue(ancestor, out var parent) ? parent.ParentId : null;
            }
            using var oldJson = JsonDocument.Parse(step.NativeContentJson);
            using var currentJson = JsonDocument.Parse(live.Json);
            if (!JsonElement.DeepEquals(oldJson.RootElement, currentJson.RootElement) ||
                live.ParentId != step.ParentComponentId || live.Slot != step.ParentSlotName || live.Order != step.NativeOrder)
                conflicts.Add($"Scope '{scope.Scope}', step '{step.SpecStepKey}': live native content, parent, slot, or execution order differs from the saved baseline.");
        }
        foreach (var componentId in DescendantIds(scopeNode).Where(id => id != scopeId && !expected.Contains(id)))
        {
            if (!graph.TryGetValue(componentId, out var added)) continue;
            var affectedStep = scope.Steps
                .Select(step => (step.SpecStepKey, Distance: DistanceToAncestor(added, step.NativeComponentId, graph)))
                .Where(item => item.Distance >= 0)
                .OrderBy(item => item.Distance)
                .Select(item => item.SpecStepKey)
                .FirstOrDefault();
            conflicts.Add(affectedStep is null
                ? $"Scope '{scope.Scope}', affected component '{componentId}' ('{added.Name ?? added.Type}'): an unmapped native component was added inside the selected lifecycle scope."
                : $"Scope '{scope.Scope}', affected step '{affectedStep}', component '{componentId}' ('{added.Name ?? added.Type}'): an unmapped native component was added inside the selected lifecycle scope.");
        }
        return conflicts;

        static int DistanceToAncestor(ComponentInfo component, string candidateId, IReadOnlyDictionary<string, ComponentInfo> components)
        {
            var current = component.ParentId;
            var distance = 1;
            while (current is not null)
            {
                if (current == candidateId) return distance;
                current = components.TryGetValue(current, out var parent) ? parent.ParentId : null;
                distance++;
            }
            return -1;
        }
    }

    private static string? ScopeForKey(MarkdownDraft draft, string key) => MappedSteps(draft).SingleOrDefault(item => item.Key == key)?.Scope;
    private static IReadOnlyList<MappedStep> MappedSteps(MarkdownDraft draft)
    {
        var result = new List<MappedStep>();
        var steps = draft.Steps.GroupBy(step => Scope(step), StringComparer.Ordinal);
        foreach (var group in steps)
        {
            var ordered = group.ToArray();
            for (var index = 0; index < ordered.Length; index++)
            {
                var association = draft.Associations?.SingleOrDefault(item => item.Scope == group.Key && item.DisplayNumber == index + 1)
                    ?? throw new AuthoringException("FIXTURE_LIFECYCLE_STEP_KEY_REQUIRED", $"Lifecycle step at line {ordered[index].SourceLine} has no stable key in scope '{group.Key}'.");
                result.Add(new(group.Key, association.Key, ordered[index].Text, index + 1));
            }
        }
        if (result.GroupBy(item => item.Key, StringComparer.Ordinal).Any(group => group.Count() != 1))
            throw new AuthoringException("FIXTURE_LIFECYCLE_STEP_KEY_AMBIGUOUS", "Lifecycle stable step keys must be unique across the fixture.");
        return result;
    }

    private static string Scope(DraftStep step) => step.LifecycleScope switch
    { FixtureLifecycleScope.SetupOnce => "setup once", FixtureLifecycleScope.SetupPerRow => "setup for each data row", FixtureLifecycleScope.TeardownPerRow => "teardown for each data row", FixtureLifecycleScope.TeardownOnce => "teardown once", _ => "" };

    private static string? ScopeForKey(MarkdownDraft draft, string key, bool _) => ScopeForKey(draft, key);
    private static bool SameChecks(IReadOnlyList<DraftCheck> left, IReadOnlyList<DraftCheck> right) =>
        left.Count == right.Count && left.Zip(right).All(pair => pair.First.Key == pair.Second.Key && pair.First.StepKey == pair.Second.StepKey &&
            pair.First.Observable == pair.Second.Observable && pair.First.Comparison == pair.Second.Comparison && pair.First.ExpectedKind == pair.Second.ExpectedKind &&
            pair.First.RowField == pair.Second.RowField && (pair.First.Literal is null ? pair.Second.Literal is null : pair.Second.Literal is not null && JsonElement.DeepEquals(pair.First.Literal.Value, pair.Second.Literal.Value)));

    private static IEnumerable<(string StepKey, string ApplicationId, string ControlId)> BindingTuples(MarkdownDraft draft) =>
        (draft.Applications ?? []).SelectMany(app => app.Controls.SelectMany(binding => binding.UsedByStepKeys.Select(key =>
            (key, app.NativeApplicationId.ToUpperInvariant(), binding.NativeControlId.ToUpperInvariant()))));

    private static IEnumerable<(string Scope, string StepKey, string ApplicationId, string ControlId, string LogicalKey, string Label)> BindingDetails(MarkdownDraft draft)
    {
        var keys = MappedSteps(draft).ToDictionary(item => item.Key, item => item.Scope, StringComparer.Ordinal);
        return (draft.Applications ?? []).SelectMany(app => app.Controls.SelectMany(binding => binding.UsedByStepKeys.Select(key =>
            (keys.GetValueOrDefault(key) ?? "", key, app.NativeApplicationId.ToUpperInvariant(), binding.NativeControlId.ToUpperInvariant(), binding.LogicalKey, binding.Label))));
    }

    private static HashSet<(string StepKey, string ApplicationId, string ControlId)> WorkflowBindingTuples(IEnumerable<StepSpec> steps, AuthoringContext context)
    {
        var result = new HashSet<(string, string, string)>();
        foreach (var step in steps)
        {
            void Add(string alias) { var control = context.Control(alias); result.Add((StableKey(step), control.ApplicationId.ToUpperInvariant(), control.Id.ToUpperInvariant())); }
            if (step.Control is not null) Add(step.Control);
            foreach (var path in step.ControlPath) Add(path.Resource);
        }
        return result;
    }

    private static IReadOnlyList<ResolvedAttachmentControlPin> ResolvePins(HashSet<(string StepKey, string ApplicationId, string ControlId)> bindings,
        MarkdownDraft draft, AuthoringContext context, ProjectInspection live, ProjectInspection staged)
    {
        var result = new List<ResolvedAttachmentControlPin>();
        foreach (var binding in bindings.OrderBy(item => item.ApplicationId, StringComparer.Ordinal).ThenBy(item => item.ControlId, StringComparer.Ordinal))
        {
            var existing = live.ControlPins.SingleOrDefault(pin => pin.ApplicationId.Equals(binding.ApplicationId, StringComparison.OrdinalIgnoreCase) && pin.ControlId.Equals(binding.ControlId, StringComparison.OrdinalIgnoreCase))?.Version;
            var proposed = staged.ControlPins.SingleOrDefault(pin => pin.ApplicationId.Equals(binding.ApplicationId, StringComparison.OrdinalIgnoreCase) && pin.ControlId.Equals(binding.ControlId, StringComparison.OrdinalIgnoreCase))?.Version;
            if (proposed is null) throw new AuthoringException("FIXTURE_LIFECYCLE_PIN_MISSING", $"Staged workflow has no central pin for control '{binding.ControlId}'.");
            var contextControl = context.Controls.SingleOrDefault(item => item.ApplicationId.Equals(binding.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                item.Id.Equals(binding.ControlId, StringComparison.OrdinalIgnoreCase) && item.Version.Equals(proposed, StringComparison.OrdinalIgnoreCase));
            if (contextControl is null) throw new AuthoringException("FIXTURE_LIFECYCLE_BINDING_MISMATCH", $"No catalog control matches '{binding.ControlId}' at proposed pin '{proposed}'.");
            result.Add(new(contextControl.Alias, contextControl.Name, binding.ApplicationId, binding.ControlId, existing, proposed,
                existing == proposed ? "existing" : existing is null ? "add" : "update"));
        }
        return result;
    }

    private static StepSpec[] Steps(FixtureSpec fixture, string property) => property switch
    { nameof(FixtureSpec.OneTimeSetup) => fixture.OneTimeSetup.ToArray(), nameof(FixtureSpec.Setup) => fixture.Setup.ToArray(), nameof(FixtureSpec.Teardown) => fixture.Teardown.ToArray(), _ => fixture.OneTimeTeardown.ToArray() };
    private static IEnumerable<StepSpec> Flatten(IEnumerable<StepSpec> items) { foreach (var item in items) { yield return item; foreach (var child in Flatten(item.Slots.Values.SelectMany(list => list))) yield return child; } }
    private static string StableKey(StepSpec step) => string.IsNullOrWhiteSpace(step.ScenarioStepKey) ? step.Key : step.ScenarioStepKey;
    private static bool IsSequence(StepSpec step) => step.Component == typeof(Pixel.Automation.Core.Components.Sequences.SequenceEntity).FullName;
    private static string WorkflowType(JsonElement node) => new[] { "$type", "Type", "ComponentType", "TypeName" }.Select(key => node.TryGetProperty(key, out var item) ? item.GetString() : null).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
    private static Dictionary<string, ComponentInfo> IndexComponents(JsonElement root)
    {
        var result = new Dictionary<string, ComponentInfo>(StringComparer.Ordinal);
        Visit(root, null, null, 0); return result;
        void Visit(JsonElement node, string? parent, string? slot, int order)
        {
            if (node.ValueKind != JsonValueKind.Object) return;
            var type = WorkflowType(node); var id = node.TryGetProperty("Id", out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            var nativeOrder = node.TryGetProperty("ProcessOrder", out var po) && po.TryGetInt32(out var value) ? value : order;
            var childSlot = type.Contains("PlaceHolderEntity", StringComparison.Ordinal) && node.TryGetProperty("Name", out var name) ? name.GetString() : slot;
            var nativeName = node.TryGetProperty("Name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String ? nameElement.GetString() : null;
            if (id is not null) { result[id] = new(id, node.GetRawText(), parent, slot, nativeOrder, type, nativeName); parent = id; }
            foreach (var property in node.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Array) { var index = 0; foreach (var child in property.Value.EnumerateArray()) Visit(child, parent, childSlot is not null && property.Name == "Components" ? childSlot : property.Name, index++); }
                else if (property.Value.ValueKind == JsonValueKind.Object) Visit(property.Value, parent, childSlot is not null && property.Name == "Components" ? childSlot : property.Name, 0);
            }
        }
    }

    private static JsonNode? FindScopeNode(JsonNode node, string typeName)
    {
        if (node is JsonObject obj)
        {
            var type = obj["$type"]?.GetValue<string>() ?? "";
            var nativeTypeName = type.Split(',')[0].Split('.').Last().Trim();
            if (string.Equals(nativeTypeName, typeName, StringComparison.Ordinal)) return obj;
            foreach (var child in obj.Select(pair => pair.Value)) if (child is not null && FindScopeNode(child, typeName) is { } found) return found;
        }
        else if (node is JsonArray array) foreach (var child in array) if (child is not null && FindScopeNode(child, typeName) is { } found) return found;
        return null;
    }

    private static void CopyScopeContents(JsonNode target, JsonNode source)
    {
        var targetObj = (JsonObject)target; var sourceObj = (JsonObject)source;
        foreach (var key in new[] { "Components", "Entities" }) targetObj[key] = sourceObj[key]?.DeepClone() ?? new JsonArray();
    }

    private static JsonNode? FindFixtureEntity(JsonNode node, string fixtureId)
    {
        if (node is JsonObject obj)
        {
            if (obj["Tag"]?.GetValue<string>()?.Equals(fixtureId, StringComparison.OrdinalIgnoreCase) == true) return obj;
            foreach (var child in obj.Select(pair => pair.Value)) if (child is not null && FindFixtureEntity(child, fixtureId) is { } found) return found;
        }
        else if (node is JsonArray array) foreach (var child in array) if (child is not null && FindFixtureEntity(child, fixtureId) is { } found) return found;
        return null;
    }

    private static void RemoveFixtureEntity(string path, string fixtureId)
    {
        var root = JsonNode.Parse(File.ReadAllBytes(path))!;
        bool Remove(JsonNode? node)
        {
            if (node is JsonObject obj)
                foreach (var pair in obj.ToArray())
                    if (pair.Value is JsonArray array)
                    {
                        for (var i = array.Count - 1; i >= 0; i--)
                            if (array[i] is JsonObject child && child["Tag"]?.GetValue<string>()?.Equals(fixtureId, StringComparison.OrdinalIgnoreCase) == true) array.RemoveAt(i);
                            else Remove(array[i]);
                    }
                    else Remove(pair.Value);
            return false;
        }
        Remove(root); File.WriteAllText(path, root.ToJsonString(SpecJson.Options));
    }

    private static IEnumerable<string> DescendantIds(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            if (obj["Id"] is JsonValue id && id.TryGetValue<string>(out var value)) yield return value;
            foreach (var child in obj.Select(pair => pair.Value).Where(child => child is not null).Cast<JsonNode>()) foreach (var nested in DescendantIds(child)) yield return nested;
        }
        else if (node is JsonArray array) foreach (var child in array.Where(child => child is not null).Cast<JsonNode>()) foreach (var nested in DescendantIds(child)) yield return nested;
    }

    private static List<string> ReferencedScriptPaths(JsonNode node)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        void Visit(JsonNode? item)
        {
            if (item is JsonObject obj) foreach (var pair in obj)
            { if (pair.Key.Equals("ScriptFile", StringComparison.OrdinalIgnoreCase) && pair.Value is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)) result.Add(text.Replace('\\', '/')); else Visit(pair.Value); }
            else if (item is JsonArray array) foreach (var child in array) Visit(child);
        }
        Visit(node); return result.ToList();
    }

    private static void EnsureScriptsAreScopeOwned(string project, string version, string fixtureId, HashSet<string> scopeIds, IReadOnlyList<string> scripts)
    {
        // A fixture lifecycle script cannot be replaced if a sibling workflow or case also references it.
        foreach (var script in scripts)
        {
            if (Path.IsPathRooted(script) || script.Split('/').Any(part => part is ".." or "." or ""))
                throw new AuthoringException("FIXTURE_LIFECYCLE_SCRIPT_INVALID", $"Native lifecycle script path '{script}' is not version-relative.");
            foreach (var process in Directory.GetFiles(Path.Combine(project, version, "TestCases"), "*.proc", SearchOption.AllDirectories))
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(process));
                var ids = IndexComponents(document.RootElement);
                foreach (var component in ids.Values)
                {
                    using var node = JsonDocument.Parse(component.Json);
                    if (node.RootElement.TryGetProperty("ScriptFile", out var value) && value.ValueKind == JsonValueKind.String &&
                        string.Equals(value.GetString()?.Replace('\\', '/'), script, StringComparison.Ordinal) && !scopeIds.Contains(component.Id))
                        throw new AuthoringException("FIXTURE_LIFECYCLE_SHARED_SCRIPT", $"Script '{script}' is referenced outside selected fixture lifecycle scope; the proposal cannot replace a shared dependency.");
                }
            }
        }
    }

    private static AutomationSpec Clone(AutomationSpec input) => JsonSerializer.Deserialize<AutomationSpec>(
        JsonSerializer.SerializeToUtf8Bytes(input, SpecJson.Options), SpecJson.Options)!;
    private static string DigestWorkflow(AutomationSpec workflow) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(workflow, SpecJson.Options)));
    private static void CopyProject(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos()) Copy(entry, destination, true);
        static void Copy(FileSystemInfo item, string root, bool rootChild)
        {
            if (rootChild && item.Name.Equals(ProjectWriteTransaction.LockName, StringComparison.OrdinalIgnoreCase)) return;
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Project path '{item.FullName}' is a link or junction.");
            var target = Path.Combine(root, item.Name);
            if ((item.Attributes & FileAttributes.Directory) != 0) { Directory.CreateDirectory(target); foreach (var child in new DirectoryInfo(item.FullName).EnumerateFileSystemInfos()) Copy(child, target, false); }
            else File.Copy(item.FullName, target);
        }
    }

    private static void FileSystemMove(string source, string destination)
    {
        if (Directory.Exists(source)) Directory.Move(source, destination);
        else File.Move(source, destination);
    }

    private static List<AppendFileChange> ChangedFiles(string before, string after)
    {
        static Dictionary<string, string> Hashes(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(root, path).Equals(ProjectWriteTransaction.LockName, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(path => Path.GetRelativePath(root, path).Replace('\\', '/'), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparer.OrdinalIgnoreCase);
        var left = Hashes(before); var right = Hashes(after); var result = new List<AppendFileChange>();
        foreach (var item in right) if (!left.TryGetValue(item.Key, out var hash) || hash != item.Value) result.Add(new(item.Key, left.ContainsKey(item.Key) ? "update" : "add"));
        return result.OrderBy(item => item.Path, StringComparer.Ordinal).ToList();
    }

    private static string TypeOf(JsonElement item) => new[] { "$type", "Type", "ComponentType", "TypeName" }.Select(key => item.TryGetProperty(key, out var value) ? value.GetString() : null).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) ?? "";
    private sealed record ScopeContract(string MarkdownScope, string NativeScope, string Frequency, string PropertyName, string TypeName);
    private sealed record MappedStep(string Scope, string Key, string Text, int Order);
    private sealed record ComponentInfo(string Id, string Json, string? ParentId, string? Slot, int Order, string Type, string? Name);
    private sealed record StageResult(string ProcessJson, FixtureLifecycleBaseline Baseline, ProjectInspection Inspection,
        IReadOnlyList<AppendFileChange> Writes, IReadOnlyDictionary<string, string> WriteContents,
        IReadOnlyList<string> TopologyConflicts);
}
