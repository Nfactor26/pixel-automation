# Markdown specification format (M1 review)

These pairs show QA's authored document beside the agent-enriched document. The names and IDs are illustrative; they are not runnable projects.

| Example | QA draft | Enriched for review |
| --- | --- | --- |
| Stock Search case | [Draft](stock-search-case.draft.md) | [Enriched](stock-search-case.enriched.md) |
| Stock Search fixture | [Draft](stock-search-fixture.draft.md) | [Enriched](stock-search-fixture.enriched.md) |

## QA-authored content

- A case is a title and an ordered list of steps. A fixture uses the four lifecycle headings shown in the example. Step lines are ordinary language, and actions and checks appear in execution order.
- Enrichment must preserve each QA-authored step line verbatim, including its text and list number. Generated keys, check interpretations, and bindings belong in separate sections; they are never appended to QA's lines.
- QA may name the fixture, application, or data source when known. Otherwise the agent inspects the selected project and offers compatible choices. Ambiguous or intent-changing choices require clarification.

## Enriched content

The agent adds a document marker, project associations, a step map, check review details, and grouped target bindings. The `Review details` section contains only interpretations of check steps; it does not copy the full QA step list.

| Enrichment | Meaning |
| --- | --- |
| `<!-- pixel-spec v1 case verify-stock-search -->` | Format version, document kind, and stable specification key. Fixture documents use `fixture`. |
| `Fixture:` and `Data source:` | Human-readable associations, paired with a native ID or a stable specification key. An empty-data case may explicitly select no row source. |
| `## Agent step map` | Agent-owned stable step keys and their source scope, visible step number, and SHA-256 fingerprint of the exact step text. The number is only a display hint. |
| `## Review details` | One concise row per interpreted check: its step key, observable, comparison, and either a typed expected literal or a row-field name. It does not repeat the QA step text. |
| `## Controls and prefabs` | Bindings grouped by application. The native application ID appears once. Under `Controls` (and, in a future release, `Prefabs`), rows name a logical target, label, native target ID, and the step keys that use it. |

For an explicit no-row-source choice, write `Data source: None`. Omitting the `Data source:` line means that QA has not selected a source yet. A malformed selection is an error that must be corrected before generation.

The IDs in the enriched file are the stable identities. Control and prefab versions are deliberately absent. At sign-off, resolve each binding's current version from the selected project's native references and show it to QA. A proposed new pin or a change to an existing project-wide pin is reviewed separately; the spec never becomes a competing version source.

## Step identity, edits, and stale enrichment

The step map is the association layer between agent keys and QA prose. A complete enriched document has a one-to-one map: every key resolves to exactly one current QA step, and every current QA step has exactly one key. For these examples, the fingerprint is `SHA-256(UTF-8(scope + LF + exact step text))`; the list marker and its following separator are excluded, and the step text is otherwise preserved byte-for-byte. Scope is `case`, `setup once`, `setup for each data row`, `teardown for each data row`, or `teardown once`. The displayed number helps a person find the line but is not identity.

When reading an enriched file, compare each mapped fingerprint with the current QA lines. Exact, unique matches retain their key even after reordering within the same scope. If text was edited, a fingerprint no longer matches: mark that mapping and any check interpretation or target binding that depends on it stale. Do not transfer it to a nearby line or to a line at the old number. The agent can compare the previous enriched snapshot with the edited file and propose a remapping; the user reviews that proposal. Identical duplicate lines in the same scope that match one key are ambiguous. Two keys that claim the same current line are also ambiguous. Require clarification for either case. Step numbers must not break either tie. A newly inserted line without a key makes the enriched document incomplete until it has been reviewed and mapped. A moved unchanged step keeps its key only when its match remains unique. The current QA list sets execution order. New unmatched lines receive proposed keys only during enrichment review.

In the Stock Search case, moving the unchanged `Submit the search.` line within the case scope preserves `submit-search` when its fingerprint still matches uniquely; the reordered QA list then controls when it runs. If a second identical `Submit the search.` line is added, the old key cannot choose between them by step number. If `submit-search` and another key both point to the same line, the map also fails one-to-one validation. In either case ask QA to resolve the identity before retaining the associated check or control use. Adding any other new line without a reviewed key leaves the enriched example incomplete.

This rule also handles reorder safely: unique unchanged text keeps its key, while the order in the current QA document remains the execution order. A changed check does not inherit its former expected value merely because it occupies the same position.

## What the reader validates

- Drafts may use a title and bare ordered list; enriched documents include the marker and the required sections. Preserve QA text exactly when reading and writing enrichment.
- Step keys are unique within a document. Check details point to a known check-step key and contain an observable, a supported comparison, and exactly one expected form: `Literal: <JSON value>` (for example, `Literal: 7` or `Literal: "Ready"`) or `Row field` followed by a backticked field name. The normalized form distinguishes typed JSON literals from row-field references.
- Grouped binding rows inherit application ID and target kind from their headings. They refer only to known step keys. Reject duplicate keys, missing IDs, malformed tables, unsupported version columns, and stale fingerprints with file and line diagnostics.
- The reader does not infer control identity, comparison intent, or whether duplicate lines refer to the same action. The agent proposes these decisions; QA reviews them.

## M1-A boundary

These are format examples for review, not a parser implementation. Review the verbatim step text, the separate check interpretations, the identity association rule, and the absence of version pins. Parser work starts only after Review A approves this format.
