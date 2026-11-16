using System.Text.RegularExpressions;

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
