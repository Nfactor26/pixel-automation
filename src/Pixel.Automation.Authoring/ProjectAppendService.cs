using System.Security.Cryptography;
using System.Text.Json;
using Pixel.Automation.Core.Models;
using NativeSerializer = Pixel.Automation.Authoring.InstallationAwareNativeSerializer;

namespace Pixel.Automation.Authoring;

public sealed record AppendFileChange(string Path, string Operation);

public sealed record ProjectAppendPlan(
    int SchemaVersion, string ProjectDirectory, string ProjectId, string Version,
    string? ExistingFixtureId, string BaseRevision, string RequestHash,
    IReadOnlyList<AppendFileChange> Changes, string? CaseKey = null, string? TestId = null,
    IReadOnlyList<ScenarioEditSpec>? ScenarioEdits = null, bool ScenarioReviewRequired = false,
    bool ScenarioBaselineUnavailable = false, bool ScenarioBaselineAcknowledged = false,
    bool ScenarioBaselineEvidenceSupplied = false, IReadOnlyList<string>? RemovedScenarioCheckKeys = null,
    IReadOnlyList<string>? AddedScenarioCheckKeys = null,
    IReadOnlyList<ControlCaptureEvidence>? SelectedControlCaptures = null);

internal sealed record AuthoringCaseBinding(string FixtureId, string TestId, string RequestHash, string AppliedBase,
    string NativeRevision, List<ScenarioCheck>? ScenarioChecks = null,
    List<ScenarioEditSpec>? AppliedScenarioEdits = null, bool AppliedScenarioReviewRequired = false,
    bool AppliedScenarioBaselineUnavailable = false, bool AppliedScenarioBaselineAcknowledged = false,
    bool AppliedScenarioBaselineEvidenceSupplied = false, string? AppliedChangesDigest = null,
    List<string>? AppliedRemovedScenarioCheckKeys = null, List<string>? AppliedAddedScenarioCheckKeys = null);

/// <summary>Stages and verifies native project changes before publication.</summary>
public sealed class ProjectAppendService
{
    private const string CaseStore = ".pixel-authoring-cases.json";
    private const string LegacyMetadataMigrated = ".pixel-authoring-metadata-migrated";
    public ProjectAppendPlan Plan(string projectDirectory, string version, string? existingFixtureId,
        AutomationSpec spec, AuthoringContext context) =>
        Stage(projectDirectory, version, existingFixtureId, spec, context, null);

    internal ProjectAppendPlan PlanCase(string projectDirectory, string version, string fixtureId,
        AutomationSpec spec, AuthoringContext context, IReadOnlyDictionary<string, string> existingDataSourceIds,
        Action<string>? stagedProjectObserver = null) =>
        Stage(projectDirectory, version, fixtureId, spec, context, null, existingDataSourceIds: existingDataSourceIds,
            stagedProjectObserver: stagedProjectObserver);

    internal ProjectAppendPlan PlanAttachCase(string projectDirectory, string version, string fixtureId, string testId,
        string caseKey, AutomationSpec spec, AuthoringContext context,
        IReadOnlyDictionary<string, string> existingDataSourceIds, Action<string>? stagedProjectObserver = null) =>
        Stage(projectDirectory, version, fixtureId, spec, context, null, caseKey: caseKey, testId: testId,
            existingDataSourceIds: existingDataSourceIds, stagedProjectObserver: stagedProjectObserver);

    internal ProjectAppendPlan PlanEmptyFixture(string projectDirectory, string version,
        AutomationSpec spec, AuthoringContext context) =>
        Stage(projectDirectory, version, null, spec, context, null, allowEmptyFixture: true);

    internal ProjectAppendPlan ApplyEmptyFixture(string projectDirectory, string version,
        AutomationSpec spec, AuthoringContext context, ProjectAppendPlan approved,
        IReadOnlyDictionary<string, string> markdownFiles, Action<int>? afterPublish = null,
        Action<string, string>? captureFixtureBaseline = null) =>
        Stage(projectDirectory, version, null, spec, context, approved, allowEmptyFixture: true,
            additionalWrites: markdownFiles, afterPublish: afterPublish, captureFixtureBaseline: captureFixtureBaseline);

    internal ProjectAppendPlan ApplyCase(string projectDirectory, string version, string fixtureId,
        AutomationSpec spec, AuthoringContext context, ProjectAppendPlan approved,
        IReadOnlyDictionary<string, string> existingDataSourceIds,
        IReadOnlyDictionary<string, string> markdownFiles, Action<int>? afterPublish = null,
        Action<string, string>? captureBaseline = null,
        Action<ProjectAppendPlan>? validateApproval = null) =>
        Stage(projectDirectory, version, fixtureId, spec, context, approved, allowEmptyFixture: false,
            additionalWrites: markdownFiles, afterPublish: afterPublish,
            existingDataSourceIds: existingDataSourceIds, validateApproval: validateApproval, captureBaseline: captureBaseline);

    internal ProjectAppendPlan ApplyAttachCase(string projectDirectory, string version, string fixtureId, string testId,
        string caseKey, AutomationSpec spec, AuthoringContext context, ProjectAppendPlan approved,
        IReadOnlyDictionary<string, string> existingDataSourceIds, IReadOnlyDictionary<string, string> markdownFiles,
        Action<int>? afterPublish, Action<string> validateExistingCase, Action<ProjectAppendPlan> validateApproval,
        Action<string, string>? captureBaseline = null) =>
        Stage(projectDirectory, version, fixtureId, spec, context, approved, caseKey: caseKey, testId: testId, additionalWrites: markdownFiles,
            afterPublish: afterPublish, existingDataSourceIds: existingDataSourceIds,
            validateExistingCase: validateExistingCase, validateApproval: validateApproval, allowAdditionalUpdates: true, captureBaseline: captureBaseline);

    public ProjectAppendPlan Apply(string projectDirectory, string version, string? existingFixtureId,
        AutomationSpec spec, AuthoringContext context, ProjectAppendPlan approved) =>
        Stage(projectDirectory, version, existingFixtureId, spec, context, approved);

    public ProjectAppendPlan PlanUpdate(string projectDirectory, string version, string? fixtureId, string? testId,
        AutomationSpec spec, AuthoringContext context) =>
        Stage(projectDirectory, version, fixtureId, spec, context, null, UpdateCaseKey(spec), testId);

    public ProjectAppendPlan ApplyUpdate(string projectDirectory, string version, string? fixtureId, string? testId,
        AutomationSpec spec, AuthoringContext context, ProjectAppendPlan approved) =>
        Stage(projectDirectory, version, fixtureId, spec, context, approved, UpdateCaseKey(spec), testId);

    public int Recover(string projectDirectory)
    {
        var project = Path.GetFullPath(projectDirectory);
        ApplicationAuthoringService.ValidateNoLinks(project);
        if (!Directory.Exists(project) || Directory.GetFiles(project, "*.atm").Length != 1)
            throw new AuthoringException("PROJECT_INVALID", $"Expected one native .atm file in '{project}'.");
        var transaction = new ProjectWriteTransaction(project);
        using var locked = transaction.Lock();
        return transaction.Recover();
    }

    // Keep inspection and planning on the same content revision contract. This is
    // the digest of the exact native snapshot used by Stage when producing
    // ProjectAppendPlan.BaseRevision; approval and receipt digests remain separate.
    internal static string CalculateRevision(string projectDirectory, string version)
    {
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        ApplicationAuthoringService.ValidateNoLinks(project);
        if (!Directory.Exists(project))
            throw new AuthoringException("PROJECT_NOT_FOUND", $"Project directory '{project}' does not exist.");
        if (!Version.TryParse(version, out var nativeVersion) || nativeVersion.ToString() != version ||
            !Directory.Exists(Path.Combine(project, version)))
            throw new AuthoringException("VERSION_NOT_FOUND", $"Project version '{version}' was not found.");
        var projectFiles = Directory.GetFiles(project, "*.atm", SearchOption.TopDirectoryOnly);
        if (projectFiles.Length != 1)
            throw new AuthoringException("PROJECT_INVALID", $"Expected one native .atm file in '{project}'.");
        return Digest(Snapshot(project, version, Path.GetFileName(projectFiles[0])));
    }

    private static string UpdateCaseKey(AutomationSpec spec)
    {
        if (spec.Fixtures is not { Count: 1 } || spec.Fixtures[0]?.Tests is not { Count: 1 } ||
            string.IsNullOrWhiteSpace(spec.Fixtures[0].Tests[0]?.Key))
            throw new AuthoringException("UPDATE_SHAPE", "A case update requires one fixture and one test with its stable case key.");
        return spec.Fixtures[0].Tests[0].Key;
    }

    private static ProjectAppendPlan Stage(string projectDirectory, string version, string? existingFixtureId,
        AutomationSpec spec, AuthoringContext context, ProjectAppendPlan? approved,
        string? caseKey = null, string? testId = null, bool allowEmptyFixture = false,
        IReadOnlyDictionary<string, string>? additionalWrites = null, Action<int>? afterPublish = null,
        IReadOnlyDictionary<string, string>? existingDataSourceIds = null,
        Action<string>? stagedProjectObserver = null,
        Action<ProjectAppendPlan>? validateApproval = null,
        Action<string>? validateExistingCase = null,
        bool allowAdditionalUpdates = false,
        Action<string, string>? captureBaseline = null,
        Action<string, string>? captureFixtureBaseline = null)
    {
        var originalWorkflow = spec;
        var originalContext = context;
        if (spec.ScenarioEdits.Any(edit => edit is null || string.IsNullOrWhiteSpace(edit.ScenarioCheckKey) ||
                edit.Field is not ("expected" or "comparison") || edit.CurrentValue.ValueKind == JsonValueKind.Undefined ||
                edit.ProposedValue.ValueKind == JsonValueKind.Undefined || string.IsNullOrWhiteSpace(edit.Reason)))
            throw new AuthoringException("SCENARIO_EDIT_INVALID", "Scenario edits must identify a check, use field 'expected' or 'comparison', provide current and proposed values, and explain the change.", property: "scenarioEdits");
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        ApplicationAuthoringService.ValidateNoLinks(project);
        if (!Version.TryParse(version, out var nativeVersion) || nativeVersion.ToString() != version)
            throw new AuthoringException("VERSION_INVALID", "Specify the native project version exactly as shown in the project.");
        if (existingFixtureId != null && !Guid.TryParseExact(existingFixtureId, "D", out _))
            throw new AuthoringException("FIXTURE_ID_INVALID", "Specify the existing fixture's native ID in GUID form.");
        if (!Directory.Exists(project))
            throw new AuthoringException("PROJECT_NOT_FOUND", $"Project directory '{project}' does not exist.");
        var transaction = new ProjectWriteTransaction(project);
        using var locked = transaction.Lock();
        transaction.RequireClean();
        var projectFiles = Directory.GetFiles(project, "*.atm");
        if (projectFiles.Length != 1)
            throw new AuthoringException("PROJECT_INVALID", $"Expected one native .atm file in '{project}'.");
        var projectFile = projectFiles[0];
        ApplicationAuthoringService.ValidateNoLinks(projectFile);
        var metadata = new NativeSerializer().Deserialize<AutomationProject>(projectFile);
        if (!Guid.TryParseExact(metadata.ProjectId, "D", out _) ||
            !string.Equals(metadata.ProjectId, Path.GetFileNameWithoutExtension(projectFile), StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("PROJECT_INVALID", "The native project ID must match its .atm filename.");
        var versionInfo = metadata.AvailableVersions.SingleOrDefault(item => item.Version == nativeVersion);
        if (versionInfo == null || !Directory.Exists(Path.Combine(project, version)))
            throw new AuthoringException("VERSION_NOT_FOUND", $"Project '{metadata.ProjectId}' has no local version '{version}'.");
        if (!versionInfo.IsActive)
            throw new AuthoringException("VERSION_READ_ONLY", $"Project version '{version}' is published and cannot be edited.");
        var controlResolution = ControlCaptureBindingResolver.Resolve(project, version, spec, context);
        spec = controlResolution.Specification;
        context = controlResolution.Context;
        var projectFileName = Path.GetFileName(projectFile);
        var before = Snapshot(project, version, projectFileName);
        var revision = Digest(before);
        var requestHash = RequestDigest(spec, context, controlResolution.Evidence);
        var caseStore = $"{version}/Temp/{CaseStore}";
        Dictionary<string, AuthoringCaseBinding>? bindings = null;
        AuthoringCaseBinding? current = null;
        if (caseKey != null)
        {
            bindings = ReadBindings(project, caseStore);
            bindings.TryGetValue(caseKey, out current);
            (existingFixtureId, testId) = ResolveCase(bindings, caseKey, current, existingFixtureId, testId);
        }
        var replayingPriorApproval = approved != null && current != null && current.RequestHash == requestHash &&
            current.NativeRevision == NativeRevision(before, caseStore);
        if (approved != null && replayingPriorApproval)
            RequireReplayCaptureEvidence(approved.SelectedControlCaptures, controlResolution.Evidence);
        else if (approved != null)
            ControlCaptureBindingResolver.RequireSameApprovalEvidence(approved.SelectedControlCaptures,
                controlResolution.Evidence, "project update");
        if (approved != null && (approved.SchemaVersion != 1 || approved.ProjectId != metadata.ProjectId ||
            !string.Equals(approved.ProjectDirectory, project, StringComparison.OrdinalIgnoreCase) ||
            approved.Version != version || approved.ExistingFixtureId != existingFixtureId ||
            approved.CaseKey != caseKey || approved.TestId != testId || approved.RequestHash != requestHash))
            throw new AuthoringException("PROJECT_PLAN_MISMATCH", "The plan does not match this request or project target.");
        // A successful apply advances the structured baseline. Recognize an exact
        // replay against its persisted receipt before deriving edits from that new
        // baseline; the receipt is the authority for the original approval.
        var alreadyApplied = current != null && current.RequestHash == requestHash &&
            current.NativeRevision == NativeRevision(before, caseStore);
        var baselineChecks = current?.ScenarioChecks ?? spec.PreviousScenarioChecks;
        if (spec.PreviousScenarioChecks is { Count: > 0 } priorChecks)
        {
            var priorErrors = ScenarioContracts.ValidateCheckDefinitions(priorChecks, "previousScenarioChecks");
            if (priorErrors.Count > 0)
                throw new AuthoringException("SCENARIO_BASELINE_INVALID",
                    string.Join("; ", priorErrors.Select(error => $"{error.Path}: {error.Message}")), property: priorErrors[0].Path);
        }
        var hasStructuredBaseline = baselineChecks != null && spec.ScenarioChecks != null;
        var proposedCheckKeys = spec.ScenarioChecks?.Select(check => check.Key).ToHashSet(StringComparer.Ordinal) ?? [];
        var priorCheckKeys = baselineChecks?.Select(check => check.Key).ToHashSet(StringComparer.Ordinal) ?? [];
        var calculatedRemovedCheckKeys = hasStructuredBaseline
            ? priorCheckKeys.Except(proposedCheckKeys).Order().ToArray() : [];
        var calculatedAddedCheckKeys = hasStructuredBaseline
            ? proposedCheckKeys.Except(priorCheckKeys).Order().ToArray() : [];
        var replayingOriginalApproval = alreadyApplied && approved != null &&
            string.Equals(approved.BaseRevision, current!.AppliedBase, StringComparison.Ordinal);
        var removedCheckKeys = replayingOriginalApproval
            ? current!.AppliedRemovedScenarioCheckKeys?.ToArray() ?? calculatedRemovedCheckKeys
            : calculatedRemovedCheckKeys;
        var addedCheckKeys = replayingOriginalApproval
            ? current!.AppliedAddedScenarioCheckKeys?.ToArray() ?? calculatedAddedCheckKeys
            : calculatedAddedCheckKeys;
        var baselineComparisonSupported = baselineChecks is { Count: > 0 } &&
            (spec.ScenarioChecks == null || priorCheckKeys.Overlaps(proposedCheckKeys));
        var scenarioBaselineUnavailable = caseKey != null && current?.ScenarioChecks == null;
        var requiresBaselineReview = caseKey != null && (scenarioBaselineUnavailable ||
            (spec.PreviousScenarioChecks is { Count: > 0 } && (spec.ScenarioChecks == null || !baselineComparisonSupported)) ||
            (spec.ScenarioChecks != null && !baselineComparisonSupported));
        var scenarioBaselineAcknowledged = requiresBaselineReview && spec.AcknowledgeMissingScenarioBaseline;
        var scenarioBaselineEvidenceSupplied = caseKey != null && spec.PreviousScenarioChecks is { Count: > 0 } &&
            spec.ScenarioChecks != null && priorCheckKeys.Overlaps(proposedCheckKeys);
        var derivedScenarioEdits = hasStructuredBaseline
            ? DeriveScenarioEdits(baselineChecks!, spec.ScenarioChecks!)
            : spec.ScenarioEdits;
        if (!alreadyApplied && hasStructuredBaseline && spec.ScenarioEdits.Count > 0 && !ScenarioEditsMatch(spec.ScenarioEdits, derivedScenarioEdits!))
            throw new AuthoringException("SCENARIO_EDIT_MISMATCH", "Declared scenario edits do not match the actual before-and-after check definitions.", property: "scenarioEdits");
        var droppedChecks = current?.ScenarioChecks != null && spec.ScenarioChecks != null &&
            current.ScenarioChecks.Any(previous => spec.ScenarioChecks.All(next => next.Key != previous.Key));
        var opaqueAssertionChanged = caseKey != null && HasOpaqueCheckChange(project, version, testId!, spec.Fixtures[0].Tests[0].Steps);
        var addedChecks = calculatedAddedCheckKeys.Length > 0;
        var scenarioReviewRequired = caseKey != null && (scenarioBaselineUnavailable || opaqueAssertionChanged || droppedChecks || addedChecks || !baselineComparisonSupported ||
            (derivedScenarioEdits?.Count > 0));
        var approvedScenarioEdits = alreadyApplied ? current!.AppliedScenarioEdits ?? derivedScenarioEdits : derivedScenarioEdits;
        var approvedScenarioReviewRequired = alreadyApplied ? current!.AppliedScenarioReviewRequired : scenarioReviewRequired;
        var approvedBaselineUnavailable = alreadyApplied ? current!.AppliedScenarioBaselineUnavailable : scenarioBaselineUnavailable;
        var approvedBaselineAcknowledged = alreadyApplied ? current!.AppliedScenarioBaselineAcknowledged : scenarioBaselineAcknowledged;
        var approvedBaselineEvidenceSupplied = alreadyApplied ? current!.AppliedScenarioBaselineEvidenceSupplied : scenarioBaselineEvidenceSupplied;
        if (approved != null && (Digest(approved.ScenarioEdits ?? []) != Digest(approvedScenarioEdits ?? []) ||
            Digest(approved.RemovedScenarioCheckKeys ?? []) != Digest(removedCheckKeys) ||
            Digest(approved.AddedScenarioCheckKeys ?? []) != Digest(addedCheckKeys) ||
            approved.ScenarioReviewRequired != approvedScenarioReviewRequired ||
            approved.ScenarioBaselineUnavailable != approvedBaselineUnavailable ||
            approved.ScenarioBaselineAcknowledged != approvedBaselineAcknowledged ||
            approved.ScenarioBaselineEvidenceSupplied != approvedBaselineEvidenceSupplied))
            throw new AuthoringException("PROJECT_PLAN_MISMATCH", "The approved scenario edits differ from this request.");
        if (approved != null && alreadyApplied && current!.AppliedChangesDigest != null &&
            string.Equals(approved.BaseRevision, current.AppliedBase, StringComparison.Ordinal) &&
            ChangesDigest(approved.Changes ?? []) != current.AppliedChangesDigest)
            throw new AuthoringException("PROJECT_PLAN_MISMATCH", "The replay file list differs from the applied plan.");
        if (approved != null && alreadyApplied && string.Equals(approved.BaseRevision, revision, StringComparison.Ordinal) &&
            approved.Changes is { Count: > 0 })
            throw new AuthoringException("PROJECT_PLAN_MISMATCH", "A fresh no-op plan at the current revision cannot contain writes.");
        if (approved != null && !alreadyApplied && caseKey != null &&
            requiresBaselineReview &&
            !scenarioBaselineAcknowledged && !scenarioBaselineEvidenceSupplied)
            throw new AuthoringException("SCENARIO_BASELINE_ACK_REQUIRED",
                "The assertion baseline is unavailable. Supply the previous check definitions or explicitly acknowledge that the baseline cannot be verified before applying.", property: "acknowledgeMissingScenarioBaseline");

        // A replay can use its original plan even though the successful write advanced the revision.
        if (approved != null && approved.BaseRevision != revision &&
            !(alreadyApplied && current!.AppliedBase == approved.BaseRevision && approved.Changes?.Count > 0))
            throw new AuthoringException("STALE_REVISION", "The native project changed after planning. Create a new plan.");
        if (alreadyApplied)
            return new ProjectAppendPlan(1, project, metadata.ProjectId, version, existingFixtureId,
                revision, requestHash, [], caseKey, testId, approvedScenarioEdits, approvedScenarioReviewRequired,
                approvedBaselineUnavailable, approvedBaselineAcknowledged, approvedBaselineEvidenceSupplied, removedCheckKeys, addedCheckKeys,
                controlResolution.Evidence);

        // A sibling keeps staged files on the same volume for publication by rename.
        var parent = Path.GetDirectoryName(project) ??
            throw new AuthoringException("PROJECT_INVALID", "The project directory must have a parent directory for staging.");
        var stage = Path.Combine(parent, ".pixel-append-" + Guid.NewGuid().ToString("N"));
        var stagedProject = Path.Combine(stage, metadata.ProjectId);
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var relative in before.Keys)
            {
                var destination = Path.Combine(stagedProject, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(project, relative), destination);
            }
            if (Digest(Snapshot(stagedProject, version, projectFileName)) != revision)
                throw new AuthoringException("STALE_REVISION", "The project changed while it was being copied. Create a new plan.");
            MigrateLegacyMetadata(stagedProject, version);
            var exporter = new ProjectExporter();
            string? capturedFixtureId = null;
            if (caseKey == null)
            {
                bindings = ReadBindings(stagedProject, caseStore);
                var referencesFile = Path.Combine(stagedProject, version, "References.ref");
                var oldFixtureIds = File.Exists(referencesFile)
                    ? new NativeSerializer().Deserialize<ProjectReferences>(referencesFile).Fixtures.ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var selectedFixtureId = existingFixtureId ?? "";
                var oldCaseIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (existingFixtureId != null)
                {
                    var existingFixtureFile = Path.Combine(stagedProject, version, "TestCases", existingFixtureId, existingFixtureId + ".fixture");
                    using var existingFixtureJson = JsonDocument.Parse(File.ReadAllText(existingFixtureFile));
                    foreach (var item in existingFixtureJson.RootElement.GetProperty("TestCases").EnumerateArray())
                        oldCaseIds.Add(item.GetString()!);
                }
                exporter.BuildAppendArtifacts(spec, context, stagedProject, version, existingFixtureId, allowEmptyFixture, existingDataSourceIds);
                var updatedReferences = new NativeSerializer().Deserialize<ProjectReferences>(referencesFile);
                if (existingFixtureId == null)
                    selectedFixtureId = updatedReferences.Fixtures.Single(id => !oldFixtureIds.Contains(id));
                capturedFixtureId = selectedFixtureId;
                var nativeFixtureFile = Path.Combine(stagedProject, version, "TestCases", selectedFixtureId, selectedFixtureId + ".fixture");
                using var fixtureJson = JsonDocument.Parse(File.ReadAllText(nativeFixtureFile));
                var nativeCaseIds = fixtureJson.RootElement.GetProperty("TestCases").EnumerateArray().Select(item => item.GetString()!)
                    .Where(id => !oldCaseIds.Contains(id)).ToArray();
                if (nativeCaseIds.Length != spec.Fixtures[0].Tests.Count)
                    throw new AuthoringException("CASE_MAP_INVALID", "The exported fixture test list does not match the authoring spec.");
                for (var index = 0; index < nativeCaseIds.Length; index++)
                {
                    var test = spec.Fixtures[0].Tests[index];
                    if (string.IsNullOrWhiteSpace(test.Key)) continue;
                    if (bindings.Values.Any(binding => binding.TestId.Equals(nativeCaseIds[index], StringComparison.OrdinalIgnoreCase)))
                        throw new AuthoringException("CASE_MAPPING_CONFLICT", $"Native case '{nativeCaseIds[index]}' is already bound to another scenario key.");
                    bindings[test.Key] = new(selectedFixtureId, nativeCaseIds[index], requestHash, revision, "", spec.ScenarioChecks);
                }
            }
            else
            {
                validateExistingCase?.Invoke(stagedProject);
                exporter.BuildUpdateArtifacts(spec, context, stagedProject, version, existingFixtureId!, testId!, existingDataSourceIds);
            }
            NativeProjectVerifier.VerifyVersion(stagedProject, version, context);
            stagedProjectObserver?.Invoke(stagedProject);
            var after = Snapshot(stagedProject, version, projectFileName);
            if (caseKey != null)
            {
                bindings![caseKey] = new(existingFixtureId!, testId!, requestHash, revision, NativeRevision(after, caseStore),
                    spec.ScenarioChecks ?? current?.ScenarioChecks, derivedScenarioEdits?.ToList(), scenarioReviewRequired,
                    scenarioBaselineUnavailable, scenarioBaselineAcknowledged, scenarioBaselineEvidenceSupplied);
            }
            else if (bindings != null)
            {
                foreach (var pair in bindings.Where(pair => string.IsNullOrEmpty(pair.Value.NativeRevision)).ToArray())
                    bindings[pair.Key] = pair.Value with { NativeRevision = NativeRevision(after, caseStore) };
            }
            if (caseKey != null || bindings?.Count > 0)
            {
                var receipt = Path.Combine(stagedProject, caseStore);
                SpecJson.Write(receipt, bindings!);
                after[caseStore] = ProjectWriteTransaction.HashIfPresent(receipt)!;
            }
            var changes = Compare(before, after, version, existingFixtureId, testId, additionalWrites?.Keys);
            if (additionalWrites != null)
            {
                foreach (var (path, content) in additionalWrites)
                {
                    var liveDestination = Path.Combine(project, path);
                    var stagedDestination = Path.Combine(stagedProject, path);
                    var updateDestination = allowAdditionalUpdates && before.ContainsKey(path) && File.Exists(liveDestination) && File.Exists(stagedDestination);
                    if ((!updateDestination && before.ContainsKey(path)) ||
                        (!updateDestination && File.Exists(liveDestination)) || Directory.Exists(liveDestination) ||
                        (!updateDestination && File.Exists(stagedDestination)) || Directory.Exists(stagedDestination))
                        throw new AuthoringException("SPEC_DESTINATION_EXISTS", $"Specification destination '{path}' already exists.");
                    var stagedPath = Path.Combine(stagedProject, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                    File.WriteAllText(stagedPath, content);
                    after[path] = ProjectWriteTransaction.HashIfPresent(stagedPath)!;
                    changes.Add(new(path, "add"));
                }
            }
            if (caseKey != null)
            {
                bindings![caseKey] = bindings[caseKey] with
                {
                    AppliedChangesDigest = ChangesDigest(changes),
                    AppliedRemovedScenarioCheckKeys = removedCheckKeys.ToList(),
                    AppliedAddedScenarioCheckKeys = addedCheckKeys.ToList()
                };
                var receipt = Path.Combine(stagedProject, caseStore);
                SpecJson.Write(receipt, bindings);
                after[caseStore] = ProjectWriteTransaction.HashIfPresent(receipt)!;
                changes = Compare(before, after, version, existingFixtureId, testId, additionalWrites?.Keys);
            }
            string? capturedFixtureBaselineRelative = null;
            if (captureFixtureBaseline != null)
            {
                if (capturedFixtureId == null || additionalWrites == null || !additionalWrites.Keys.Any(path =>
                        path == $"{version}/Specifications/Fixtures/{capturedFixtureId}/applied.md"))
                    throw new AuthoringException("FIXTURE_BASELINE_CAPTURE_INVALID", "Fixture lifecycle baseline capture requires the newly created fixture and its applied.md document.");
                capturedFixtureBaselineRelative = FixtureLifecycleBaselineCapture.RelativePath(version, capturedFixtureId);
                var baselineLive = Path.Combine(project, capturedFixtureBaselineRelative.Replace('/', Path.DirectorySeparatorChar));
                var baselineStaged = Path.Combine(stagedProject, capturedFixtureBaselineRelative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(baselineLive) || File.Exists(baselineStaged) || Directory.Exists(baselineLive))
                    throw new AuthoringException("FIXTURE_BASELINE_DESTINATION_EXISTS", $"Fixture lifecycle baseline destination '{capturedFixtureBaselineRelative}' already exists.");
                captureFixtureBaseline(stagedProject, capturedFixtureId);
                var readback = new SpecificationStore().ReadFixtureLifecycleBaseline(stagedProject, version, capturedFixtureId);
                if (readback.Status != FixtureLifecycleBaselineStatus.Available || readback.Baseline is null)
                    throw new AuthoringException("FIXTURE_BASELINE_CAPTURE_INVALID", "The staged fixture lifecycle baseline could not be read back before publication.");
                after[capturedFixtureBaselineRelative] = ProjectWriteTransaction.HashIfPresent(baselineStaged)!;
                changes.Add(new(capturedFixtureBaselineRelative, "add"));
            }
            string? capturedBaselineRelative = null;
            string? capturedCaseId = null;
            if (captureBaseline != null)
            {
                capturedCaseId = testId;
                if (capturedCaseId == null)
                {
                    var references = new NativeSerializer().Deserialize<ProjectReferences>(Path.Combine(stagedProject, version, "References.ref"));
                    var fixture = existingFixtureId ?? references.Fixtures.Single(id =>
                        !before.ContainsKey($"{version}/TestCases/{id}/{id}.fixture"));
                    var addedMetadata = changes.Where(change => change.Operation == "add" &&
                        change.Path.StartsWith($"{version}/TestCases/{fixture}/", StringComparison.OrdinalIgnoreCase) &&
                        change.Path.EndsWith(".test", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (addedMetadata.Length != 1)
                        throw new AuthoringException("CASE_BASELINE_CAPTURE_INVALID", "Could not identify the newly staged native case for baseline capture.");
                    capturedCaseId = Path.GetFileNameWithoutExtension(addedMetadata[0].Path);
                    existingFixtureId = fixture;
                }
                capturedBaselineRelative = $"{version}/Specifications/Fixtures/{existingFixtureId}/Cases/{capturedCaseId}/workflow-baseline.json";
                var baselineLive = Path.Combine(project, capturedBaselineRelative.Replace('/', Path.DirectorySeparatorChar));
                var baselineStaged = Path.Combine(stagedProject, capturedBaselineRelative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(baselineLive) || File.Exists(baselineStaged) || Directory.Exists(baselineLive))
                    throw new AuthoringException("CASE_BASELINE_DESTINATION_EXISTS", $"Case workflow baseline destination '{capturedBaselineRelative}' already exists.");
                Directory.CreateDirectory(Path.GetDirectoryName(baselineStaged)!);
                changes.Add(new(capturedBaselineRelative, "add"));
            }
            var result = new ProjectAppendPlan(1, project, metadata.ProjectId, version,
                existingFixtureId, revision, requestHash, changes, caseKey, testId, derivedScenarioEdits, scenarioReviewRequired,
                scenarioBaselineUnavailable, scenarioBaselineAcknowledged, scenarioBaselineEvidenceSupplied, removedCheckKeys, addedCheckKeys,
                controlResolution.Evidence);
            validateApproval?.Invoke(result);
            if (capturedBaselineRelative != null)
            {
                captureBaseline!(stagedProject, capturedCaseId!);
                var baselineReadback = new SpecificationStore().ReadCaseWorkflowBaseline(stagedProject, version,
                    existingFixtureId!, capturedCaseId!);
                if (baselineReadback.Status != CaseWorkflowBaselineStatus.Available || baselineReadback.Baseline is null)
                    throw new AuthoringException("CASE_BASELINE_CAPTURE_INVALID",
                        $"Staged baseline '{capturedBaselineRelative}' could not be read back before publication.");
                var stagedBaselinePath = Path.Combine(stagedProject, capturedBaselineRelative.Replace('/', Path.DirectorySeparatorChar));
                after[capturedBaselineRelative] = ProjectWriteTransaction.HashIfPresent(stagedBaselinePath)!;
            }
            if (approved != null)
            {
                var expectedChanges = additionalWrites == null ? changes : changes.Where(change => !additionalWrites.ContainsKey(change.Path)).ToList();
                if (approved.Changes == null || !expectedChanges.SequenceEqual(approved.Changes))
                    throw new AuthoringException("PROJECT_PLAN_MISMATCH", "The proposed files changed. Create a new plan.");
                if (Digest(Snapshot(project, version, projectFileName)) != revision)
                    throw new AuthoringException("STALE_REVISION", "The native project changed while staging the edit. Create a new plan.");
                ControlCaptureBindingResolver.RecheckApprovedEvidence(project, version, originalWorkflow,
                    originalContext, approved.SelectedControlCaptures, "project update");
                var writes = changes.OrderBy(change =>
                        change.Path == caseStore ? 3 :
                        change.Operation == "add" ? 0 :
                        Path.GetFileName(change.Path) == "References.ref" ? 2 : 1)
                    .Select(change => new ProjectWriteTransaction.Entry(change.Path,
                        before.GetValueOrDefault(change.Path), after.GetValueOrDefault(change.Path))).ToList();
                transaction.Publish(stagedProject, version, writes, afterPublish);
            }
            return result;
        }
        finally
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, recursive: true);
        }
    }

    private static Dictionary<string, AuthoringCaseBinding> ReadBindings(string project, string caseStore)
    {
        var versionRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.Combine(project, caseStore)))!;
        var migrated = File.Exists(Path.Combine(versionRoot, LegacyMetadataMigrated));
        var candidates = new[] { Path.Combine(project, caseStore), Path.Combine(versionRoot, CaseStore), Path.Combine(project, CaseStore) }
            .Where((path, index) => index == 0 || !migrated).ToArray();
        var bindings = new Dictionary<string, AuthoringCaseBinding>(StringComparer.Ordinal);
        var nativeCaseIds = ReadNativeCaseIds(versionRoot);
        foreach (var path in candidates.Reverse().Where(File.Exists))
            foreach (var pair in SpecJson.Read<Dictionary<string, AuthoringCaseBinding>>(path))
                if (nativeCaseIds.Contains(pair.Value.TestId)) bindings[pair.Key] = pair.Value;
        if (bindings.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null ||
                !Guid.TryParseExact(pair.Value.FixtureId, "D", out _) || !Guid.TryParseExact(pair.Value.TestId, "D", out _)) ||
            bindings.Values.Select(binding => binding.TestId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != bindings.Count)
            throw new AuthoringException("CASE_MAP_INVALID", "The saved case-to-native ID mapping is invalid.");
        return bindings;
    }

    private static void MigrateLegacyMetadata(string stagedProject, string version)
    {
        var versionDirectory = Path.Combine(stagedProject, version);
        var marker = Path.Combine(versionDirectory, LegacyMetadataMigrated);
        var wasMigrated = File.Exists(marker);
        var tempDirectory = Path.Combine(versionDirectory, "Temp");
        var bindingPath = Path.Combine(tempDirectory, CaseStore);
        string[] bindingSources = [Path.Combine(stagedProject, CaseStore), Path.Combine(versionDirectory, CaseStore), bindingPath];
        if (wasMigrated) bindingSources = [bindingPath];
        bindingSources = bindingSources.Where(File.Exists).ToArray();
        if (bindingSources.Length > 0)
        {
            var bindings = new Dictionary<string, AuthoringCaseBinding>(StringComparer.Ordinal);
            var nativeCaseIds = ReadNativeCaseIds(versionDirectory);
            foreach (var source in bindingSources)
                foreach (var pair in SpecJson.Read<Dictionary<string, AuthoringCaseBinding>>(source))
                    if (nativeCaseIds.Contains(pair.Value.TestId)) bindings[pair.Key] = pair.Value;
            Directory.CreateDirectory(tempDirectory);
            SpecJson.Write(bindingPath, bindings);
        }

        var provenancePath = Path.Combine(tempDirectory, "provenance.json");
        string[] provenanceSources = [Path.Combine(stagedProject, "provenance.json"), Path.Combine(versionDirectory, "provenance.json"), provenancePath];
        if (wasMigrated) provenanceSources = [provenancePath];
        provenanceSources = provenanceSources.Where(File.Exists).ToArray();
        if (provenanceSources.Length > 0)
        {
            var nativeComponentIds = ReadNativeComponentIds(versionDirectory);
            // Read the merged legacy view before writing the marker. Once the marker
            // exists, normal readers intentionally suppress legacy fallbacks.
            var origins = ProvenanceMetadata.Read(stagedProject, version, nativeComponentIds);
            Directory.CreateDirectory(tempDirectory);
            SpecJson.Write(provenancePath, origins);
        }

        // The migration marker is published with the other staged writes only after
        // all eligible legacy records have been copied into Temp.
        if (!wasMigrated) File.WriteAllText(marker, "1");

        foreach (var source in new[]
        {
            Path.Combine(versionDirectory, CaseStore),
            Path.Combine(versionDirectory, "provenance.json")
        })
            if (File.Exists(source)) File.Delete(source);
    }

    private static HashSet<string> ReadNativeCaseIds(string versionDirectory)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = Path.Combine(versionDirectory, "References.ref");
        if (File.Exists(references))
        {
            try
            {
                foreach (var fixtureId in new NativeSerializer().Deserialize<ProjectReferences>(references).Fixtures)
                {
                    var fixture = Path.Combine(versionDirectory, "TestCases", fixtureId, fixtureId + ".fixture");
                    if (!File.Exists(fixture)) continue;
                    using var document = JsonDocument.Parse(File.ReadAllText(fixture));
                    if (!document.RootElement.TryGetProperty("TestCases", out var cases) || cases.ValueKind != JsonValueKind.Array) continue;
                    foreach (var item in cases.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String && item.GetString() is { } id) result.Add(id);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or AuthoringException) { }
        }
        return result;
    }

    private static HashSet<string> ReadNativeComponentIds(string versionDirectory)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(versionDirectory)) return result;
        foreach (var file in Directory.EnumerateFiles(versionDirectory, "*.proc", SearchOption.AllDirectories))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                void Collect(JsonElement element)
                {
                    if (element.ValueKind == JsonValueKind.Object)
                    {
                        if (element.TryGetProperty("Id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { } value)
                            result.Add(value);
                        foreach (var property in element.EnumerateObject()) Collect(property.Value);
                    }
                    else if (element.ValueKind == JsonValueKind.Array)
                        foreach (var item in element.EnumerateArray()) Collect(item);
                }
                Collect(document.RootElement);
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
        return result;
    }

    private static (string FixtureId, string TestId) ResolveCase(Dictionary<string, AuthoringCaseBinding> bindings, string key,
        AuthoringCaseBinding? current, string? fixtureId, string? testId)
    {
        if ((fixtureId == null) != (testId == null) || (testId != null && !Guid.TryParseExact(testId, "D", out _)))
            throw new AuthoringException("UPDATE_TARGET_INVALID", "Supply both native GUIDs with --fixture and --test, or use an existing case key mapping.");
        if (current != null)
        {
            if (testId != null && (!string.Equals(testId, current.TestId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(fixtureId, current.FixtureId, StringComparison.OrdinalIgnoreCase)))
                throw new AuthoringException("CASE_MAPPING_CONFLICT", $"Case '{key}' is already mapped to a different native test.");
            return (current.FixtureId, current.TestId);
        }
        if (testId == null)
            throw new AuthoringException("CASE_MAPPING_REQUIRED", $"Case '{key}' needs explicit native fixture and test IDs for its first update.");
        if (bindings.Values.Any(binding => string.Equals(binding.TestId, testId, StringComparison.OrdinalIgnoreCase)))
            throw new AuthoringException("CASE_MAPPING_CONFLICT", "The native test already has a different case key.");
        return (fixtureId!, testId);
    }

    private static string NativeRevision(SortedDictionary<string, string> snapshot, string caseStore)
    {
        var legacyCaseStore = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(caseStore))!, CaseStore).Replace('\\', '/');
        return Digest(snapshot.Where(entry => !string.Equals(entry.Key, caseStore, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(entry.Key, legacyCaseStore, StringComparison.OrdinalIgnoreCase)));
    }

    private static List<AppendFileChange> Compare(SortedDictionary<string, string> before,
        SortedDictionary<string, string> after, string version, string? existingFixtureId, string? testId,
        IEnumerable<string>? additionalPaths = null)
    {
        var allowedAdditionalPaths = additionalPaths?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var deletableLegacyMetadata = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { $"{version}/.pixel-authoring-cases.json", $"{version}/provenance.json" };
        foreach (var removed in before.Keys.Except(after.Keys, StringComparer.OrdinalIgnoreCase))
            if (!deletableLegacyMetadata.Contains(removed))
                throw new AuthoringException("PROJECT_WRITE_SCOPE", "An authoring change cannot delete existing native files.");
        var references = $"{version}/References.ref";
        var fixture = $"{version}/TestCases/{existingFixtureId}/{existingFixtureId}.fixture";
        var testDirectory = $"{version}/TestCases/{existingFixtureId}/{testId}/";
        var testFiles = new[] { ".test", ".proc" }.Select(extension => testDirectory + testId + extension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var receipt = $"{version}/Temp/{CaseStore}";
        var provenance = $"{version}/Temp/provenance.json";
        var changes = new List<AppendFileChange>();
        foreach (var (path, hash) in after)
        {
            if (before.TryGetValue(path, out var previous))
            {
                if (hash == previous) continue;
                var allowed = string.Equals(path, references, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(path, provenance, StringComparison.OrdinalIgnoreCase) ||
                    (testId == null ? string.Equals(path, receipt, StringComparison.OrdinalIgnoreCase) || existingFixtureId != null && string.Equals(path, fixture, StringComparison.OrdinalIgnoreCase) :
                        testFiles.Contains(path) || string.Equals(path, receipt, StringComparison.OrdinalIgnoreCase) || allowedAdditionalPaths.Contains(path));
                if (!allowed)
                    throw new AuthoringException("PROJECT_WRITE_SCOPE", $"The operation cannot replace '{path}'.");
                changes.Add(new(path, "update"));
            }
            else
            {
                var allowed = path.StartsWith($"{version}/TestData/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith($"{version}/Scripts/", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(path, $"{version}/{LegacyMetadataMigrated}", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(path, provenance, StringComparison.OrdinalIgnoreCase) ||
                    (testId == null ? path.StartsWith($"{version}/TestCases/", StringComparison.OrdinalIgnoreCase) || string.Equals(path, receipt, StringComparison.OrdinalIgnoreCase) :
                        path.StartsWith(testDirectory, StringComparison.OrdinalIgnoreCase) || string.Equals(path, receipt, StringComparison.OrdinalIgnoreCase) || allowedAdditionalPaths.Contains(path));
                if (!allowed)
                    throw new AuthoringException("PROJECT_WRITE_SCOPE", $"The operation cannot add '{path}'.");
                changes.Add(new(path, "add"));
            }
        }
        foreach (var (path, hash) in before)
            if (!after.ContainsKey(path)) changes.Add(new(path, "delete"));
        return changes;
    }

    private static SortedDictionary<string, string> Snapshot(string project, string version, string projectFile)
    {
        var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string file)
        {
            ApplicationAuthoringService.ValidateNoLinks(file);
            using var contents = File.OpenRead(file);
            result.Add(Path.GetRelativePath(project, file).Replace('\\', '/'), Convert.ToHexString(SHA256.HashData(contents)));
        }
        var metadata = Path.Combine(project, projectFile);
        ApplicationAuthoringService.ValidateNoLinks(metadata);
        Add(metadata);
        foreach (var legacy in new[] { CaseStore, "provenance.json" })
        {
            var legacyPath = Path.Combine(project, legacy);
            if (File.Exists(legacyPath)) Add(legacyPath);
        }
        var pending = new Stack<string>();
        pending.Push(Path.Combine(project, version));
        while (pending.TryPop(out var directory))
        {
            ApplicationAuthoringService.ValidateNoLinks(directory);
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                var attributes = entry.Attributes;
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Project path '{entry.FullName}' is a link or junction.");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry.FullName);
                else Add(entry.FullName);
            }
        }
        return result;
    }

    private static List<ScenarioEditSpec> DeriveScenarioEdits(IReadOnlyList<ScenarioCheck> before, IReadOnlyList<ScenarioCheck> after)
    {
        var result = new List<ScenarioEditSpec>();
        foreach (var previous in before)
        {
            var current = after.SingleOrDefault(check => check.Key == previous.Key);
            if (current == null) continue;
            if (previous.Comparison != current.Comparison)
                result.Add(new(previous.Key, "comparison", JsonSerializer.SerializeToElement(previous.Comparison), JsonSerializer.SerializeToElement(current.Comparison), "Scenario comparison changed."));
            if (JsonValueChanged(previous.Expected, current.Expected))
                result.Add(new(previous.Key, "expected", previous.Expected.Clone(), current.Expected.Clone(), "Scenario expected value changed."));
        }
        return result;
    }

    private static bool JsonValueChanged(JsonElement before, JsonElement after) =>
        before.ValueKind != after.ValueKind || before.ValueKind != JsonValueKind.Undefined && before.GetRawText() != after.GetRawText();

    private static bool ScenarioEditsMatch(IReadOnlyList<ScenarioEditSpec> declared, IReadOnlyList<ScenarioEditSpec> derived)
    {
        if (declared.Count != derived.Count) return false;
        foreach (var actual in derived)
        {
            var proposed = declared.SingleOrDefault(edit => edit.ScenarioCheckKey == actual.ScenarioCheckKey && edit.Field == actual.Field);
            if (proposed == null || JsonValueChanged(proposed.CurrentValue, actual.CurrentValue) ||
                JsonValueChanged(proposed.ProposedValue, actual.ProposedValue)) return false;
        }
        return true;
    }

    private static string Digest<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, SpecJson.Options)));

    private static string ChangesDigest(IEnumerable<AppendFileChange> changes) =>
        Digest(changes.Select(change => new { change.Path, change.Operation }).OrderBy(change => change.Path, StringComparer.Ordinal).ToArray());

    // Keep the request digest byte-compatible with the CLI contract that predates
    // scenario review fields. Empty/default additions do not alter replay identity;
    // any supplied nondefault review data remains part of the digest.
    private sealed class RequestHashSpec
    {
        public int SchemaVersion { get; init; }
        public string Name { get; init; } = "";
        public string Namespace { get; init; } = "";
        public string Version { get; init; } = "";
        public List<string> Applications { get; init; } = [];
        public Dictionary<string, string> DataModels { get; init; } = [];
        public List<DataSourceSpec> DataSources { get; init; } = [];
        public string Initialization { get; init; } = "";
        public List<StepSpec> Setup { get; init; } = [];
        public List<StepSpec> Teardown { get; init; } = [];
        public List<FixtureSpec> Fixtures { get; init; } = [];
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<ScenarioEditSpec>? ScenarioEdits { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<ScenarioCheck>? ScenarioChecks { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<ScenarioCheck>? PreviousScenarioChecks { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool AcknowledgeMissingScenarioBaseline { get; init; }
    }

    private static string RequestDigest(AutomationSpec spec, AuthoringContext context,
        IReadOnlyList<ControlCaptureEvidence>? selectedControlCaptures = null)
    {
        var hashSpec = new RequestHashSpec
        {
            SchemaVersion = spec.SchemaVersion,
            Name = spec.Name,
            Namespace = spec.Namespace,
            Version = spec.Version,
            Applications = spec.Applications,
            DataModels = spec.DataModels,
            DataSources = spec.DataSources,
            Initialization = spec.Initialization,
            Setup = spec.Setup,
            Teardown = spec.Teardown,
            Fixtures = spec.Fixtures,
            ScenarioEdits = spec.ScenarioEdits.Count == 0 ? null : spec.ScenarioEdits,
            ScenarioChecks = spec.ScenarioChecks,
            PreviousScenarioChecks = spec.PreviousScenarioChecks,
            AcknowledgeMissingScenarioBaseline = spec.AcknowledgeMissingScenarioBaseline
        };
        return selectedControlCaptures is not { Count: > 0 }
            ? Digest(new { spec = hashSpec, context })
            : Digest(new { spec = hashSpec, context, selectedControlCaptures = selectedControlCaptures
                .Select(item => item with { Disposition = "selected" }).ToArray() });
    }

    private static void RequireReplayCaptureEvidence(IReadOnlyList<ControlCaptureEvidence>? approved,
        IReadOnlyList<ControlCaptureEvidence> current)
    {
        if (approved is null && current.Count > 0)
            throw new AuthoringException("CONTROL_CAPTURE_EVIDENCE_REQUIRED", "This project update approval predates selected-capture evidence. Create a fresh plan before applying.");
        static ControlCaptureEvidence Normalize(ControlCaptureEvidence item) => item with { Disposition = "selected" };
        if (!(approved ?? []).Select(Normalize).OrderBy(item => item.ApplicationId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.ControlId, StringComparer.OrdinalIgnoreCase)
                .SequenceEqual(current.Select(Normalize).OrderBy(item => item.ApplicationId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.ControlId, StringComparer.OrdinalIgnoreCase)))
            throw new AuthoringException("CONTROL_CAPTURE_CHANGED", "A selected capture changed after the original project update, was deleted, moved screens, or is no longer available. The original approval cannot be replayed; create a fresh plan.");
    }

    private static bool HasOpaqueCheckChange(string project, string version, string caseId, IEnumerable<StepSpec> requestedSteps)
    {
        var requested = FlattenSteps(requestedSteps).Where(step => step.ScenarioCheckKeys?.Count > 0 && step.Scripts.Count > 0).ToArray();
        var versionDirectory = Path.Combine(project, version);
        var migrated = File.Exists(Path.Combine(versionDirectory, LegacyMetadataMigrated));
        Dictionary<string, StepOrigin> origins;
        try
        {
            origins = ProvenanceMetadata.Read(project, version, ReadNativeComponentIds(versionDirectory));
        }
        catch { return true; }
        var existing = origins.Where(pair => pair.Key.StartsWith(caseId + "/", StringComparison.Ordinal) && pair.Value.ScenarioCheckKeys?.Count > 0)
            .SelectMany(pair => pair.Value.ScenarioCheckKeys!.Select(checkKey => (checkKey, pair.Value.ComponentId)))
            .ToArray();
        if (existing.Length == 0) return requested.Length > 0;
        foreach (var prior in existing)
        {
            var matching = requested.Where(step => step.ScenarioCheckKeys!.Contains(prior.checkKey, StringComparer.Ordinal)).ToArray();
            if (matching.Length != 1) return true;
            var previousComponent = ReadComponentScriptSources(project, version, caseId, prior.ComponentId);
            if (previousComponent == null || !string.Equals(previousComponent.Value.Type, matching[0].Component, StringComparison.Ordinal) ||
                previousComponent.Value.Scripts.Count != matching[0].Scripts.Count) return true;
            foreach (var (name, source) in matching[0].Scripts)
                if (!previousComponent.Value.Scripts.TryGetValue(name, out var previousSource) || !string.Equals(previousSource, source, StringComparison.Ordinal))
                    return true;
        }
        var existingKeys = existing.Select(item => item.checkKey).ToHashSet(StringComparer.Ordinal);
        return requested.SelectMany(step => step.ScenarioCheckKeys!).Any(checkKey => !existingKeys.Contains(checkKey));
    }

    private static IEnumerable<StepSpec> FlattenSteps(IEnumerable<StepSpec> steps)
    {
        foreach (var step in steps)
        {
            yield return step;
            foreach (var nested in step.Slots.Values.SelectMany(FlattenSteps)) yield return nested;
        }
    }

    private static (string Type, Dictionary<string, string> Scripts)? ReadComponentScriptSources(string project, string version, string caseId, string componentId)
    {
        var procFiles = Directory.GetFiles(Path.Combine(project, version, "TestCases"), caseId + ".proc", SearchOption.AllDirectories);
        if (procFiles.Length != 1) return null;
        using var document = JsonDocument.Parse(File.ReadAllText(procFiles[0]));
        JsonElement? Find(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (element.TryGetProperty("Id", out var id) && id.ValueKind == JsonValueKind.String &&
                    string.Equals(id.GetString(), componentId, StringComparison.OrdinalIgnoreCase)) return element.Clone();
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
        var component = Find(document.RootElement);
        if (!component.HasValue) return null;
        if (!component.Value.TryGetProperty("$type", out var typeProperty) || typeProperty.ValueKind != JsonValueKind.String) return null;
        var componentType = typeProperty.GetString()!.Split(',')[0].Trim();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in component.Value.EnumerateObject().Where(property => property.Name.EndsWith("ScriptFile", StringComparison.Ordinal)))
        {
            if (property.Value.ValueKind != JsonValueKind.String) return null;
            var path = Path.GetFullPath(Path.Combine(project, version, property.Value.GetString()!.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(Path.GetFullPath(Path.Combine(project, version)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
            result[property.Name] = File.ReadAllText(path);
        }
        return result.Count == 0 ? null : (componentType, result);
    }
}
