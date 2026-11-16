using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pixel.Automation.Authoring;

public enum DraftKind { Case, Fixture }

public enum FixtureLifecycleScope { SetupOnce, SetupPerRow, TeardownPerRow, TeardownOnce }

public sealed record DraftStep(string Text, int SourceLine, FixtureLifecycleScope? LifecycleScope = null);

public enum DraftExpectedKind { Literal, RowField }
public enum DraftDataSourceSelection { Unspecified, None, Selected }
public sealed record DraftStepAssociation(string Key, string Scope, int DisplayNumber, string Fingerprint, int SourceLine);
public sealed record DraftCheck(string Key, string StepKey, string Observable, string Comparison,
    DraftExpectedKind ExpectedKind, JsonElement? Literal, string? RowField, int SourceLine);
public sealed record DraftControlBinding(string LogicalKey, string Label, IReadOnlyList<string> UsedByStepKeys,
    string NativeControlId, int SourceLine);
public sealed record DraftApplicationBinding(string Name, string NativeApplicationId,
    IReadOnlyList<DraftControlBinding> Controls, int SourceLine);
public sealed record DraftDataSource(string Name, string NativeId, int SourceLine);
public sealed record MarkdownDraft(DraftKind Kind, string Title, string SourceText, IReadOnlyList<DraftStep> Steps,
    string? SpecificationKey = null, string? FixtureReference = null, string? FixtureSpecKey = null, string? FixtureNativeId = null,
    DraftDataSource? DataSource = null, DraftDataSourceSelection DataSourceSelection = DraftDataSourceSelection.Unspecified,
    IReadOnlyList<DraftStepAssociation>? Associations = null,
    IReadOnlyList<DraftCheck>? Checks = null, IReadOnlyList<DraftApplicationBinding>? Applications = null);

public enum DraftRevisionChangeKind { Added, Removed, UncertainRewrite }
public sealed record DraftRevisionStep(DraftStep Step, string? Key);
public sealed record DraftRevisionChange(DraftRevisionChangeKind Kind, DraftRevisionStep? Previous, DraftRevisionStep? Current);
public sealed record DraftPendingReview(string StepKey, IReadOnlyList<DraftCheck> Checks, IReadOnlyList<(string ApplicationId, DraftControlBinding Binding)> Bindings);
public sealed record MarkdownDraftComparison(MarkdownDraft Current, IReadOnlyList<DraftRevisionStep> OrderedSteps,
    IReadOnlyList<DraftRevisionChange> Changes, IReadOnlyList<string> Clarifications, IReadOnlyList<DraftPendingReview> PendingReviews);

public sealed class MarkdownDraftException(string file, int line, string message)
    : Exception($"{file}({line}): {message}")
{
    public string File { get; } = file;
    public int Line { get; } = line;
}

public static partial class MarkdownDraftReader
{
    private static readonly Regex OrderedStep = new(@"^(\s*)(\d+)\.\s+(.+)$", RegexOptions.Compiled);

    public static MarkdownDraftComparison Compare(string previousEnriched, string currentDraft, string fileName = "<memory>")
    {
        var previous = ReadEnriched(previousEnriched, fileName);
        var current = Read(currentDraft, fileName);
        var previousAssociations = previous.Associations ?? [];
        var currentSteps = current.Steps.Select(step => (Step: step, Scope: Scope(step), Fingerprint: Fingerprint(Scope(step), step.Text))).ToArray();
        var previousSteps = previous.Steps.Select(step => (Step: step, Scope: Scope(step), Fingerprint: Fingerprint(Scope(step), step.Text),
            Key: previousAssociations.SingleOrDefault(map => map.Scope == Scope(step) && map.Fingerprint == Fingerprint(Scope(step), step.Text))?.Key)).ToArray();
        var changes = new List<DraftRevisionChange>();
        var clarifications = new List<string>();
        var usedPrevious = new HashSet<int>();
        var ordered = new List<DraftRevisionStep>();
        foreach (var step in currentSteps)
        {
            var matches = previousSteps.Select((value, index) => (value, index))
                .Where(item => item.value.Scope == step.Scope && item.value.Fingerprint == step.Fingerprint).ToArray();
            var currentMatches = currentSteps.Count(candidate => candidate.Scope == step.Scope && candidate.Fingerprint == step.Fingerprint);
            if (matches.Length == 1 && currentMatches == 1)
            {
                usedPrevious.Add(matches[0].index);
                ordered.Add(new DraftRevisionStep(step.Step, matches[0].value.Key));
                continue;
            }
            ordered.Add(new DraftRevisionStep(step.Step, null));
            if (matches.Length > 1 || currentMatches > 1)
            {
                clarifications.Add($"Current step at line {step.Step.SourceLine} is duplicated or matches multiple previous steps in scope '{step.Scope}'.");
                changes.Add(new DraftRevisionChange(DraftRevisionChangeKind.UncertainRewrite, null, new DraftRevisionStep(step.Step, null)));
            }
        }
        var unmatchedPrevious = previousSteps.Select((value, index) => (value, index)).Where(item => !usedPrevious.Contains(item.index)).ToArray();
        var unmatchedCurrent = ordered.Where(step => step.Key is null).ToArray();
        foreach (var item in unmatchedPrevious)
        {
            if (!unmatchedCurrent.Any(step => Scope(step.Step) == item.value.Scope))
                changes.Add(new DraftRevisionChange(DraftRevisionChangeKind.Removed, new DraftRevisionStep(item.value.Step, item.value.Key), null));
            else
            {
                clarifications.Add($"Previous step '{item.value.Key}' may have been rewritten in scope '{item.value.Scope}'.");
                changes.Add(new DraftRevisionChange(DraftRevisionChangeKind.UncertainRewrite, new DraftRevisionStep(item.value.Step, item.value.Key), null));
            }
        }
        foreach (var currentStep in unmatchedCurrent)
            if (!changes.Any(change => change.Current?.Step == currentStep.Step))
                if (unmatchedPrevious.Any(step => step.value.Scope == Scope(currentStep.Step)))
                    changes.Add(new DraftRevisionChange(DraftRevisionChangeKind.UncertainRewrite, null, currentStep));
                else changes.Add(new DraftRevisionChange(DraftRevisionChangeKind.Added, null, currentStep));
        var affectedKeys = changes.Where(change => change.Kind is DraftRevisionChangeKind.UncertainRewrite or DraftRevisionChangeKind.Removed)
            .Select(change => change.Previous?.Key).Where(key => key is not null).ToHashSet(StringComparer.Ordinal);
        var pending = affectedKeys.Select(key => new DraftPendingReview(key!, (previous.Checks ?? []).Where(check => check.StepKey == key).ToArray(),
            (previous.Applications ?? []).SelectMany(app => app.Controls.Where(binding => binding.UsedByStepKeys.Contains(key!, StringComparer.Ordinal))
                .Select(binding => (app.NativeApplicationId, binding))).ToArray())).ToArray();
        return new MarkdownDraftComparison(current, ordered, changes, clarifications, pending);
    }

    public static MarkdownDraft Read(string source, string fileName = "<memory>")
    {
        ArgumentNullException.ThrowIfNull(source);
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var titleLine = Array.FindIndex(lines, line => line.StartsWith("# ", StringComparison.Ordinal));
        if (titleLine < 0) throw new MarkdownDraftException(fileName, 1, "Expected a level-one title.");
        var title = lines[titleLine][2..].Trim();
        if (title.Length == 0) throw new MarkdownDraftException(fileName, titleLine + 1, "Title cannot be empty.");

        var sections = new List<(string Name, int Line)>();
        for (var i = titleLine + 1; i < lines.Length; i++)
            if (lines[i].StartsWith("## ", StringComparison.Ordinal)) sections.Add((lines[i][3..].Trim(), i));

        var hasStepsHeading = sections.FirstOrDefault(section => section.Name.Equals("Steps", StringComparison.OrdinalIgnoreCase));
        var lifecycleHeading = sections.FirstOrDefault(section => Lifecycle(section.Name) is not null);
        if (hasStepsHeading.Name is not null && lifecycleHeading.Name is not null)
            throw new MarkdownDraftException(fileName, Math.Max(hasStepsHeading.Line, lifecycleHeading.Line) + 1,
                "A draft cannot combine a Steps section with fixture lifecycle sections.");

        if (hasStepsHeading.Name is not null)
        {
            var bareStepLine = Array.FindIndex(lines, titleLine + 1, line => OrderedStep.IsMatch(line));
            if (bareStepLine >= 0 && bareStepLine < hasStepsHeading.Line)
                throw new MarkdownDraftException(fileName, hasStepsHeading.Line + 1, "A draft cannot combine a bare step list with a Steps section.");
        }

        var fixture = lifecycleHeading.Name is not null;
        var kind = fixture ? DraftKind.Fixture : DraftKind.Case;
        var steps = new List<DraftStep>();
        if (!fixture && !sections.Any(section => section.Name.Equals("Steps", StringComparison.OrdinalIgnoreCase)))
        {
            var enrichmentStart = Array.FindIndex(lines, titleLine + 1, line => line.StartsWith("## Agent step map", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("## Review details", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("## Controls and prefabs", StringComparison.OrdinalIgnoreCase));
            ReadRange(lines, titleLine + 1, enrichmentStart < 0 ? lines.Length : enrichmentStart, null, steps, fileName);
        }

        foreach (var section in sections)
        {
            var lifecycle = Lifecycle(section.Name);
            if (fixture && lifecycle is null) continue;
            if (!fixture && !section.Name.Equals("Steps", StringComparison.OrdinalIgnoreCase)) continue;
            var end = sections.Where(next => next.Line > section.Line).Select(next => next.Line).DefaultIfEmpty(lines.Length).Min();
            ReadRange(lines, section.Line + 1, end, lifecycle, steps, fileName);
        }
        return new MarkdownDraft(kind, title, source, steps);
    }

    public static MarkdownDraft ReadEnriched(string source, string fileName = "<memory>")
    {
        var draft = Read(source, fileName);
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var normalizedSource = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var marker = Regex.Match(normalizedSource, @"(?m)^<!--\s*pixel-spec\s+v1\s+(case|fixture)\s+([A-Za-z0-9._-]+)\s*-->");
        if (!marker.Success) throw new MarkdownDraftException(fileName, 1, "Expected a pixel-spec v1 enrichment marker.");
        var kind = marker.Groups[1].Value == "case" ? DraftKind.Case : DraftKind.Fixture;
        if (kind != draft.Kind) throw new MarkdownDraftException(fileName, LineOf(normalizedSource, marker.Index), "Enrichment kind does not match the draft structure.");

        string? fixtureName = null, fixtureKey = null, fixtureId = null;
        DraftDataSource? dataSource = null;
        var fixtureMatch = Regex.Match(normalizedSource, @"(?m)^Fixture:\s*(?<name>.+?)\s+\(`(?<key>[^`]+)`(?:,[^\n]*?native ID:\s*`(?<id>[^`]+)`)?\)\s*$");
        if (fixtureMatch.Success) { fixtureName = fixtureMatch.Groups["name"].Value.Trim(); fixtureKey = fixtureMatch.Groups["key"].Value; fixtureId = fixtureMatch.Groups["id"].Success ? fixtureMatch.Groups["id"].Value : null; }
        else if (kind == DraftKind.Case)
        {
            var fixtureLine = Regex.Match(normalizedSource, @"(?m)^Fixture:");
            throw new MarkdownDraftException(fileName, fixtureLine.Success ? LineOf(normalizedSource, fixtureLine.Index) : 1,
                "Case enrichment must identify its fixture with a name and stable key.");
        }
        var dataMatch = Regex.Match(normalizedSource, @"(?m)^Data source:\s*(.+?)\s+\(`([^`]+)`\)\s*$");
        if (dataMatch.Success) dataSource = new DraftDataSource(dataMatch.Groups[1].Value.Trim(), dataMatch.Groups[2].Value, LineOf(normalizedSource, dataMatch.Index));
        else if (Regex.Match(normalizedSource, @"(?m)^Data source:\s*None\s*$").Success) { }
        else if (Regex.Match(normalizedSource, @"(?m)^Data source:").Success)
        {
            var invalid = Regex.Match(normalizedSource, @"(?m)^Data source:");
            throw new MarkdownDraftException(fileName, LineOf(normalizedSource, invalid.Index), "Data source must include its name and native ID in parentheses.");
        }

        var associations = ParseAssociations(lines, fileName);
        ValidateAssociations(draft.Steps, associations, fileName);
        var applications = ParseBindings(lines, associations, fileName);
        var checks = ParseChecks(lines, associations, applications, fileName);
        return draft with { SpecificationKey = marker.Groups[2].Value, FixtureReference = fixtureName, FixtureSpecKey = fixtureKey,
            FixtureNativeId = fixtureId, DataSource = dataSource,
            DataSourceSelection = dataSource is null ? (Regex.IsMatch(normalizedSource, @"(?m)^Data source:\s*None\s*$") ? DraftDataSourceSelection.None : DraftDataSourceSelection.Unspecified) : DraftDataSourceSelection.Selected,
            Associations = associations, Checks = checks, Applications = applications };
    }

    private static List<DraftStepAssociation> ParseAssociations(string[] lines, string fileName)
    {
        var heading = FindHeading(lines, "Agent step map");
        if (heading < 0) throw new MarkdownDraftException(fileName, 1, "Missing 'Agent step map' section.");
        var result = new List<DraftStepAssociation>();
        var headerSeen = false;
        for (var i = heading + 1; i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal); i++)
        {
            if (!IsTableRow(lines[i])) continue;
            var cells = Cells(lines[i]);
            if (cells.Count == 0) continue;
            if (cells[0] == "Step key")
            {
                if (!cells.SequenceEqual(new[] { "Step key", "Source", "Fingerprint" }))
                    throw new MarkdownDraftException(fileName, i + 1, "Step map headers are invalid.");
                if (i + 1 >= lines.Length || !IsSeparatorRow(lines[i + 1], cells.Count))
                    throw new MarkdownDraftException(fileName, i + 1 < lines.Length && IsPipeRow(lines[i + 1]) ? i + 2 : i + 1,
                        "Step map separator must contain one separator cell for each header.");
                headerSeen = true;
                continue;
            }
            if (!headerSeen) throw new MarkdownDraftException(fileName, i + 1, "Step map is missing its header row.");
            if (cells.Count != 3) throw new MarkdownDraftException(fileName, i + 1, "Step map rows require Step key, Source, and Fingerprint columns.");
            var src = Regex.Match(cells[1], @"^(case|setup once|setup for each data row|teardown for each data row|teardown once),\s*step\s+(\d+)$", RegexOptions.IgnoreCase);
            if (!src.Success || !int.TryParse(src.Groups[2].Value, out var number) || number < 1)
                throw new MarkdownDraftException(fileName, i + 1, "Invalid step source; expected '<scope>, step <number>'.");
            var key = Code(cells[0]); var fingerprint = Code(cells[2]);
            if (string.IsNullOrWhiteSpace(key)) throw new MarkdownDraftException(fileName, i + 1, "Step key cannot be empty.");
            if (!Regex.IsMatch(fingerprint, @"^sha256:[0-9a-fA-F]{64}$")) throw new MarkdownDraftException(fileName, i + 1, "Fingerprint must be sha256 followed by 64 hexadecimal characters.");
            result.Add(new DraftStepAssociation(key, NormalizeScope(src.Groups[1].Value), number, fingerprint.ToLowerInvariant(), i + 1));
        }
        return result;
    }

    private static void ValidateAssociations(IReadOnlyList<DraftStep> steps, List<DraftStepAssociation> maps, string fileName)
    {
        foreach (var duplicate in maps.GroupBy(m => m.Key, StringComparer.Ordinal).Where(g => g.Count() > 1))
            throw new MarkdownDraftException(fileName, duplicate.Skip(1).First().SourceLine, $"Duplicate step key '{duplicate.Key}'.");
        var claimed = new Dictionary<int, DraftStepAssociation>();
        foreach (var map in maps)
        {
            var matches = steps.Select((step, index) => (step, index))
                .Where(x => Scope(x.step) == map.Scope && Fingerprint(map.Scope, x.step.Text) == map.Fingerprint).ToArray();
            if (matches.Length == 0) throw new MarkdownDraftException(fileName, map.SourceLine, $"Stale step association '{map.Key}'; no current step matches its scope and fingerprint.");
            if (matches.Length > 1) throw new MarkdownDraftException(fileName, map.SourceLine, $"Ambiguous step association '{map.Key}'; identical steps share its scope and fingerprint.");
            if (claimed.TryGetValue(matches[0].index, out var prior))
                throw new MarkdownDraftException(fileName, map.SourceLine, $"Step association '{map.Key}' and '{prior.Key}' claim the same current step.");
            claimed.Add(matches[0].index, map);
        }
        for (var i = 0; i < steps.Count; i++)
            if (!claimed.ContainsKey(i)) throw new MarkdownDraftException(fileName, steps[i].SourceLine, "Current QA step has no unique agent step key.");
    }

    private static List<DraftCheck> ParseChecks(string[] lines, List<DraftStepAssociation> maps, List<DraftApplicationBinding> applications, string fileName)
    {
        var heading = FindHeading(lines, "Review details");
        if (heading < 0) throw new MarkdownDraftException(fileName, 1, "Missing 'Review details' section.");
        var result = new List<DraftCheck>(); var keys = new HashSet<string>(StringComparer.Ordinal);
        var headerSeen = false;
        for (var i = heading + 1; i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal); i++)
        {
            if (!IsTableRow(lines[i])) continue;
            var c = Cells(lines[i]);
            if (c.Count == 0) continue;
            if (c[0] == "Step key")
            {
                if (!c.SequenceEqual(new[] { "Step key", "Observe", "Compare", "Expected" }))
                    throw new MarkdownDraftException(fileName, i + 1, "Review details table headers are invalid.");
                if (i + 1 >= lines.Length || !IsSeparatorRow(lines[i + 1], c.Count))
                    throw new MarkdownDraftException(fileName, i + 1 < lines.Length && IsPipeRow(lines[i + 1]) ? i + 2 : i + 1,
                        "Review details separator must contain one separator cell for each header.");
                headerSeen = true;
                continue;
            }
            if (!headerSeen) throw new MarkdownDraftException(fileName, i + 1, "Review details table is missing its header row.");
            if (c.Count != 4) throw new MarkdownDraftException(fileName, i + 1, "Check rows require Step key, Observe, Compare, and Expected columns.");
            var key = Code(c[0]);
            if (!maps.Any(m => m.Key == key)) throw new MarkdownDraftException(fileName, i + 1, $"Check refers to unknown step key '{key}'.");
            if (!keys.Add(key)) throw new MarkdownDraftException(fileName, i + 1, $"Duplicate check for step key '{key}'.");
            var expected = c[3]; DraftExpectedKind expectedKind; JsonElement? literal = null; string? field = null;
            var row = Regex.Match(expected, @"^Row field\s+`([^`]+)`$");
            if (row.Success) { expectedKind = DraftExpectedKind.RowField; field = row.Groups[1].Value; }
            else if (expected.StartsWith("Literal:", StringComparison.Ordinal))
            {
                expectedKind = DraftExpectedKind.Literal;
                try { using var doc = JsonDocument.Parse(expected[8..].Trim()); literal = doc.RootElement.Clone(); }
                catch (JsonException) { throw new MarkdownDraftException(fileName, i + 1, "Literal expectation must contain a valid JSON value after 'Literal:'."); }
            }
            else throw new MarkdownDraftException(fileName, i + 1, "Expected must be 'Row field `name`' or 'Literal: <JSON value>'.");
            if (string.IsNullOrWhiteSpace(c[1]) || string.IsNullOrWhiteSpace(c[2])) throw new MarkdownDraftException(fileName, i + 1, "Check observable and comparison cannot be empty.");
            if (c[2] is not ("equals" or "contains" or "visible" or "present" or "count"))
                throw new MarkdownDraftException(fileName, i + 1, $"Unsupported comparison '{c[2]}'.");
            foreach (Match reference in Regex.Matches(c[1], @"`([^`]+)`"))
            {
                var target = reference.Groups[1].Value;
                var resolved = applications.SelectMany(app => app.Controls)
                    .Count(control => control.LogicalKey == target && control.UsedByStepKeys.Contains(key, StringComparer.Ordinal));
                if (resolved != 1) throw new MarkdownDraftException(fileName, i + 1, $"Observable control '{target}' must resolve to exactly one binding used by step '{key}'.");
            }
            result.Add(new DraftCheck(key, key, c[1], c[2], expectedKind, literal, field, i + 1));
        }
        return result;
    }

    private static List<DraftApplicationBinding> ParseBindings(string[] lines, List<DraftStepAssociation> maps, string fileName)
    {
        var heading = FindHeading(lines, "Controls and prefabs");
        if (heading < 0) throw new MarkdownDraftException(fileName, 1, "Missing 'Controls and prefabs' section.");
        var apps = new List<DraftApplicationBinding>();
        var sectionEnd = Array.FindIndex(lines, heading + 1, line => line.StartsWith("## ", StringComparison.Ordinal));
        if (sectionEnd < 0) sectionEnd = lines.Length;
        for (var i = heading + 1; i < sectionEnd; i++)
        {
            var app = Regex.Match(lines[i], @"^### Application:\s*(.+?)\s*$");
            if (!app.Success)
            {
                if (lines[i].StartsWith("### ", StringComparison.Ordinal))
                    throw new MarkdownDraftException(fileName, i + 1, "Unsupported binding heading; expected '### Application: <name>'.");
                continue;
            }
            var appLine = i + 1; var end = Array.FindIndex(lines, i + 1, sectionEnd - i - 1, line => line.StartsWith("### ", StringComparison.Ordinal)); if (end < 0) end = sectionEnd;
            var prefabHeading = Array.FindIndex(lines, i + 1, end - i - 1, line => line.StartsWith("#### Prefabs", StringComparison.OrdinalIgnoreCase));
            if (prefabHeading >= 0) throw new MarkdownDraftException(fileName, prefabHeading + 1, "Prefab binding tables are not supported yet.");
            var otherBindingHeading = Array.FindIndex(lines, i + 1, end - i - 1, line => line.StartsWith("#### ", StringComparison.Ordinal) && !line.Equals("#### Controls", StringComparison.OrdinalIgnoreCase));
            if (otherBindingHeading >= 0) throw new MarkdownDraftException(fileName, otherBindingHeading + 1, "Unsupported binding subsection.");
            var appId = Regex.Match(string.Join("\n", lines, i + 1, end - i - 1), @"(?m)^Application ID:\s*`([^`]+)`\s*$");
            if (!appId.Success) throw new MarkdownDraftException(fileName, appLine, "Application binding is missing its native Application ID.");
            if (!Guid.TryParse(appId.Groups[1].Value, out _)) throw new MarkdownDraftException(fileName, appLine + 1, "Application ID must be a native GUID.");
            var controls = new List<DraftControlBinding>(); var controlHeading = Array.FindIndex(lines, i + 1, end - i - 1, line => line.StartsWith("#### Controls", StringComparison.Ordinal));
            if (controlHeading >= 0)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var headerSeen = false;
                for (var j = controlHeading + 1; j < end; j++)
                {
                    if (!IsTableRow(lines[j])) continue;
                    var c = Cells(lines[j]);
                    if (c.Count == 0) continue;
                    if (c[0] == "Logical key")
                    {
                        if (c.Any(v => v.Contains("version", StringComparison.OrdinalIgnoreCase)))
                            throw new MarkdownDraftException(fileName, j + 1, "Control binding tables must not contain version columns.");
                        if (!c.SequenceEqual(new[] { "Logical key", "Label", "Used by step keys", "Native control ID" }))
                            throw new MarkdownDraftException(fileName, j + 1, "Control binding headers are invalid.");
                        if (j + 1 >= end || !IsSeparatorRow(lines[j + 1], c.Count))
                            throw new MarkdownDraftException(fileName, j + 1 < end && IsPipeRow(lines[j + 1]) ? j + 2 : j + 1,
                                "Control table separator must contain one separator cell for each header.");
                        headerSeen = true;
                        continue;
                    }
                    if (!headerSeen) throw new MarkdownDraftException(fileName, j + 1, "Control binding table is missing its header row.");
                    if (c.Count != 4) throw new MarkdownDraftException(fileName, j + 1, "Control rows require Logical key, Label, Used by step keys, and Native control ID; version columns are not allowed.");
                    if (!seen.Add(c[0])) throw new MarkdownDraftException(fileName, j + 1, $"Duplicate logical control key '{c[0]}'.");
                    var used = c[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(Code).ToArray();
                    if (used.Length == 0 || used.Any(key => !maps.Any(m => m.Key == key))) throw new MarkdownDraftException(fileName, j + 1, "Control binding refers to an unknown or missing step key.");
                    var id = Code(c[3]); if (!Guid.TryParse(id, out _)) throw new MarkdownDraftException(fileName, j + 1, "Native control ID must be a GUID.");
                    controls.Add(new DraftControlBinding(c[0], c[1], used, id, j + 1));
                }
                if (controls.Count > 0 && !headerSeen)
                    throw new MarkdownDraftException(fileName, controlHeading + 1, "Control binding table is missing its header row.");
            }
            apps.Add(new DraftApplicationBinding(app.Groups[1].Value, appId.Groups[1].Value, controls, appLine));
        }
        if (apps.Count == 0) throw new MarkdownDraftException(fileName, heading + 1, "Enriched document must contain at least one application binding.");
        return apps;
    }

    private static int FindHeading(string[] lines, string name) => Array.FindIndex(lines, line => line.Equals("## " + name, StringComparison.OrdinalIgnoreCase));
    private static int LineOf(string normalizedSource, int charOffset) => normalizedSource[..Math.Min(charOffset, normalizedSource.Length)].Count(c => c == '\n') + 1;
    private static List<string> Cells(string line)
    {
        var row = line.Trim();
        if (row.StartsWith('|')) row = row[1..];
        if (row.EndsWith('|')) row = row[..^1];
        return row.Split('|').Select(cell => cell.Trim()).ToList();
    }
    private static bool IsTableRow(string line) => line.StartsWith('|') && line.EndsWith('|') && !Cells(line).All(cell => Regex.IsMatch(cell, @"^:?-{3,}:?$"));
    private static bool IsPipeRow(string line) => line.StartsWith('|') && line.EndsWith('|');
    private static bool IsSeparatorRow(string line, int expectedCells) => line.StartsWith('|') && line.EndsWith('|')
        && Cells(line) is var cells && cells.Count == expectedCells && cells.All(cell => Regex.IsMatch(cell, @"^:?-{3,}:?$"));
    private static string Code(string text) => Regex.Match(text, @"^`([^`]*)`$").Success ? Regex.Match(text, @"^`([^`]*)`$").Groups[1].Value : text;
    private static string NormalizeScope(string scope) => scope.ToLowerInvariant() switch { "case" => "case", "setup once" => "setup once", "setup for each data row" => "setup for each data row", "teardown for each data row" => "teardown for each data row", _ => "teardown once" };
    private static string Scope(DraftStep step) => step.LifecycleScope switch { null => "case", FixtureLifecycleScope.SetupOnce => "setup once", FixtureLifecycleScope.SetupPerRow => "setup for each data row", FixtureLifecycleScope.TeardownPerRow => "teardown for each data row", _ => "teardown once" };
    private static string Fingerprint(string scope, string text) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope + "\n" + text)));

    private static void ReadRange(string[] lines, int start, int end, FixtureLifecycleScope? scope,
        List<DraftStep> steps, string fileName)
    {
        var expectedNumber = 1;
        var listStarted = false;
        for (var i = start; i < end; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
            var match = OrderedStep.Match(line);
            if (match.Success)
            {
                if (match.Groups[1].Length != 0) throw new MarkdownDraftException(fileName, i + 1, "Nested ordered steps are not supported.");
                if (!int.TryParse(match.Groups[2].Value, out var number))
                    throw new MarkdownDraftException(fileName, i + 1, "Ordered step number is too large.");
                if (number != expectedNumber) throw new MarkdownDraftException(fileName, i + 1, $"Expected ordered-list item {expectedNumber}, found {number}.");
                steps.Add(new DraftStep(match.Groups[3].Value, i + 1, scope));
                expectedNumber++;
                listStarted = true;
                continue;
            }
            if (listStarted || Regex.IsMatch(line, @"^\s*\d+\s*[.)](?:\s|$)"))
                throw new MarkdownDraftException(fileName, i + 1, "Malformed ordered step. Use '1. Step text' with consecutive numbering.");
        }
    }

    private static FixtureLifecycleScope? Lifecycle(string heading) => heading.ToLowerInvariant() switch
    {
        "setup once" => FixtureLifecycleScope.SetupOnce,
        "setup for each data row" => FixtureLifecycleScope.SetupPerRow,
        "teardown for each data row" => FixtureLifecycleScope.TeardownPerRow,
        "teardown once" => FixtureLifecycleScope.TeardownOnce,
        _ => null
    };
}
