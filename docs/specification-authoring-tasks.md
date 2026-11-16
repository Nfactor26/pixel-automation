# Markdown specification authoring tasks

Work through one task at a time. Stop at its review gate and wait for approval before starting the next task. M1 covers the Markdown contract, parsing, and reading step identities. Project persistence, approval transactions, native generation, and Designer edits belong to later milestones.

## M1-A · Agree on the readable format

Revise the Stock Search draft/enriched pairs and their format README. Leave the case steps and fixture lifecycle step lines verbatim. Put the agent's check interpretation in a separate `Review details` section. Keep grouped application and control bindings with stable IDs and use project references to obtain versions at sign-off. Specify where agent-owned step keys and associations live, how they point to steps in the current draft, and how the reader detects review details or bindings based on an older step list. A step number can be a display hint. It must never silently rebind an old check to a different step.

**Review A.** Compare the plain and enriched pairs as QA would see them. Confirm the step lines are unchanged, a check between actions stays in order, and the metadata rules are precise enough to implement. Approve the format before writing parser code.

## M1-B · Read plain drafts

Implement a read-only parser for the approved basic format and normalized types for a case and fixture. Return ordered step text, its source line and lifecycle scope where applicable. Cover a title with a bare list, a named `Steps` section, and the fixture lifecycle headings. Preserve the source text for enrichment. Report malformed supported structures with file and line. Leave intent inference to the agent.

**Review B.** Review the normalized output for both drafts and the focused parser results. Confirm the reader preserves execution order and gives useful diagnostics.

## M1-C · Read and validate enriched documents

Extend the same reader to load step associations, review details, data-source selections, and grouped bindings. Distinguish a typed literal expectation from a row-field expectation. Report duplicate keys, missing or invalid references, stale enrichment, and version columns in binding tables. Use the checked-in enriched examples in the tests. Return validated normalized output for downstream authoring.

**Review C.** Inspect the action/check/action order and row-field expectation on readback. Confirm stale enrichment is surfaced before it can bind to a different step and that resolved versions remain outside the spec.

## M1-D · Compare revisions supplied by the caller

Add a read-only comparison that accepts a previous enriched spec or its step records and the current draft. Preserve identities for uniquely matched unchanged steps, including reorders. Identify additions and removals where unambiguous. Report uncertain rewrites or duplicated lines for clarification. Keep prior check and binding details pending review when the associated step changes. Use checked-in examples and focused regressions. M2 will supply the durable last applied snapshot.

**Review D.** Reorder a step and confirm its ID follows it. Rewrite a check and confirm the prior interpretation is visible and needs review. Exercise an ambiguous duplicate, then run the authoring suite and hand off M1 for sign-off.

## M2 checkpoint and session handoff

Use this section to coordinate Luna implementation and Sol review in separate chats. Work one checkpoint at a time. Luna records the commit or exact diff, changed files, commands, results, and remaining checks. Sol records the reviewed revision, verdict, and actionable findings with file and line references. If the chats use separate worktrees, pass the commit hash and make this document available in both. Skip minor progress updates and report at the checkpoint or when a specific user action is required.

| Checkpoint | Status | Delivered |
| --- | --- | --- |
| M1-A through M1-D | Signed off | Stock Search examples, draft and enriched Markdown parsing, stable step associations, and read-only comparison |
| M2-A | Complete | `project-inspect` reports native IDs, lifecycle scopes, sources, control pins, and the revision shared with project planning |
| M2-B | Complete | Durable editable and applied Markdown, native ownership validation, and `spec-read` |
| M2-C | Signed off | `fixture-spec-plan` and `fixture-spec-apply` create a fixture with zero cases and publish both approved documents with the fixture |
| M2-D1 and M2-D2 | Complete | Library planning and transactional apply for one new case in an existing fixture using a registered data source |
| M2-D3 | Ready for Sol review | `case-spec-plan` and `case-spec-apply` expose new case creation through the CLI |
| M2-E and final M2 review | Pending | Attach a spec to an existing empty case, then verify the full M2 workflow |

### M2-D3 review

Start the fresh Sol chat here. Review the M2-D3 changes in the CLI and the separate-process case regression in `FixtureSpecificationPlannerTests`. Record the verdict in this section before Luna starts attachment.

The regression plans, applies, and reads back a new case in separate processes. It checks the planned case ID, fixture ownership, exact registered source ID, and both approved Markdown documents. It also checks exit 2, no report, and an identical project snapshot for an altered approval and an inside-project report path. CLI help lists both commands. The focused run reported **11 passed, 0 failed, 0 skipped**. The E: scratch created by the new CLI regression was removed.

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

### M2-E · Attach a specification to an existing empty case

After D3 sign-off, start the fresh Luna chat with E1 only. Return for review at each checkpoint.

1. **M2-E1 · Plan attachment.** Select a manually created case by native fixture and case IDs. Verify ownership and that the case is empty. Plan to populate it in place using an existing registered data source. Review the workflow, source, control pins, and proposed native and Markdown writes. Verify planning leaves the project unchanged.
2. **M2-E2 · Apply attachment.** Recheck approval under the project write lock. Publish the workflow and exact approved `editable.md` and `applied.md` in one recoverable transaction. Verify that the case retains its ID and that stale or rejected approvals and interrupted publication preserve the prior state.
3. **M2-E3 · Expose the CLI and verify M2.** Create an empty fixture in one session, add its first case in a fresh session, then attach a spec to a second case created manually. Verify that a Designer rename preserves the association and that two cases sharing a renamed capture keep their control IDs and show the current central pin at review without Markdown rewrites. Record the evidence for the final M2 review before M3.
