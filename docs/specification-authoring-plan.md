# Markdown specifications and safe edits

## Goal

QA can hand an agent a short Markdown file, review the enriched specification and its native bindings, then create or edit a fixture or case. A fresh session can resume from the saved project.

Build on the existing catalog, control resolver, WorkflowPlan compiler, native project operations, write transaction, and local runner. The current CLI can scaffold projects, append fixtures with cases, append cases, and plan and apply a case replacement. Empty fixtures, durable specifications, standalone data authoring, and scoped fixture editing are additions.

## Working contract

- **One Markdown document per fixture or case.** A basic case can be a title and a list. The enriched case adds its owning fixture, selected data source, and a controls and prefabs table. A fixture has distinct lists for setup once, setup per row, teardown per row, and teardown once. Steps and checks occupy the same ordered list and remain natural language.
- **Keep QA's steps untouched.** Store stable keys and step associations in agent-owned metadata. Leave QA's step lines, including fixture lifecycle lists, free of generated comments and annotations. Preserve IDs for steps that can be matched safely. Ask for clarification when a changed or duplicated line cannot be matched uniquely.
- **Make checks reviewable.** Actions and checks run in the order of the original list. Put the approved observable, comparison, and expected literal or data-source field in a separate `Review details` section that points back to the relevant step. When the steps change, treat the affected review details and bindings as stale until they are refreshed and reviewed.
- **Cases select data sources.** The source supplies the row model. Cases intended to run without row input should select the registered empty source. A blank native source ID is allowed for an intentionally unassigned case and means the runner skips that case; its process structure and control references are still verified, and its scripts cannot depend on row data. For omitted sources with required inputs, show compatible candidates and what rows each would run. If there is no suitable source, ask about fields, types, and row origin. QA can also request a model or data source independently. Keep runtime variables and framework objects in the generated implementation unless a value is part of the scenario itself.
- **Bind stable identities.** Group bindings by application and kind. Declare the native application ID once per group and list each logical target's native ID and the steps that use it. A renamed control with the same ID still resolves. A replacement ID requires review. Reserve the same pattern for prefabs when supported.
- **Resolve versions from project references.** Show the resolved control and, when supported, prefab versions in the review. Never write those versions into the Markdown. A new pin can be proposed as a reference change. Changing an existing pin is a separate project-wide decision with an affected-case list.
- **Store approved source durably.** Store specifications in the native project version, outside `Temp`. Fixture documents live under `Specifications/Fixtures/{fixtureId}/` and case documents under `Specifications/Fixtures/{fixtureId}/Cases/{caseId}/`. Native IDs keep paths stable across display name changes. Case readback verifies that the case belongs to the selected fixture. `editable.md` is the QA document and `applied.md` is the snapshot of the last successful apply. Report a missing snapshot explicitly. Publish both documents with the native changes in the same recoverable transaction. Keep drafts, catalogs, review reports, and run evidence in caller-selected scratch.

## Review and apply

1. Select the project version and an explicit operation: create a new item, attach to an existing item, edit it, or regenerate its implementation in that project. Use native IDs for existing fixtures and cases and verify their relationship. Default a new item's display name from the title. Preserve existing names and settings unless the plan proposes a change.
2. Read the draft, inspect the latest native project, and resolve data and target bindings. Ask only about unresolved choices. Produce the enriched Markdown and a plan in scratch.
3. Present one review showing the native target, intent changes, implementation changes, selected source, reference versions, proposed pin additions, and cases affected. Show the lifecycle scope of fixture changes and highlight any removal or replacement of existing work.
4. Bind approval to the enriched document, target and revision, resolved IDs and reference versions, and planned writes. Recheck them at apply. If a control pin, project revision, or reviewed source changed, produce a fresh review. Publish the approved Markdown, its association, and the native changes in the same recoverable transaction.
5. Use the local runner for verification. Rerun the selected case for a case edit and the affected cases for a fixture change. Report checks, data rows, teardown, and any unresolved mapping.

For an existing empty item, attach and populate it in place. For a populated item, compare the last applied specification, the new draft, and the current native implementation. A scoped edit preserves unrelated Designer changes and native components the agent cannot represent. An overlapping edit requires a decision. If the baseline is missing, show the available evidence and require explicit approval for a replacement. A repair to implementation keeps expected outcomes intact unless QA explicitly edits them.

## Implementation milestones

### M1 · Draft and review the Markdown contract

Write example pairs showing the QA draft and the enriched document for a Bing-style search case and a fixture with per-row setup and teardown. Specify headings, stable keys, check annotations, data-source references, and the binding table. Define what the parser enforces and what the agent infers. Add the parser and normalized representation after the examples are agreed.

The [M1 task queue and review gates](specification-authoring-tasks.md) start by revising the [example pairs](../examples/authoring/specifications/README.md) to reflect the decision to keep QA's steps untouched.

**Acceptance.** A title and ordinary list can be enriched. An action–check–action sequence and a row-dependent expectation retain their meaning on readback. Reorder a list and preserve its keys. Invalid or ambiguous input produces actionable diagnostics. Enriched documents contain no control or prefab version pins.

**Review gate.** Review the rendered Markdown and its normalized meaning before adding project writes.

### M2 · Save, create, and attach across sessions

See the [M2 checkpoint and session handoff](specification-authoring-tasks.md#m2-checkpoint-and-session-handoff) for the current status and review gate.

Add read-only inspection of native fixtures, cases, lifecycle, data sources, bindings, and revisions. Add the durable specification store and the review/apply path. Support creating a fixture before it has cases, adding a case later, and attaching a spec to a manually created empty case. Reuse existing data sources in this milestone.

**Acceptance.** In one session create an empty fixture. In a fresh session add its first case, then attach a second spec to a manually created empty case. A rename in Designer preserves the association. A rejected or stale approval publishes neither modified Markdown nor native changes. Two cases sharing a control retain their stored IDs across a capture rename and show the current central pin at review without rewriting their Markdown.

**Review gate.** Review the stored files, native IDs, reference changes, and stale-approval behavior.

### M3 · Edit cases and fixture lifecycles safely

Follow the [M3 checkpoint queue and acceptance criteria](specification-authoring-tasks.md#m3-checkpoint-and-session-handoff), starting with M3-A1.

Persist the last applied baseline. Add scoped case edits and a separate fixture lifecycle plan. Make full regeneration explicit for populated items. Reuse the existing apply and runner flows. Show fixture impact before approval.

**Acceptance.** Make an unrelated Designer edit and update one spec step in a fresh session. Preserve the native case ID, the Designer edit, and sibling cases. An overlapping edit prompts for a decision. A changed expectation is visible at review. A fixture lifecycle edit shows the affected cases and verifies both once-per-fixture and per-row behavior.

**Review gate.** Review the three-way edit, an overlap, and the preservation evidence before expanding write scope.

### M4 · Author data models and sources independently

Add inspection and scoped creation for row models and data sources in an existing project. The agent explains why it suggests a source and asks a short questionnaire only when it needs to propose a new one. Plan model and source writes through the same approval and recovery flow.

**Acceptance.** Create a row model and source in one session and select the source by ID or unique name in another. Exercise no input, one compatible source, ambiguous sources, and a new source. Verify field compatibility and report the rows actually run.

## Future work

Regenerating a reviewed specification for a different framework can be addressed in a later phase. Prefab execution follows its existing deferred track.
