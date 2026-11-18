using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace Pixel.Automation.Authoring;

public enum AppliedSpecificationSnapshotStatus
{
    Available,
    Missing
}

public sealed record StoredSpecificationDocument(string Path, string SourceText, MarkdownDraft Draft,
    string? EnrichmentDiagnostic = null);

/// <summary>Read-only access to QA-authored specifications and their last applied snapshots.</summary>
public sealed record SpecificationReadback(StoredSpecificationDocument? EditableDocument,
    StoredSpecificationDocument? AppliedSnapshot, AppliedSpecificationSnapshotStatus SnapshotStatus);

/// <summary>
/// Reads durable authoring documents stored beside a native project version. This type deliberately
/// does not create directories or files; persistence is added by the approved write workflow.
/// </summary>
public sealed class SpecificationStore
{
    private static readonly Regex NativeId = new("^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.Compiled);
    private static readonly Regex Sha256Digest = new("^[A-F0-9]{64}$", RegexOptions.Compiled);
    private readonly ProjectInspectionService inspection;

    public SpecificationStore(ProjectInspectionService? inspection = null) =>
        this.inspection = inspection ?? new ProjectInspectionService();

    public SpecificationReadback ReadFixture(string projectDirectory, string version, string fixtureId)
    {
        var project = inspection.Inspect(projectDirectory, version);
        var fixture = project.Fixtures.SingleOrDefault(item => string.Equals(item.Id, fixtureId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("SPEC_FIXTURE_NOT_FOUND", $"Fixture '{fixtureId}' was not found in project version '{version}'.");
        ValidateId(fixture.Id, "fixture");
        var directory = Path.Combine(Path.GetFullPath(projectDirectory), version, "Specifications", "Fixtures", fixture.Id);
        return ReadPair(Path.Combine(directory, "editable.md"), Path.Combine(directory, "applied.md"), DraftKind.Fixture, fixture.Id);
    }

    /// <summary>Reads saved lifecycle ownership by native fixture ID, distinguishing legacy fixtures without a baseline.</summary>
    public FixtureLifecycleBaselineReadback ReadFixtureLifecycleBaseline(string projectDirectory, string version, string fixtureId)
    {
        var projectPath = Path.GetFullPath(projectDirectory);
        var project = inspection.Inspect(projectPath, version);
        var fixture = project.Fixtures.SingleOrDefault(item => string.Equals(item.Id, fixtureId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("SPEC_FIXTURE_NOT_FOUND", $"Fixture '{fixtureId}' was not found in project version '{version}'.");
        ValidateId(fixture.Id, "fixture");
        var directory = Path.Combine(projectPath, project.Version, "Specifications", "Fixtures", fixture.Id);
        var baselinePath = Path.Combine(directory, "lifecycle-baseline.json");
        if (!File.Exists(baselinePath)) return new(null, FixtureLifecycleBaselineStatus.Missing);
        var appliedPath = Path.Combine(directory, "applied.md");
        if (!File.Exists(appliedPath))
            throw new AuthoringException("FIXTURE_BASELINE_APPLIED_MISSING",
                $"Fixture lifecycle baseline '{baselinePath}' has no applied.md document to verify its digest.", property: "appliedMarkdownSha256");

        int schemaVersion;
        try
        {
            using var schema = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(baselinePath));
            if (!schema.RootElement.TryGetProperty("schemaVersion", out var schemaElement) ||
                schemaElement.ValueKind != System.Text.Json.JsonValueKind.Number || !schemaElement.TryGetInt32(out schemaVersion))
                throw new AuthoringException("FIXTURE_BASELINE_SCHEMA_INVALID", $"Fixture lifecycle baseline '{baselinePath}' must declare an integer schemaVersion.", property: "schemaVersion", file: baselinePath);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new AuthoringException("FIXTURE_BASELINE_INVALID", $"Could not parse fixture lifecycle baseline '{baselinePath}': {ex.Message}", file: baselinePath);
        }
        if (schemaVersion != FixtureLifecycleBaseline.CurrentSchemaVersion)
            throw new AuthoringException("FIXTURE_BASELINE_SCHEMA_UNSUPPORTED",
                $"Fixture lifecycle baseline '{baselinePath}' uses schema version {schemaVersion}; supported version is {FixtureLifecycleBaseline.CurrentSchemaVersion}.",
                property: "schemaVersion", file: baselinePath);

        FixtureLifecycleBaseline baseline;
        try { baseline = SpecJson.Read<FixtureLifecycleBaseline>(baselinePath); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or AuthoringException)
        {
            throw new AuthoringException("FIXTURE_BASELINE_INVALID", $"Could not read fixture lifecycle baseline '{baselinePath}': {ex.Message}", file: baselinePath);
        }
        if (!string.Equals(baseline.ProjectVersion, project.Version, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(baseline.FixtureId, fixture.Id, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("FIXTURE_BASELINE_OWNER_MISMATCH",
                $"Fixture lifecycle baseline '{baselinePath}' belongs to version '{baseline.ProjectVersion}' and fixture '{baseline.FixtureId}', not the requested native IDs.",
                property: "projectVersion/fixtureId", file: baselinePath);
        var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(appliedPath)));
        if (!string.Equals(baseline.AppliedMarkdownSha256, digest, StringComparison.Ordinal))
            throw new AuthoringException("FIXTURE_BASELINE_APPLIED_DIGEST_MISMATCH",
                $"Fixture lifecycle baseline '{baselinePath}' records applied.md digest '{baseline.AppliedMarkdownSha256}', but the current exact applied.md bytes hash to '{digest}'.",
                property: "appliedMarkdownSha256", file: appliedPath);

        var expectedScopes = new[] { "setup once", "setup for each data row", "teardown for each data row", "teardown once" };
        if (baseline.Scopes is null || baseline.Scopes.Count != expectedScopes.Length ||
            !expectedScopes.ToHashSet(StringComparer.Ordinal).SetEquals(baseline.Scopes.Select(scope => scope.Scope)))
            throw new AuthoringException("FIXTURE_BASELINE_SCOPES_INVALID",
                $"Fixture lifecycle baseline '{baselinePath}' must contain each of the four lifecycle scopes exactly once.", property: "scopes", file: baselinePath);
        var appliedDraft = MarkdownDraftReader.ReadEnriched(File.ReadAllText(appliedPath));
        var appliedAssociations = appliedDraft.Associations ?? [];
        foreach (var scope in baseline.Scopes)
        {
            if (!string.Equals(scope.FixtureId, fixture.Id, StringComparison.OrdinalIgnoreCase) || scope.Steps is null ||
                scope.Steps.Any(step => string.IsNullOrWhiteSpace(step.SpecStepKey) || string.IsNullOrWhiteSpace(step.NativeComponentId) ||
                    string.IsNullOrWhiteSpace(step.NativeContentJson) || string.IsNullOrWhiteSpace(step.ProvenanceKey) ||
                    !string.Equals(string.IsNullOrWhiteSpace(step.ProvenanceScenarioStepKey) ? step.ProvenanceKey : step.ProvenanceScenarioStepKey,
                        step.SpecStepKey, StringComparison.Ordinal)))
                throw new AuthoringException("FIXTURE_BASELINE_OWNERSHIP_INVALID",
                    $"Fixture lifecycle scope '{scope.Scope}' has missing or conflicting stable step ownership for fixture '{fixture.Id}'.",
                    property: "scopes", file: baselinePath);
            if (scope.Steps.Select(step => step.NativeComponentId).Distinct(StringComparer.Ordinal).Count() != scope.Steps.Count)
                throw new AuthoringException("FIXTURE_BASELINE_OWNERSHIP_INVALID",
                    $"Fixture lifecycle scope '{scope.Scope}' contains duplicate native component ownership.", property: "scopes", file: baselinePath);
            var appliedKeys = appliedAssociations.Where(item => string.Equals(item.Scope, scope.Scope, StringComparison.Ordinal))
                .Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
            var savedKeyList = scope.Steps.Select(step => step.SpecStepKey).ToArray();
            var savedKeys = savedKeyList.ToHashSet(StringComparer.Ordinal);
            if (savedKeyList.Length != savedKeys.Count || !savedKeys.SetEquals(appliedKeys) || savedKeyList.Length != appliedKeys.Count)
            {
                var missing = appliedKeys.Except(savedKeys, StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal);
                var extra = savedKeys.Except(appliedKeys, StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal);
                var duplicates = savedKeyList.GroupBy(key => key, StringComparer.Ordinal).Where(group => group.Count() > 1)
                    .Select(group => group.Key).OrderBy(key => key, StringComparer.Ordinal);
                throw new AuthoringException("FIXTURE_BASELINE_STEP_SET_MISMATCH",
                    $"Fixture lifecycle baseline scope '{scope.Scope}' does not match applied.md step ownership. Missing keys: [{string.Join(", ", missing)}]; extra keys: [{string.Join(", ", extra)}]; duplicate keys: [{string.Join(", ", duplicates)}].",
                    property: "scopes", file: baselinePath);
            }
        }
        return new(baseline, FixtureLifecycleBaselineStatus.Available);
    }

    public SpecificationReadback ReadCase(string projectDirectory, string version, string fixtureId, string caseId)
    {
        var project = inspection.Inspect(projectDirectory, version);
        var fixture = project.Fixtures.SingleOrDefault(item => string.Equals(item.Id, fixtureId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("SPEC_FIXTURE_NOT_FOUND", $"Fixture '{fixtureId}' was not found in project version '{version}'.");
        ValidateId(fixture.Id, "fixture");
        ValidateId(caseId, "case");
        var nativeCase = fixture.Cases.SingleOrDefault(item => item.Id == caseId);
        if (nativeCase is null)
        {
            var belongsElsewhere = project.Fixtures.Any(item => item.Cases.Any(test => test.Id == caseId));
            var code = belongsElsewhere ? "SPEC_CASE_FIXTURE_MISMATCH" : "SPEC_CASE_NOT_FOUND";
            throw new AuthoringException(code, belongsElsewhere
                ? $"Native case '{caseId}' does not belong to supplied fixture '{fixtureId}'."
                : $"Case '{caseId}' was not found under fixture '{fixtureId}' in project version '{version}'.");
        }
        if (!string.Equals(nativeCase.FixtureId, fixture.Id, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SPEC_CASE_FIXTURE_MISMATCH",
                $"Native case '{caseId}' is registered under fixture '{fixtureId}' but its .test metadata names fixture '{nativeCase.FixtureId}'.");

        var directory = Path.Combine(Path.GetFullPath(projectDirectory), version, "Specifications", "Fixtures", fixture.Id,
            "Cases", caseId);
        return ReadPair(Path.Combine(directory, "editable.md"), Path.Combine(directory, "applied.md"), DraftKind.Case, fixture.Id);
    }

    /// <summary>Reads a saved native workflow baseline by native IDs without consulting the live case process content.</summary>
    public CaseWorkflowBaselineReadback ReadCaseWorkflowBaseline(string projectDirectory, string version,
        string fixtureId, string caseId)
    {
        var projectPath = Path.GetFullPath(projectDirectory);
        var project = inspection.Inspect(projectPath, version);
        var fixture = project.Fixtures.SingleOrDefault(item => string.Equals(item.Id, fixtureId, StringComparison.OrdinalIgnoreCase))
            ?? throw new AuthoringException("SPEC_FIXTURE_NOT_FOUND", $"Fixture '{fixtureId}' was not found in project version '{version}'.");
        ValidateId(fixture.Id, "fixture");
        ValidateId(caseId, "case");
        var nativeCase = fixture.Cases.SingleOrDefault(item => string.Equals(item.Id, caseId, StringComparison.OrdinalIgnoreCase));
        if (nativeCase is null)
        {
            var belongsElsewhere = project.Fixtures.Any(item => item.Cases.Any(test =>
                string.Equals(test.Id, caseId, StringComparison.OrdinalIgnoreCase)));
            throw belongsElsewhere
                ? new AuthoringException("SPEC_CASE_FIXTURE_MISMATCH", $"Native case '{caseId}' does not belong to supplied fixture '{fixtureId}'.")
                : new AuthoringException("SPEC_CASE_NOT_FOUND", $"Case '{caseId}' was not found under fixture '{fixtureId}' in project version '{version}'.");
        }
        if (!string.Equals(nativeCase.FixtureId, fixture.Id, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SPEC_CASE_FIXTURE_MISMATCH",
                $"Native case '{caseId}' metadata names fixture '{nativeCase.FixtureId}', not supplied fixture '{fixtureId}'.");

        var caseDirectory = Path.Combine(projectPath, project.Version, "Specifications", "Fixtures", fixture.Id, "Cases", nativeCase.Id);
        var baselinePath = Path.Combine(caseDirectory, "workflow-baseline.json");
        if (!File.Exists(baselinePath))
            return new CaseWorkflowBaselineReadback(null, CaseWorkflowBaselineStatus.Missing);

        var appliedPath = Path.Combine(caseDirectory, "applied.md");
        if (!File.Exists(appliedPath))
            throw new AuthoringException("CASE_BASELINE_APPLIED_MISSING",
                $"Case workflow baseline '{baselinePath}' has no applied.md document to verify its digest.", property: "appliedMarkdownSha256");

        int schemaVersion;
        try
        {
            using var schema = System.Text.Json.JsonDocument.Parse(File.ReadAllText(baselinePath));
            if (!schema.RootElement.TryGetProperty("schemaVersion", out var schemaElement) ||
                schemaElement.ValueKind != System.Text.Json.JsonValueKind.Number || !schemaElement.TryGetInt32(out schemaVersion))
                throw new AuthoringException("CASE_BASELINE_SCHEMA_INVALID",
                    $"Case workflow baseline '{baselinePath}' must declare an integer schemaVersion.", property: "schemaVersion", file: baselinePath);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new AuthoringException("CASE_BASELINE_INVALID", $"Could not parse case workflow baseline '{baselinePath}': {ex.Message}", file: baselinePath);
        }

        if (schemaVersion != CaseWorkflowBaseline.CurrentSchemaVersion)
            throw new AuthoringException("CASE_BASELINE_SCHEMA_UNSUPPORTED",
                $"Case workflow baseline '{baselinePath}' uses schema version {schemaVersion}; supported version is {CaseWorkflowBaseline.CurrentSchemaVersion}.",
                property: "schemaVersion", file: baselinePath);

        CaseWorkflowBaseline baseline;
        try { baseline = SpecJson.Read<CaseWorkflowBaseline>(baselinePath); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or AuthoringException)
        {
            throw new AuthoringException("CASE_BASELINE_INVALID", $"Could not read case workflow baseline '{baselinePath}': {ex.Message}", file: baselinePath);
        }
        if (!string.Equals(baseline.ProjectVersion, project.Version, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CASE_BASELINE_OWNER_MISMATCH",
                $"Case workflow baseline '{baselinePath}' belongs to project version '{baseline.ProjectVersion}', not '{project.Version}'.", property: "projectVersion", file: baselinePath);
        if (!string.Equals(baseline.FixtureId, fixture.Id, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(baseline.CaseId, nativeCase.Id, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CASE_BASELINE_OWNER_MISMATCH",
                $"Case workflow baseline '{baselinePath}' belongs to fixture '{baseline.FixtureId}' and case '{baseline.CaseId}', not the requested native IDs.",
                property: "fixtureId/caseId", file: baselinePath);

        var appliedDigest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(appliedPath)));
        if (!string.Equals(baseline.AppliedMarkdownSha256, appliedDigest, StringComparison.Ordinal))
            throw new AuthoringException("CASE_BASELINE_APPLIED_DIGEST_MISMATCH",
                $"Case workflow baseline '{baselinePath}' records applied.md digest '{baseline.AppliedMarkdownSha256}', but the current exact applied.md bytes hash to '{appliedDigest}'. Rebuild the baseline only through a newly approved apply.",
                property: "appliedMarkdownSha256", file: appliedPath);

        var appliedDocument = ReadDocument(appliedPath, DraftKind.Case, fixture.Id)
            ?? throw new AuthoringException("CASE_BASELINE_APPLIED_MISSING",
                $"Case workflow baseline '{baselinePath}' has no applied.md document to verify its step associations.", property: "appliedMarkdownSha256");
        var appliedStepKeys = (appliedDocument.Draft.Associations ?? []).Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        ValidateBaselineSteps(fixture.Id, nativeCase.Id, baseline, baselinePath, appliedStepKeys);
        return new CaseWorkflowBaselineReadback(baseline, CaseWorkflowBaselineStatus.Available);
    }

    private static void ValidateBaselineSteps(string fixtureId, string caseId, CaseWorkflowBaseline baseline,
        string baselinePath, IReadOnlySet<string> appliedStepKeys)
    {
        if (baseline.Steps is null)
            throw new AuthoringException("CASE_BASELINE_INVALID", $"Case workflow baseline '{baselinePath}' has no steps collection.", property: "steps", file: baselinePath);
        if (baseline.Steps.Any(step => step is null || string.IsNullOrWhiteSpace(step.SpecStepKey) ||
                string.IsNullOrWhiteSpace(step.ProvenanceKey) || string.IsNullOrWhiteSpace(step.NativeComponentId) || step.ComponentOrder < 0) ||
            baseline.Steps.Select(step => step.ProvenanceKey).Distinct(StringComparer.Ordinal).Count() != baseline.Steps.Count ||
            baseline.Steps.Select(step => step.NativeComponentId).Distinct(StringComparer.Ordinal).Count() != baseline.Steps.Count)
            throw new AuthoringException("CASE_BASELINE_INVALID", $"Case workflow baseline '{baselinePath}' has an empty or duplicate provenance key/native component owner, or a negative component order.", property: "steps", file: baselinePath);

        foreach (var group in baseline.Steps.GroupBy(step => step.SpecStepKey, StringComparer.Ordinal))
        {
            if (!appliedStepKeys.Contains(group.Key))
                throw new AuthoringException("CASE_BASELINE_STEP_KEY_NOT_IN_APPLIED",
                    $"Baseline step key '{group.Key}' is not present in the applied case specification '{Path.Combine(Path.GetDirectoryName(baselinePath)!, "applied.md")}'.",
                    group.Key, "specStepKey", baselinePath);
            var ordered = group.Select(step => step.ComponentOrder).Order().ToArray();
            if (!ordered.SequenceEqual(Enumerable.Range(0, ordered.Length)))
                throw new AuthoringException("CASE_BASELINE_COMPONENT_ORDER_INVALID",
                    $"Native component mappings for spec step '{group.Key}' must have distinct contiguous componentOrder values starting at zero.",
                    group.Key, "componentOrder", baselinePath);
        }

        var scriptDigests = new Dictionary<string, string>(StringComparer.Ordinal);
        var capturedComponentOwners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in baseline.Steps)
        {
            if (!string.Equals(step.OwnerScope, "testExecution", StringComparison.Ordinal) ||
                !string.Equals(step.OwnerFixtureId, fixtureId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(step.OwnerCaseId, caseId, StringComparison.OrdinalIgnoreCase))
                throw new AuthoringException("CASE_BASELINE_STEP_OWNER_MISMATCH",
                    $"Baseline step '{step.SpecStepKey}' has an owner mismatch: it claims scope '{step.OwnerScope}', fixture '{step.OwnerFixtureId}', and case '{step.OwnerCaseId}'; expected testExecution for fixture '{fixtureId}' and case '{caseId}'.",
                    step.SpecStepKey, "owner", baselinePath);

            if (!step.ProvenanceKey.StartsWith(caseId + "/", StringComparison.Ordinal) ||
                step.ProvenanceKey.Length == caseId.Length + 1)
                throw new AuthoringException("CASE_BASELINE_STEP_OWNER_MISMATCH",
                    $"Baseline step '{step.SpecStepKey}' has provenance key '{step.ProvenanceKey}' outside selected case '{caseId}'.",
                    step.SpecStepKey, "provenanceKey", baselinePath);

            var associatedSpecStepKey = string.IsNullOrWhiteSpace(step.ProvenanceScenarioStepKey)
                ? step.ProvenanceKey[(caseId.Length + 1)..]
                : step.ProvenanceScenarioStepKey;
            if (!string.Equals(associatedSpecStepKey, step.SpecStepKey, StringComparison.Ordinal))
                throw new AuthoringException("CASE_BASELINE_STEP_ASSOCIATION_MISMATCH",
                    $"Baseline provenance '{step.ProvenanceKey}' maps to stable step key '{associatedSpecStepKey}', not applied step key '{step.SpecStepKey}'.",
                    step.SpecStepKey, "provenanceScenarioStepKey", baselinePath);

            if (step.ReferencedScripts is null ||
                step.ReferencedScripts.Any(script => script is null || string.IsNullOrWhiteSpace(script.Reference) ||
                    !IsSafeVersionRelativeScriptPath(script.VersionRelativePath) || !Sha256Digest.IsMatch(script.Sha256)) ||
                step.ReferencedScripts.Select(script => script.Reference).Distinct(StringComparer.Ordinal).Count() != step.ReferencedScripts.Count)
                throw new AuthoringException("CASE_BASELINE_STEP_OWNER_MISMATCH",
                    $"Baseline step '{step.SpecStepKey}' has invalid or duplicate script references; record each actor/scripted-argument reference with a safe version-relative path and SHA-256 digest.",
                    step.SpecStepKey, "referencedScripts", baselinePath);

            foreach (var script in step.ReferencedScripts)
            {
                if (scriptDigests.TryGetValue(script.VersionRelativePath, out var priorDigest) &&
                    !string.Equals(priorDigest, script.Sha256, StringComparison.Ordinal))
                    throw new AuthoringException("CASE_BASELINE_SCRIPT_CONFLICT",
                        $"Baseline maps script '{script.VersionRelativePath}' to conflicting saved digests.", step.SpecStepKey, "referencedScripts", baselinePath);
                scriptDigests[script.VersionRelativePath] = script.Sha256;
            }

            if (step.OwnedComponents is null)
                throw new AuthoringException("CASE_BASELINE_COMPONENT_OWNERSHIP_INVALID",
                    $"Baseline step '{step.SpecStepKey}' has no ownedComponents collection.", step.SpecStepKey, "ownedComponents", baselinePath);
            if (step.MappedChildActions is null || step.MappedChildActions.Any(child => child is null ||
                    string.IsNullOrWhiteSpace(child.SpecStepKey) || string.IsNullOrWhiteSpace(child.ProvenanceKey) ||
                    string.IsNullOrWhiteSpace(child.NativeComponentId) || string.IsNullOrWhiteSpace(child.ParentSlotName) ||
                    child.ExecutionOrder < 0 || child.HierarchyOrder < 0))
                throw new AuthoringException("CASE_BASELINE_CHILD_ACTION_INVALID",
                    $"Baseline step '{step.SpecStepKey}' has an invalid mapped child action relationship.", step.SpecStepKey, "mappedChildActions", baselinePath);
            if (step.MappedChildActions.Select(child => child.ProvenanceKey).Distinct(StringComparer.Ordinal).Count() != step.MappedChildActions.Count)
                throw new AuthoringException("CASE_BASELINE_CHILD_ACTION_INVALID",
                    $"Baseline step '{step.SpecStepKey}' repeats a mapped child action relationship.", step.SpecStepKey, "mappedChildActions", baselinePath);
            foreach (var component in step.OwnedComponents)
            {
                if (component is null || string.IsNullOrWhiteSpace(component.NativeComponentId) ||
                    string.IsNullOrWhiteSpace(component.OwnerProvenanceKey) ||
                    !string.Equals(component.OwnerProvenanceKey, step.ProvenanceKey, StringComparison.Ordinal) ||
                    component.OwnershipKind is not ("action" or "control-wrapper" or "builder-wrapper") ||
                    string.IsNullOrWhiteSpace(component.NativeComponentType) || component.HierarchyOrder < 0 || component.ProcessOrder < 0 ||
                    (component.OwnershipKind == "action" && !string.Equals(component.NativeComponentId, step.NativeComponentId, StringComparison.Ordinal)) ||
                    !capturedComponentOwners.TryAdd(component.NativeComponentId, step.ProvenanceKey))
                    throw new AuthoringException("CASE_BASELINE_COMPONENT_OWNERSHIP_INVALID",
                        $"Baseline step '{step.SpecStepKey}' contains an invalid, conflicting, or duplicated owned native component mapping.", step.SpecStepKey, "ownedComponents", baselinePath);
                try
                {
                    using var ownedContent = System.Text.Json.JsonDocument.Parse(component.NativeContentJson);
                    if (ownedContent.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object ||
                        !ownedContent.RootElement.TryGetProperty("Id", out var ownedId) ||
                        !string.Equals(ownedId.GetString(), component.NativeComponentId, StringComparison.Ordinal))
                        throw new FormatException("Owned native component content must be an object whose Id matches nativeComponentId.");
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException or ArgumentNullException)
                {
                    throw new AuthoringException("CASE_BASELINE_CONTENT_INVALID",
                        $"Saved owned native content for step '{step.SpecStepKey}' is invalid: {ex.Message}", step.SpecStepKey, "ownedComponents.nativeContentJson", baselinePath);
                }
                if (component.ReferencedScripts is null || component.ReferencedScripts.Any(script => script is null ||
                        string.IsNullOrWhiteSpace(script.Reference) || !IsSafeVersionRelativeScriptPath(script.VersionRelativePath) ||
                        !Sha256Digest.IsMatch(script.Sha256)))
                    throw new AuthoringException("CASE_BASELINE_SCRIPT_INVALID",
                        $"Owned component '{component.NativeComponentId}' has an invalid saved script path or digest.", step.SpecStepKey, "ownedComponents.referencedScripts", baselinePath);
                foreach (var script in component.ReferencedScripts)
                {
                    if (scriptDigests.TryGetValue(script.VersionRelativePath, out var priorDigest) &&
                        !string.Equals(priorDigest, script.Sha256, StringComparison.Ordinal))
                        throw new AuthoringException("CASE_BASELINE_SCRIPT_CONFLICT",
                            $"Baseline maps script '{script.VersionRelativePath}' to conflicting saved digests.", step.SpecStepKey, "ownedComponents.referencedScripts", baselinePath);
                    scriptDigests[script.VersionRelativePath] = script.Sha256;
                }
            }
            if (step.OwnedComponents.Count > 0 && !step.OwnedComponents.Any(component =>
                    component.OwnershipKind == "action" && component.NativeComponentId == step.NativeComponentId))
                throw new AuthoringException("CASE_BASELINE_COMPONENT_OWNERSHIP_INVALID",
                    $"Baseline step '{step.SpecStepKey}' must include its mapped actor in ownedComponents.", step.SpecStepKey, "ownedComponents", baselinePath);

            try
            {
                using var content = System.Text.Json.JsonDocument.Parse(step.NativeContentJson);
                if (content.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object ||
                    !content.RootElement.TryGetProperty("Id", out var componentId) ||
                    !string.Equals(componentId.GetString(), step.NativeComponentId, StringComparison.Ordinal))
                    throw new FormatException("Saved native content must be an object whose Id matches nativeComponentId.");
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException or ArgumentNullException)
            {
                throw new AuthoringException("CASE_BASELINE_CONTENT_INVALID",
                    $"Saved native content for step '{step.SpecStepKey}' is invalid: {ex.Message}", step.SpecStepKey, "nativeContentJson", baselinePath);
            }
        }

        var stepsByProvenance = baseline.Steps.ToDictionary(step => step.ProvenanceKey, StringComparer.Ordinal);
        foreach (var step in baseline.Steps)
        foreach (var child in step.MappedChildActions)
            if (!stepsByProvenance.TryGetValue(child.ProvenanceKey, out var childStep) ||
                !string.Equals(childStep.NativeComponentId, child.NativeComponentId, StringComparison.Ordinal) ||
                !string.Equals(childStep.SpecStepKey, child.SpecStepKey, StringComparison.Ordinal) ||
                string.Equals(child.ProvenanceKey, step.ProvenanceKey, StringComparison.Ordinal))
                throw new AuthoringException("CASE_BASELINE_CHILD_ACTION_INVALID",
                    $"Baseline step '{step.SpecStepKey}' points to missing or conflicting mapped child action '{child.ProvenanceKey}'.",
                    step.SpecStepKey, "mappedChildActions", baselinePath);
    }

    private static bool IsSafeVersionRelativeScriptPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || path[0] == '/' ||
            Path.IsPathRooted(path) || path.Contains(':')) return false;
        var segments = path.Split('/');
        return segments.All(segment => segment.Length > 0 && segment is not ("." or ".."));
    }

    private static SpecificationReadback ReadPair(string editablePath, string appliedPath, DraftKind expectedKind, string fixtureId)
    {
        // The editable file may contain enrichment that has become stale after QA changed
        // the step list. Preserve its current QA content and report the stale details without
        // treating them as an applied baseline. The applied snapshot remains strict.
        var editable = ReadEditableDocument(editablePath, expectedKind);
        var applied = ReadDocument(appliedPath, expectedKind, fixtureId);
        return new SpecificationReadback(editable, applied,
            applied is null ? AppliedSpecificationSnapshotStatus.Missing : AppliedSpecificationSnapshotStatus.Available);
    }

    private static StoredSpecificationDocument? ReadEditableDocument(string path, DraftKind expectedKind)
    {
        if (!File.Exists(path)) return null;
        var source = File.ReadAllText(path);
        try
        {
            var enriched = MarkdownDraftReader.ReadEnriched(source, path);
            if (enriched.Kind != expectedKind)
                throw new AuthoringException("SPECIFICATION_KIND_MISMATCH", $"Stored specification '{path}' is a {enriched.Kind}, expected {expectedKind}.");
            return new StoredSpecificationDocument(path, source, enriched);
        }
        catch (MarkdownDraftException ex)
        {
            var current = MarkdownDraftReader.Read(source, path);
            if (current.Kind != expectedKind)
                throw new AuthoringException("SPECIFICATION_KIND_MISMATCH", $"Stored specification '{path}' is a {current.Kind}, expected {expectedKind}.");
            return new StoredSpecificationDocument(path, source, current, ex.Message);
        }
    }

    private static StoredSpecificationDocument? ReadDocument(string path, DraftKind expectedKind, string fixtureId)
    {
        if (!File.Exists(path)) return null;
        var source = File.ReadAllText(path);
        var draft = MarkdownDraftReader.ReadEnriched(source, path);
        if (draft.Kind != expectedKind)
            throw new AuthoringException("SPECIFICATION_KIND_MISMATCH", $"Stored specification '{path}' is a {draft.Kind}, expected {expectedKind}.");
        if (expectedKind == DraftKind.Case && draft.FixtureNativeId is not null &&
            !string.Equals(draft.FixtureNativeId, fixtureId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SPEC_CASE_FIXTURE_MISMATCH",
                $"Applied case snapshot '{path}' identifies fixture '{draft.FixtureNativeId}', which does not match resolved fixture '{fixtureId}'.");
        return new StoredSpecificationDocument(path, source, draft);
    }

    private static void ValidateId(string id, string kind)
    {
        if (string.IsNullOrWhiteSpace(id) || !NativeId.IsMatch(id) || id is "." or "..")
            throw new AuthoringException("SPEC_NATIVE_ID_INVALID", $"The supplied native {kind} ID is not a safe path segment.");
    }
}
