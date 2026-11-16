using NUnit.Framework;
using Pixel.Automation.Authoring;
using System.Security.Cryptography;
using System.Text;

namespace Pixel.Automation.Authoring.Tests;

public sealed class MarkdownDraftReaderTests
{
    private static string Example(string name)
    {
        var path = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "../../../../../../examples/authoring/specifications", name));
        return File.ReadAllText(path);
    }

    [TestCase("stock-search-case.draft.md", DraftKind.Case, 4)]
    [TestCase("stock-search-fixture.draft.md", DraftKind.Fixture, 4)]
    public void ReadsStockSearchDraft(string name, DraftKind kind, int count)
    {
        var path = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "../../../../../../examples/authoring/specifications", name));
        var source = File.ReadAllText(path);
        var draft = MarkdownDraftReader.Read(source, path);
        Assert.That(draft.SourceText, Is.EqualTo(source));
        Assert.That(draft.Kind, Is.EqualTo(kind));
        Assert.That(draft.Steps, Has.Count.EqualTo(count));
        Assert.That(draft.Steps.Select(step => step.Text), Is.EqualTo(kind == DraftKind.Case
            ? new[] { "Enter the row's `Ticker` in the stock search box.", "Submit the search.", "Check that the ticker displayed in the first result equals the row's `Ticker`.", "Open the first result." }
            : new[] { "Launch Stock Portal.", "Open the Stock Search page.", "Return to Stock Search and click Clear to reset the search form.", "Close Stock Portal." }));
        Assert.That(draft.Steps.Select(step => step.SourceLine), Is.EqualTo(kind == DraftKind.Case ? new[] { 3, 4, 5, 6 } : new[] { 5, 9, 13, 17 }));
        if (kind == DraftKind.Fixture)
            Assert.That(draft.Steps.Select(step => step.LifecycleScope), Is.EqualTo(new[] { FixtureLifecycleScope.SetupOnce, FixtureLifecycleScope.SetupPerRow, FixtureLifecycleScope.TeardownPerRow, FixtureLifecycleScope.TeardownOnce }));
    }

    [Test]
    public void ReadsNamedStepsSection()
    {
        var draft = MarkdownDraftReader.Read("# Case\n\n## Steps\n\n1. First\n2. Second\n");
        Assert.That(draft.Steps.Select(step => step.Text), Is.EqualTo(new[] { "First", "Second" }));
        Assert.That(draft.Steps.Select(step => step.SourceLine), Is.EqualTo(new[] { 5, 6 }));
    }

    [Test]
    public void MalformedSupportedStepReportsFileAndLine()
    {
        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.Read("# Case\n\n1. First\n3. Third\n", "case.md"));
        Assert.That(error!.File, Is.EqualTo("case.md"));
        Assert.That(error.Line, Is.EqualTo(4));
    }

    [TestCase("# Draft\n\n1. First\n\n## Steps\n\n2. Second\n", 5)]
    [TestCase("# Draft\n\n## Steps\n\n1. First\n\n## Setup once\n\n1. Launch app.\n", 7)]
    [TestCase("# Draft\n\n## Setup once\n\n1. Launch app.\n\n## Steps\n\n1. First\n", 7)]
    public void RejectsConflictingStepLayouts(string source, int conflictLine)
    {
        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.Read(source, "mixed.md"));
        Assert.That(error!.File, Is.EqualTo("mixed.md"));
        Assert.That(error.Line, Is.EqualTo(conflictLine));
    }

    [Test]
    public void PreservesTrailingWhitespaceInStepText()
    {
        var source = "# Draft\n\n1. Exact text   \n";
        var draft = MarkdownDraftReader.Read(source);
        Assert.That(draft.SourceText, Is.EqualTo(source));
        Assert.That(draft.Steps[0].Text, Is.EqualTo("Exact text   "));
    }

    [Test]
    public void OversizedStepNumberUsesFileAndLineDiagnostic()
    {
        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.Read("# Draft\n\n999999999999999999999. Too large\n", "large.md"));
        Assert.That(error!.File, Is.EqualTo("large.md"));
        Assert.That(error.Line, Is.EqualTo(3));
    }

    [TestCase("stock-search-case.enriched.md", DraftKind.Case)]
    [TestCase("stock-search-fixture.enriched.md", DraftKind.Fixture)]
    public void ReadsEnrichedStockSearchExamples(string name, DraftKind kind)
    {
        var source = Example(name);
        var draft = MarkdownDraftReader.ReadEnriched(source, name);
        Assert.That(draft.SourceText, Is.EqualTo(source));
        Assert.That(draft.Kind, Is.EqualTo(kind));
        Assert.That(draft.Associations, Has.Count.EqualTo(4));
        Assert.That(draft.Applications, Has.Count.EqualTo(1));
        Assert.That(draft.Applications![0].Name, Is.EqualTo("Stock Portal"));
        Assert.That(draft.Applications[0].NativeApplicationId, Is.EqualTo("33333333-3333-4333-8333-333333333333"));

        if (kind == DraftKind.Case)
        {
            var map = draft.Associations!.ToDictionary(x => x.Key);
            Assert.That(draft.Steps.Select(x => map.Values.Single(a => a.Fingerprint == Fingerprint("case", x.Text)).Key),
                Is.EqualTo(new[] { "enter-ticker", "submit-search", "check-ticker", "open-result" }));
            Assert.That(draft.Checks, Has.Count.EqualTo(1));
            Assert.That(draft.Checks![0].Key, Is.EqualTo("check-ticker"));
            Assert.That(draft.Checks[0].ExpectedKind, Is.EqualTo(DraftExpectedKind.RowField));
            Assert.That(draft.Checks[0].RowField, Is.EqualTo("Ticker"));
            Assert.That(draft.FixtureReference, Is.EqualTo("Stock Search"));
            Assert.That(draft.FixtureSpecKey, Is.EqualTo("stock-search"));
            Assert.That(draft.FixtureNativeId, Is.EqualTo("11111111-1111-4111-8111-111111111111"));
            Assert.That(draft.DataSource!.Name, Is.EqualTo("Stock Search Rows"));
            Assert.That(draft.DataSource.NativeId, Is.EqualTo("22222222-2222-4222-8222-222222222222"));
            Assert.That(draft.Applications[0].Controls.Select(x => x.LogicalKey),
                Is.EqualTo(new[] { "stock-search-box", "submit-button", "first-result-ticker", "first-result-link" }));
        }
        else
        {
            Assert.That(draft.Steps.Select(x => x.LifecycleScope), Is.EqualTo(new[]
            {
                FixtureLifecycleScope.SetupOnce, FixtureLifecycleScope.SetupPerRow,
                FixtureLifecycleScope.TeardownPerRow, FixtureLifecycleScope.TeardownOnce
            }));
            Assert.That(draft.Applications[0].Controls.Single().UsedByStepKeys, Is.EqualTo(new[] { "clear-search" }));
        }
    }

    [Test]
    public void EnrichedStepIdentityIgnoresDisplayedNumbersAndPreservesCurrentOrder()
    {
        var source = Example("stock-search-case.enriched.md");
        var lines = source.Split('\n');
        var first = lines[Array.FindIndex(lines, x => x.StartsWith("1. Enter", StringComparison.Ordinal))];
        var second = lines[Array.FindIndex(lines, x => x.StartsWith("2. Submit", StringComparison.Ordinal))];
        lines[Array.FindIndex(lines, x => x.StartsWith("1. Enter", StringComparison.Ordinal))] = "1." + second[(second.IndexOf('.') + 1)..];
        lines[Array.FindIndex(lines, x => x.StartsWith("2. Submit", StringComparison.Ordinal))] = "2." + first[(first.IndexOf('.') + 1)..];
        var draft = MarkdownDraftReader.ReadEnriched(string.Join('\n', lines), "reordered.md");
        var byFingerprint = draft.Associations!.ToDictionary(x => x.Fingerprint, x => x.Key);
        Assert.That(draft.Steps.Select(x => byFingerprint[Fingerprint("case", x.Text)]),
            Is.EqualTo(new[] { "submit-search", "enter-ticker", "check-ticker", "open-result" }));
    }

    [Test]
    public void ComparesReorderedStockSearchStepsAndKeepsKeysWithCurrentOrder()
    {
        var previous = Example("stock-search-case.enriched.md");
        var lines = previous.Split('\n');
        var first = Array.FindIndex(lines, line => line.StartsWith("1. Enter", StringComparison.Ordinal));
        var second = Array.FindIndex(lines, line => line.StartsWith("2. Submit", StringComparison.Ordinal));
        (lines[first], lines[second]) = ("1." + lines[second][(lines[second].IndexOf('.') + 1)..], "2." + lines[first][(lines[first].IndexOf('.') + 1)..]);
        var compared = MarkdownDraftReader.Compare(previous, string.Join('\n', lines), "reorder.md");
        Assert.That(compared.OrderedSteps.Select(step => step.Key), Is.EqualTo(new[] { "submit-search", "enter-ticker", "check-ticker", "open-result" }));
        Assert.That(compared.Changes, Is.Empty);
    }

    [Test]
    public void ComparisonKeepsChangedCheckPendingAndReportsAddedRemovedAndAmbiguousSteps()
    {
        var previous = Example("stock-search-case.enriched.md");
        var editedLines = previous.Split('\n');
        var submit = Array.FindIndex(editedLines, line => line.StartsWith("3. Check", StringComparison.Ordinal));
        editedLines[submit] = "3. Confirm the ticker changed.";
        var rewrite = MarkdownDraftReader.Compare(previous, string.Join('\n', editedLines), "rewrite.md");
        Assert.That(rewrite.PendingReviews, Has.Count.EqualTo(1));
        Assert.That(rewrite.PendingReviews[0].Checks[0].RowField, Is.EqualTo("Ticker"));
        Assert.That(rewrite.PendingReviews[0].Bindings.Single().Binding.LogicalKey, Is.EqualTo("first-result-ticker"));
        Assert.That(rewrite.PendingReviews[0].Bindings.Single().ApplicationId, Is.EqualTo("33333333-3333-4333-8333-333333333333"));
        Assert.That(rewrite.Clarifications, Is.Not.Empty);

        var stockDraft = Example("stock-search-case.draft.md");
        var removed = MarkdownDraftReader.Compare(previous, stockDraft.Replace("4. Open the first result.\n", "", StringComparison.Ordinal), "remove.md");
        Assert.That(removed.Changes.Count(change => change.Kind == DraftRevisionChangeKind.Removed), Is.EqualTo(1));
        Assert.That(removed.Changes.Single(change => change.Kind == DraftRevisionChangeKind.Removed).Previous!.Key, Is.EqualTo("open-result"));

        var draft = stockDraft;
        var addedDraft = draft.Replace("2. Submit the search.", "2. Record the result count.\n3. Submit the search.", StringComparison.Ordinal)
            .Replace("3. Check that", "4. Check that", StringComparison.Ordinal)
            .Replace("4. Open the first result.", "5. Open the first result.", StringComparison.Ordinal);
        var added = MarkdownDraftReader.Compare(previous, addedDraft, "add.md");
        Assert.That(added.Changes.Count(change => change.Kind == DraftRevisionChangeKind.Added), Is.EqualTo(1));
        Assert.That(added.OrderedSteps.Where(step => step.Key is not null).Select(step => step.Key), Is.EqualTo(new[] { "enter-ticker", "submit-search", "check-ticker", "open-result" }));

        var rewritten = MarkdownDraftReader.Compare(previous, stockDraft.Replace("Open the first result.", "Open the second result.", StringComparison.Ordinal), "rewrite-open.md");
        Assert.That(rewritten.Changes, Has.Count.EqualTo(2));
        var rewrittenPrior = rewritten.Changes.Single(change => change.Previous is not null);
        var rewrittenCurrent = rewritten.Changes.Single(change => change.Current is not null);
        Assert.That(rewrittenPrior.Kind, Is.EqualTo(DraftRevisionChangeKind.UncertainRewrite));
        Assert.That(rewrittenPrior.Previous!.Key, Is.EqualTo("open-result"));
        Assert.That(rewrittenPrior.Current, Is.Null);
        Assert.That(rewrittenCurrent.Kind, Is.EqualTo(DraftRevisionChangeKind.UncertainRewrite));
        Assert.That(rewrittenCurrent.Previous, Is.Null);
        Assert.That(rewrittenCurrent.Current!.Key, Is.Null);
        Assert.That(rewrittenCurrent.Current.Step.Text, Is.EqualTo("Open the second result."));

        var duplicate = MarkdownDraftReader.Compare(previous, "# Draft\n\n## Steps\n\n1. Enter the row's `Ticker` in the stock search box.\n2. Enter the row's `Ticker` in the stock search box.\n", "duplicate.md");
        Assert.That(duplicate.Clarifications, Is.Not.Empty);
        Assert.That(duplicate.OrderedSteps.All(step => step.Key is null), Is.True);

        var duplicateOpen = MarkdownDraftReader.Compare(previous, stockDraft.Replace("4. Open the first result.", "4. Open the first result.\n5. Open the first result.", StringComparison.Ordinal), "duplicate-open.md");
        var duplicateCurrentSteps = duplicateOpen.OrderedSteps
            .Where(step => step.Step.Text == "Open the first result.")
            .ToArray();
        Assert.That(duplicateCurrentSteps, Has.Length.EqualTo(2));
        Assert.That(duplicateCurrentSteps.Select(step => step.Step.SourceLine), Is.Ordered);
        Assert.That(duplicateCurrentSteps.All(step => step.Key is null), Is.True);
        Assert.That(duplicateOpen.Changes, Has.Count.EqualTo(3));
        var duplicatePrior = duplicateOpen.Changes.Single(change => change.Previous is not null);
        Assert.That(duplicatePrior.Kind, Is.EqualTo(DraftRevisionChangeKind.UncertainRewrite));
        Assert.That(duplicatePrior.Previous!.Key, Is.EqualTo("open-result"));
        Assert.That(duplicatePrior.Current, Is.Null);
        var duplicateCandidates = duplicateOpen.Changes.Where(change => change.Current is not null).ToArray();
        Assert.That(duplicateCandidates, Has.Length.EqualTo(2));
        Assert.That(duplicateCandidates.All(change => change.Kind == DraftRevisionChangeKind.UncertainRewrite), Is.True);
        Assert.That(duplicateCandidates.All(change => change.Previous is null && change.Current!.Key is null), Is.True);
        Assert.That(duplicateCandidates.Select(change => change.Current!.Step.SourceLine),
            Is.EqualTo(duplicateCurrentSteps.Select(step => step.Step.SourceLine)));
        Assert.That(duplicateOpen.OrderedSteps.Where(step => step.Key is not null).Select(step => step.Key), Is.EqualTo(new[] { "enter-ticker", "submit-search", "check-ticker" }));
    }

    [Test]
    public void FixtureStepRewriteKeepsPriorControlBindingAndOwnerPending()
    {
        var previous = Example("stock-search-fixture.enriched.md");
        var current = Example("stock-search-fixture.draft.md").Replace("click Clear to reset", "click Reset to reset", StringComparison.Ordinal);
        var compared = MarkdownDraftReader.Compare(previous, current, "fixture-rewrite.md");
        var pending = compared.PendingReviews.Single(review => review.StepKey == "clear-search");
        Assert.That(pending.Checks, Is.Empty);
        Assert.That(pending.Bindings, Has.Count.EqualTo(1));
        Assert.That(pending.Bindings[0].ApplicationId, Is.EqualTo("33333333-3333-4333-8333-333333333333"));
        Assert.That(pending.Bindings[0].Binding.LogicalKey, Is.EqualTo("clear-button"));
    }

    [Test]
    public void ReadsTypedLiteralSeparatelyFromRowField()
    {
        var source = MinimalEnriched("1. Search now.", "| literal-check | Count | equals | Literal: 7 |", "literal-check");
        var check = MarkdownDraftReader.ReadEnriched(source, "literal.md").Checks!.Single();
        Assert.That(check.ExpectedKind, Is.EqualTo(DraftExpectedKind.Literal));
        Assert.That(check.Literal!.Value.ValueKind, Is.EqualTo(System.Text.Json.JsonValueKind.Number));
        Assert.That(check.Literal.Value.GetInt32(), Is.EqualTo(7));
        Assert.That(check.RowField, Is.Null);
    }

    [Test]
    public void ReadsCrLfAndPreservesSourceText()
    {
        var source = Example("stock-search-case.enriched.md").Replace("\n", "\r\n", StringComparison.Ordinal);
        var parsed = MarkdownDraftReader.ReadEnriched(source, "crlf.md");
        Assert.That(parsed.SourceText, Is.EqualTo(source));
        Assert.That(parsed.Checks!.Single().RowField, Is.EqualTo("Ticker"));
        Assert.That(parsed.DataSource!.SourceLine, Is.EqualTo(7));
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    public void EnrichedLineDiagnosticsUseNormalizedInput(string newline)
    {
        var stock = Example("stock-search-case.enriched.md").Replace("\n", newline, StringComparison.Ordinal);
        var parsed = MarkdownDraftReader.ReadEnriched(stock, "stock.md");
        Assert.That(parsed.DataSource!.SourceLine, Is.EqualTo(7));

        var malformed = MinimalEnriched("1. Search now.", "", "search")
            .Replace("Fixture: Demo (`fixture-demo`, illustrative native ID: `11111111-1111-4111-8111-111111111111`)", "Fixture: malformed", StringComparison.Ordinal);
        malformed = string.Concat(Enumerable.Repeat(newline, 20)) + malformed.Replace("\n", newline, StringComparison.Ordinal);
        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(malformed, "malformed-fixture.md"));
        Assert.That(error!.File, Is.EqualTo("malformed-fixture.md"));
        Assert.That(error.Line, Is.EqualTo(25));
    }

    [TestCase("step map", "| Step key | Source | Fingerprint |", "| --- | --- | --- |", "| --- |", 3)]
    [TestCase("step map", "| Step key | Source | Fingerprint |", "| --- | --- | --- |", "|| --- | --- | --- |", 4)]
    [TestCase("step map", "| Step key | Source | Fingerprint |", "| --- | --- | --- |", "| --- | --- | --- ||", 4)]
    [TestCase("review details", "| Step key | Observe | Compare | Expected |", "| --- | --- | --- | --- |", "| --- |", 3)]
    [TestCase("review details", "| Step key | Observe | Compare | Expected |", "| --- | --- | --- | --- |", "|| --- | --- | --- | --- |", 5)]
    [TestCase("review details", "| Step key | Observe | Compare | Expected |", "| --- | --- | --- | --- |", "| --- | --- | --- | --- ||", 5)]
    [TestCase("controls", "| Logical key | Label | Used by step keys | Native control ID |", "| --- | --- | --- | --- |", "| --- |", 3)]
    [TestCase("controls", "| Logical key | Label | Used by step keys | Native control ID |", "| --- | --- | --- | --- |", "|| --- | --- | --- | --- |", 5)]
    [TestCase("controls", "| Logical key | Label | Used by step keys | Native control ID |", "| --- | --- | --- | --- |", "| --- | --- | --- | --- ||", 5)]
    public void RejectsSeparatorWithWrongCellCount(string table, string header, string separator, string malformedSeparator, int expectedCells)
    {
        var source = MinimalEnriched("1. Search now.", "| search | Text | equals | Literal: 1 |", "search");
        source = source.Replace(header + "\n" + separator, header + "\n" + malformedSeparator, StringComparison.Ordinal);
        var expectedLine = Array.FindIndex(source.Split('\n'), line => line == malformedSeparator) + 1;

        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(source, $"{table}.md"));
        Assert.That(error!.File, Is.EqualTo($"{table}.md"));
        Assert.That(error.Line, Is.EqualTo(expectedLine));
        Assert.That(error.Message, Does.Contain("separator"));
    }

    [Test]
    public void RejectsUnsupportedApplicationHeadingBeforeReadingItsControls()
    {
        var source = Example("stock-search-fixture.enriched.md");
        var appIdLine = "Application ID: `33333333-3333-4333-8333-333333333333`\n\n";
        var malformed = source.Replace(appIdLine, appIdLine + "### Other\n\n", StringComparison.Ordinal);
        var expectedLine = Array.FindIndex(malformed.Split('\n'), line => line == "### Other") + 1;

        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(malformed, "unsupported-app-heading.md"));
        Assert.That(error!.File, Is.EqualTo("unsupported-app-heading.md"));
        Assert.That(error.Line, Is.EqualTo(expectedLine));
        Assert.That(error.Message, Does.Contain("Unsupported binding heading"));
    }

    [Test]
    public void ReadsEnrichedBareCaseListAndExplicitNoDataSource()
    {
        var source = Example("stock-search-case.enriched.md").Replace("## Steps\n\n", "", StringComparison.Ordinal)
            .Replace("Data source: Stock Search Rows (`22222222-2222-4222-8222-222222222222`)", "Data source: None", StringComparison.Ordinal);
        var parsed = MarkdownDraftReader.ReadEnriched(source, "bare.md");
        Assert.That(parsed.Steps, Has.Count.EqualTo(4));
        Assert.That(parsed.DataSourceSelection, Is.EqualTo(DraftDataSourceSelection.None));
        Assert.That(parsed.DataSource, Is.Null);
        Assert.That(parsed.SourceText, Is.EqualTo(source));
        Assert.That(parsed.Applications![0].Controls, Has.Count.EqualTo(4));
    }

    [Test]
    public void DistinguishesOmittedDataSourceAndRejectsMalformedSelection()
    {
        var source = MinimalEnriched("1. Search now.", "", "search");
        var omitted = MarkdownDraftReader.ReadEnriched(source, "omitted.md");
        Assert.That(omitted.DataSourceSelection, Is.EqualTo(DraftDataSourceSelection.Unspecified));
        var malformed = MinimalEnriched("1. Search now.", "", "search").Replace("Fixture: Demo (`fixture-demo`, illustrative native ID: `11111111-1111-4111-8111-111111111111`)\n\n", "Data source: maybe\n\nFixture: Demo (`fixture-demo`, illustrative native ID: `11111111-1111-4111-8111-111111111111`)\n\n", StringComparison.Ordinal);
        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(malformed, "malformed.md"));
        Assert.That(error!.Line, Is.GreaterThan(0));
    }

    [TestCase("equlas", "Unsupported comparison")]
    [TestCase("equals", "Observable control")]
    public void RejectsUnsupportedComparisonAndUnboundObservable(string comparison, string expected)
    {
        var source = MinimalEnriched("1. Search now.", $"| search | Text of `{(comparison == "equals" ? "missing" : "search-box")}` | {comparison} | Literal: 1 |", "search");
        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(source, "check.md"));
        Assert.That(error!.File, Is.EqualTo("check.md"));
        Assert.That(error.Message, Does.Contain(expected));
    }

    [Test]
    public void RequiresReviewSectionAndValidatesTableHeadersAndBoundaries()
    {
        var source = MinimalEnriched("1. Search now.", "| search | Text | equals | Literal: 1 |", "search");
        var noReview = source.Replace("## Review details\n", "## Review removed\n", StringComparison.Ordinal);
        Assert.That(Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(noReview, "missing.md"))!.Message, Does.Contain("Review details"));
        var badHeader = source.Replace("| Step key | Observe | Compare | Expected |", "| Step key | Compare | Observe | Expected |", StringComparison.Ordinal);
        Assert.That(Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(badHeader, "header.md"))!.Message, Does.Contain("headers"));
        var dataDashes = source.Replace("| search | Text | equals | Literal: 1 |", "| search | Text | --- | Literal: 1 |", StringComparison.Ordinal);
        Assert.That(Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(dataDashes, "dashes.md"))!.Message, Does.Contain("comparison"));
        var swapped = source.Replace("| Logical key | Label | Used by step keys | Native control ID |", "| Logical key | Used by step keys | Label | Native control ID |", StringComparison.Ordinal);
        Assert.That(Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(swapped, "swapped.md"))!.Message, Does.Contain("headers"));
        var prefab = source.Replace("#### Controls", "#### Prefabs", StringComparison.Ordinal);
        Assert.That(Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(prefab, "prefab.md"))!.Message, Does.Contain("Prefab"));
        var missingHeader = source.Replace("| Step key | Observe | Compare | Expected |\n| --- | --- | --- | --- |\n", "", StringComparison.Ordinal);
        Assert.That(Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(missingHeader, "missing-header.md"))!.Message, Does.Contain("header"));
        var swappedMap = source.Replace("| Step key | Source | Fingerprint |", "| Step key | Fingerprint | Source |", StringComparison.Ordinal);
        Assert.That(Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(swappedMap, "swapped-map.md"))!.Message, Does.Contain("Step map headers"));
        var laterNotes = source + "\n## Notes\n\n| unrelated | table |\n| --- | --- |\n| a | b |\n";
        Assert.That(MarkdownDraftReader.ReadEnriched(laterNotes, "notes.md").Applications![0].Controls, Has.Count.EqualTo(1));
        var wrongBindingHeading = Example("stock-search-fixture.enriched.md").Replace("#### Controls", "#### Other", StringComparison.Ordinal);
        var wrongHeadingError = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(wrongBindingHeading, "other.md"));
        Assert.That(wrongHeadingError!.Line, Is.EqualTo(42));
    }

    [Test]
    public void RejectsStaleAndAmbiguousAssociationsWithFileAndLine()
    {
        var source = MinimalEnriched("1. Search now.", "", "search");
        var stale = source.Replace(Fingerprint("case", "Search now."), "sha256:" + new string('0', 64), StringComparison.Ordinal);
        var staleError = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(stale, "stale.md"));
        Assert.That(staleError!.File, Is.EqualTo("stale.md")); Assert.That(staleError.Line, Is.EqualTo(15));

        var ambiguous = MinimalEnriched("1. Search now.\n2. Search now.", "", "search");
        var ambiguousError = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(ambiguous, "ambiguous.md"));
        Assert.That(ambiguousError!.File, Is.EqualTo("ambiguous.md"));
        Assert.That(ambiguousError.Message, Does.Contain("Ambiguous"));
    }

    [TestCase("missing", "no unique agent step key")]
    [TestCase("duplicate-key", "Duplicate step key")]
    [TestCase("same-target", "claim the same current step")]
    public void RejectsMissingAndDuplicateAssociationsWithSourceLine(string mutation, string expectedMessage)
    {
        var source = MinimalEnriched("1. Search now.", "", "search");
        var mapLine = "| search | case, step 1 | `" + Fingerprint("case", "Search now.") + "` |";
        source = mutation switch
        {
            "missing" => source.Replace(mapLine + "\n", "", StringComparison.Ordinal),
            "duplicate-key" => source.Replace(mapLine + "\n", mapLine + "\n" + mapLine + "\n", StringComparison.Ordinal),
            _ => source.Replace(mapLine + "\n", mapLine + "\n| other | case, step 9 | `" + Fingerprint("case", "Search now.") + "` |\n", StringComparison.Ordinal)
        };
        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(source, "association.md"));
        Assert.That(error!.File, Is.EqualTo("association.md"));
        Assert.That(error.Line, Is.GreaterThan(0));
        Assert.That(error.Message, Does.Contain(expectedMessage));
    }

    [TestCase("| unknown-step | Text | equals | Row field `Ticker` |", "unknown step key")]
    [TestCase("| search | Text | equals | Row field `Ticker` |", "version columns")]
    public void RejectsInvalidCheckAndVersionBindingReferences(string mutation, string diagnostic)
    {
        var source = MinimalEnriched("1. Search now.", mutation, "search");
        if (diagnostic == "version columns")
            source = source.Replace("| Logical key | Label | Used by step keys | Native control ID |", "| Logical key | Label | Used by step keys | Native control ID | Version |", StringComparison.Ordinal)
                .Replace("| search-box | Search | search | `44444444-4444-4444-8444-444444444444` |", "| search-box | Search | search | `44444444-4444-4444-8444-444444444444` | `1.0` |", StringComparison.Ordinal);
        var error = Assert.Throws<MarkdownDraftException>(() => MarkdownDraftReader.ReadEnriched(source, "invalid.md"));
        Assert.That(error!.File, Is.EqualTo("invalid.md")); Assert.That(error.Message, Does.Contain(diagnostic));
    }

    private static string MinimalEnriched(string stepLines, string checkRow, string associationKey)
    {
        var fingerprint = Fingerprint("case", "Search now.");
        var check = checkRow.Length == 0 ? "" : $"\n| Step key | Observe | Compare | Expected |\n| --- | --- | --- | --- |\n{checkRow}\n";
        return $"# Demo\n\n<!-- pixel-spec v1 case demo -->\n\nFixture: Demo (`fixture-demo`, illustrative native ID: `11111111-1111-4111-8111-111111111111`)\n\n## Steps\n\n{stepLines}\n\n## Agent step map\n\n| Step key | Source | Fingerprint |\n| --- | --- | --- |\n| {associationKey} | case, step 1 | `{fingerprint}` |\n\n## Review details\n{check}\n## Controls and prefabs\n\n### Application: Demo\n\nApplication ID: `33333333-3333-4333-8333-333333333333`\n\n#### Controls\n\n| Logical key | Label | Used by step keys | Native control ID |\n| --- | --- | --- | --- |\n| search-box | Search | {associationKey} | `44444444-4444-4444-8444-444444444444` |\n";
    }

    private static string Fingerprint(string scope, string text) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope + "\n" + text)));
}
