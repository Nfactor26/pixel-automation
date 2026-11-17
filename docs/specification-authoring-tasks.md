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
| M2-D3 | Signed off | The CLI distinguishes report and stdout failures after commit, preserves completed reports, and has separate-process coverage of success and rejection |
| M2-E1 | Signed off | Read-only attachment planning verifies the empty case and reviews its workflow, name, registered source, staged control pins, and proposed writes |
| M2-E2 | Signed off | Attachment apply revalidates the approved request and publishes the case workflow and both Markdown documents in one recoverable transaction |
| M2-E3 and final M2 review | Signed off | Separate-process CLI workflow and Designer case and capture renames verified with stable IDs, current project pins, and unchanged Markdown |

### M2-D3 review

**Sol review of `be461b07` · Changes requested.** Keep M2-E1 pending until the CLI reports the outcome of a committed apply accurately.

- **[P2] A report failure can hide a committed case.** `case-spec-apply` commits the case and both Markdown documents before the CLI writes and closes the report. A write or flush failure can return exit 1 after the project has changed. Retrying with the same approval then encounters a changed project revision. Return an explicit committed outcome with the case ID and a readback path when report publication fails after apply, and cover that branch with an injected report-write failure. [CLI apply and report handling](../src/Pixel.Automation.Authoring.Cli/Program.cs#L346)

The focused rerun passed **11 tests, with 0 failures and 0 skips**. The [separate-process case regression](../src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs#L459) verified read-only planning, the planned case ID, fixture ownership, the exact registered source ID, and both approved Markdown documents. An altered approval and an inside-project report path each returned exit 2, left no report, and preserved the project snapshot. CLI help listed both commands.

**Luna handoff for Sol · Ready for re-review; M2-E1 remains pending.** The reviewed base is `be461b07`; no new commit was created. The exact uncommitted diff is `git diff be461b07 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring.Cli/Program.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`. Changed files:

- `src/Pixel.Automation.Authoring.Cli/Program.cs` tracks the `ApplyCase` result as committed before report publication. If serialization, flush, or disposal fails afterward, it returns exit 1 with `CASE_APPLIED_REPORT_FAILED`, `outcome: committed`, fixture and case IDs, and a ready-to-use `spec-read` command. Rejected approvals still return exit 2, and report destinations remain validated before apply.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs` injects a deterministic report-write failure into the separate-process CLI regression. It verifies the committed status and IDs, no partial report, case existence and fixture ownership, then runs `spec-read` and checks both approved Markdown documents.
- `docs/specification-authoring-tasks.md` records this handoff and the review gate.

Focused rerun (11 passed, 0 failed, 0 skipped):

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

**Sol re-review of the uncommitted fix on `be461b07` · Changes requested.** Reviewed CLI blob `4b46b3ff` and test blob `5f6aa46b`. The focused rerun passed **11 tests, with 0 failures and 0 skips**. The fault-injection regression confirmed the committed diagnostic, native case ownership and source, and readback of both approved documents. M2-E1 stays pending.

- **[P2] A stdout failure can delete a completed report.** `Console.WriteLine` runs inside the same catch scope as report publication. An exception there enters `CASE_APPLIED_REPORT_FAILED` and deletes the JSON report after it has been flushed and closed. Limit report cleanup to report publication failures. Preserve the completed report and communicate the committed state if writing the console summary fails. This path was identified by inspection. [CLI report and console handling](../src/Pixel.Automation.Authoring.Cli/Program.cs#L357)
- **[P3] Restore successful CLI apply coverage.** The failure-injection case replaced the only separate-process apply that checked exit 0 and deserialized the applied report. Exercise both outcomes with independent projects or fresh plans, and keep the readback checks. [Separate-process regression](../src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs#L537)

**Luna handoff after Sol re-review · Ready for re-review; M2-E1 remains pending.** No commit was created. Exact uncommitted diff against `be461b07`: `git diff be461b07 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring.Cli/Program.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`.

- `src/Pixel.Automation.Authoring.Cli/Program.cs` now limits report cleanup and `CASE_APPLIED_REPORT_FAILED` to report serialization, flush, or close failures. It closes the report before writing the stdout summary. If that summary fails, it returns exit 1 with `CASE_APPLIED_SUMMARY_FAILED`, a committed outcome, fixture and case IDs, the preserved report path, and a `spec-read` command.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs` restores the separate-process success apply, verifies exit 0 and the deserialized planned case ID, and reads both approved Markdown files. Fresh plans exercise report-write failure and stdout-summary failure independently. The latter confirms the published report remains present and readable. The altered approval and invalid report destination checks remain.
- `docs/specification-authoring-tasks.md` records this re-review handoff and keeps M2-E1 pending.

Focused rerun passed **11 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

**Sol final re-review · Signed off.** Reviewed the uncommitted changes on `be461b07` with CLI blob `3ae1e0ca` and test blob `1f121cfa`. The CLI closes the report before printing the summary. Report-write failure identifies the committed case and removes the incomplete report. A stdout failure identifies the committed case and preserves the readable JSON report. Fresh plans exercise each failure, and the normal apply again verifies exit 0 and the planned case ID in the report. The regression reads back both approved Markdown documents in all three cases. The focused rerun passed **11 tests, with 0 failures and 0 skips**. Both review findings are resolved. Proceed to M2-E1.

### M2-E · Attach a specification to an existing empty case

After D3 sign-off, start the fresh Luna chat with E1 only. Return for review at each checkpoint.

#### M2-E1 handoff

**Luna handoff · Ready for Sol review; M2-E2 and M2-E3 remain pending.** Continued from the signed-off M2-D3 working tree at `be461b07`; no commit was created. Exact uncommitted diff: `git diff be461b07 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/ProjectExporter.cs src/Pixel.Automation.Authoring/ProjectInspectionService.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs src/Pixel.Automation.Authoring.Cli/Program.cs`.

- `src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs` adds read-only `PlanAttachCase`, targeting explicit native fixture and case IDs. It verifies fixture membership, case emptiness, enriched Markdown keys, and a selected registered data source. The returned plan includes the preserved case ID, proposed `TestSpec` workflow, source, resolved control IDs and versions, native writes, and editable/applied Markdown writes.
- `src/Pixel.Automation.Authoring/ProjectInspectionService.cs` exposes current project control pins so the attachment plan can resolve versions from native references, with the selected workspace capture as fallback.
- `src/Pixel.Automation.Authoring/ProjectAppendService.cs` and `src/Pixel.Automation.Authoring/ProjectExporter.cs` support staging the selected existing case with a registered source ID. Planning stages and verifies the proposal on a disposable copy; it does not publish project changes.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs` adds valid attachment, wrong-fixture, and populated-case coverage. The valid path checks the planned identity, workflow, source, four resolved pins, proposed writes, and unchanged project snapshot; rejected paths also preserve the snapshot. Existing signed-off D3 test coverage is retained.
- `src/Pixel.Automation.Authoring.Cli/Program.cs` carries the signed-off D3 changes; E1 adds no CLI command or apply path.

Focused attachment regression passed **1 test, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
```

Focused planning, transaction, and store rerun passed **12 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

**Sol review of M2-E1 · Changes requested.** Reviewed the uncommitted diff on `be461b07` with planner blob `59ef1c77`, staging blob `74b574b3`, exporter blob `8df4432c`, inspection blob `925f7bda`, and regression blob `bdedeba6`. The focused rerun passed **12 tests, with 0 failures and 0 skips**. The regression checks case identity, registered source selection, and project snapshots for successful planning and both rejected targets. Keep E2 and E3 pending.

- **[P2] A case with existing initialization passes the empty-case check.** The check only examines the process tree. Designer case initialization lives in the script referenced by `.test` metadata and runs even when the process tree has no steps. Staging can redirect that metadata to a new initialization script and drop the prior behavior. Check the referenced script as part of attachment eligibility and cover a script-only case. The existing tests seed empty scripts. [Attachment emptiness check](../src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs#L147) · [Staged initialization replacement](../src/Pixel.Automation.Authoring/ProjectExporter.cs#L284)
- **[P2] The reviewed control pins can disagree with the staged workflow.** The planner builds its pin list from Markdown and stages `nativeInput` independently. The positive regression reports four resolved pins for a script-only workflow that stages none of those bindings. A workflow can also stage a control absent from the Markdown review. Reconcile stable control IDs and versions against the staged workflow and native references. Cover a real control step, including its proposed new pin or existing project pin, and a mismatched binding. [Attachment pin construction](../src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs#L155) · [Current regression](../src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs#L231)
- **[P2] Attachment silently stages a rename when the native input omits a name.** The create-case helper defaults the workflow name from the Markdown title. The exporter writes that name into native metadata while `CaseName` still reports the original name. The regression expects both conflicting names. Preserve the existing display name by default and make any explicit rename visible in review. [Attachment workflow construction](../src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs#L174) · [Case metadata staging](../src/Pixel.Automation.Authoring/ProjectExporter.cs#L276)

**Luna handoff after Sol review · Ready for re-review; M2-E2 and M2-E3 remain pending.** Continued from the signed-off D3 base `be461b07`; no commit was created. Exact working-tree diff against that base: `git diff be461b07 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/ProjectExporter.cs src/Pixel.Automation.Authoring/ProjectInspectionService.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs src/Pixel.Automation.Authoring.Cli/Program.cs`.

- `src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs` checks both the process tree and the script referenced by native case metadata. It stages the proposed attachment and inspects the staged native case, then requires Markdown control IDs and step associations to match the workflow's actual stable controls. Returned pin records use staged versions and label each pin `existing` or `add`. The plan preserves the native display name when input is blank and reports old/proposed names for explicit renames; it verifies the proposed name against staged metadata.
- `src/Pixel.Automation.Authoring/ProjectAppendService.cs` exposes the staged project to read-only inspection for attachment planning. `src/Pixel.Automation.Authoring/ProjectExporter.cs` supports resolving a selected registered source while building that staged case. `src/Pixel.Automation.Authoring/ProjectInspectionService.cs` provides the current reference pins used to distinguish existing pins from additions.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs` now stages real control steps, checks one existing pin and two proposed additions, rejects a mismatched Markdown binding, rejects a script-only initialized case, and verifies omitted-name preservation and explicit rename review. Successful and rejected planning preserve the project snapshot. Existing wrong-fixture and populated-case coverage remains.
- `src/Pixel.Automation.Authoring.Cli/Program.cs` retains the signed-off D3 changes; E1 still adds no CLI or apply path.

Focused E1 regression passed **1 test, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
```

Focused planning, transaction, and store rerun passed **12 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

**Sol re-review of M2-E1 · Changes requested.** Reviewed the uncommitted changes on `be461b07` with planner blob `d06b6710`, staging blob `c06d3bc1`, exporter blob `8df4432c`, inspection blob `925f7bda`, and regression blob `c315e851`. The focused rerun passed **12 tests, with 0 failures and 0 skips**. The regression verifies rejection of a script-only initialized case, name preservation and explicit rename review, and control IDs and versions from native staging. The earlier pin finding remains open for compiled workflow step associations. Keep E2 and E3 pending.

- **[P2] Attachment uses the implementation action key for Markdown step bindings.** The planner compares each control use to Markdown by `StepSpec.Key`. The workflow compiler preserves the action key and the authored `ScenarioStepKey` separately. In the checked-in plan, the control action `fill-email` implements `enter-email`. A Markdown binding to `enter-email` would be rejected with `CASE_CONTROL_BINDING_MISMATCH` even with the correct control ID. Conversely, the current comparison can accept an action key that matches the Markdown while its explicit scenario step points elsewhere. Resolve the association using `ScenarioStepKey` when supplied, with `Key` as the fallback for native input that omits it. Verify both a compiled action with distinct keys and an incorrect association between steps that use the same set of stable controls. This path was identified by inspection. [Attachment binding comparison](../src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs#L210) · [Workflow compiler mapping](../src/Pixel.Automation.Authoring/WorkflowPlan.cs#L228) · [Example workflow action](../examples/authoring/pixel-identity-smoke-plan.json#L117)

**Luna handoff after final M2-E1 finding · Ready for Sol re-review; M2-E2 and M2-E3 remain pending.** Continued from the uncommitted working tree on `be461b07`; no commit was created. Exact working-tree diff against that base: `git diff be461b07 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/ProjectExporter.cs src/Pixel.Automation.Authoring/ProjectInspectionService.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs src/Pixel.Automation.Authoring.Cli/Program.cs`.

- `src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs` now matches control bindings to `StepSpec.ScenarioStepKey` when nonblank and falls back to `StepSpec.Key` when omitted. It retains the staged-workflow stable control ID and native reference-version checks from the prior E1 review fixes.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs` compiles a plan where implementation action keys differ from scenario step keys. It verifies the correct scenario bindings plan successfully, an incorrect scenario association is rejected while stable control IDs are unchanged, and both outcomes leave the project snapshot unchanged. A compiled workflow with omitted scenario keys verifies the action-key fallback.
- `docs/specification-authoring-tasks.md` records the final E1 finding resolution and review gate. `src/Pixel.Automation.Authoring.Cli/Program.cs` continues to carry the signed-off D3 changes; no E2 apply or E3 CLI work was added.

Focused attachment regression passed **1 test, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
```

The full focused planning, transaction, and store rerun passed **12 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

**Sol final re-review of M2-E1 · Signed off.** Reviewed the uncommitted changes on `be461b07` with planner blob `c5c161c1`, staging blob `c06d3bc1`, exporter blob `8df4432c`, inspection blob `925f7bda`, and regression blob `9a7aee40`. The planner uses the authored `ScenarioStepKey` when present and falls back to the action key when omitted. The regression accepts a compiled workflow with distinct keys, rejects an incorrect association with the same stable control IDs, and verifies that both outcomes preserve the project snapshot. The focused rerun passed **12 tests, with 0 failures and 0 skips**. The E1 findings are resolved. Proceed to E2 and return for review before E3.

1. **M2-E1 · Plan attachment.** Select a manually created case by native fixture and case IDs. Verify ownership and that the case is empty. Plan to populate it in place using an existing registered data source. Review the workflow, source, control pins, and proposed native and Markdown writes. Verify planning leaves the project unchanged.
2. **M2-E2 · Apply attachment.** Recheck approval under the project write lock. Publish the workflow and exact approved `editable.md` and `applied.md` in one recoverable transaction. Verify that the case retains its ID and that stale or rejected approvals and interrupted publication preserve the prior state.
3. **M2-E3 · Expose the CLI and verify M2.** Create an empty fixture in one session, add its first case in a fresh session, then attach a spec to a second case created manually. Verify that a Designer rename preserves the association and that two cases sharing a renamed capture keep their control IDs and show the current central pin at review without Markdown rewrites. Record the evidence for the final M2 review before M3.

#### M2-E2 handoff

**Luna handoff · Ready for Sol review; M2-E3 remains pending.** Continued from the signed-off uncommitted M2-D3/M2-E1 working tree on `be461b07`; no commit was created. Exact working-tree diff against that base:

```powershell
git diff be461b07 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring.Cli/Program.cs src/Pixel.Automation.Authoring/AutomationSpec.cs src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/NativeProjectVerifier.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/ProjectExporter.cs src/Pixel.Automation.Authoring/ProjectInspectionService.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
```

Changed files:

- `src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs` adds `ApplyAttachCase` and an internal publication hook. It compares the full current attachment review with the approval, then passes the approved native plan and exact Markdown bytes into the append transaction. It rechecks the selected case's ownership and emptiness against the locked staged snapshot immediately before workflow staging.
- `src/Pixel.Automation.Authoring/ProjectAppendService.cs` stages the update to the existing case and both approved documents together. It allows replacement only for those explicitly supplied additional Markdown paths in attachment apply, and the transaction restores their prior contents along with native files after an interrupted publication. The existing lock/revision and staged-write approval checks remain in force.
- `src/Pixel.Automation.Authoring/AutomationSpec.cs` exposes the existing JSON options through a shared serialization helper used for deep approval comparison.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs` extends attachment coverage with successful apply/readback, altered and stale approval rejection, and deterministic publication interruption. The failure cases begin with existing contents in both Markdown destinations and verify unchanged project snapshots and preserved document contents; success retains the manually assigned case ID and replaces both documents with the exact approved Markdown. Earlier E1 controls, source, emptiness, name, step-association, and unchanged-planning checks remain.
- `src/Pixel.Automation.Authoring.Cli/Program.cs`, `src/Pixel.Automation.Authoring/ProjectExporter.cs`, and `src/Pixel.Automation.Authoring/ProjectInspectionService.cs` retain the signed-off D3 and E1 changes; E2 adds no CLI command or E3 behavior.
- `docs/specification-authoring-tasks.md` records this handoff and leaves M2-E3 pending.

Focused attachment apply regression passed **1 test, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
```

Focused planning, transaction, and store suite passed **12 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

**Sol review of M2-E2 · Changes requested.** Reviewed the uncommitted changes on `be461b07` with planner blob `1e329a5f`, staging blob `88a0fb6f`, and regression blob `9732a659`. The focused rerun passed **12 tests, with 0 failures and 0 skips**. The regression verifies rejection of stale and altered approvals and successful readback under the original case ID. Keep E3 pending.

- **[P2] Apply can reject its own valid attachment plan when an empty case already has a saved check baseline.** Planning sets `AcknowledgeMissingScenarioBaseline` to `true` in the hashed request. Apply reconstructs the request using `NativePlan.ScenarioBaselineAcknowledged`, a derived flag that is `false` when the saved baseline is sufficient. The locked request-hash check then rejects the unchanged approval. Use the same request normalization for planning and apply, and cover an eligible empty case with a usable saved baseline. Identified by code inspection. [Planning normalization](../src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs#L180) · [Apply normalization](../src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs#L306) · [Derived baseline flag](../src/Pixel.Automation.Authoring/ProjectAppendService.cs#L208)
- **[P3] The interruption regression stops before the case workflow has been replaced.** It throws after the second write. In the current fixture, existing Markdown destinations are ordered before the case `.proc` update, with any added files first. The final snapshot check can therefore pass without exercising restoration of the case workflow. Trigger the interruption after the case `.proc` and both Markdown files have changed, then verify their restoration. Also exercise a fresh manual case whose Markdown destinations are absent before apply. [Interruption hook](../src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs#L398) · [Publication ordering](../src/Pixel.Automation.Authoring/ProjectAppendService.cs#L384)

**Luna handoff after Sol review · Ready for re-review; M2-E3 remains pending.** The two findings are addressed in the current uncommitted working tree on `be461b07`; no commit was created. Exact diff against that base:

```powershell
git diff be461b07 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring.Cli/Program.cs src/Pixel.Automation.Authoring/AutomationSpec.cs src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/ProjectExporter.cs src/Pixel.Automation.Authoring/ProjectInspectionService.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
```

- `src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs` now uses one `NormalizeAttachmentInput` path for both planning and apply. It preserves the normalized request's acknowledgement value in the request hash and does not substitute the derived `ScenarioBaselineAcknowledged` result. Planning can therefore report that a saved check baseline makes the derived acknowledgement unnecessary, while apply still reproduces the identical approved request.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs` seeds an eligible empty manual case with a usable saved scenario-check baseline, asserts the derived acknowledgement is false, and applies the unchanged approval while retaining the native case ID. Its publication hook waits until the case `.proc` and both Markdown destinations contain the proposed writes, asserts that this state was reached before throwing, then verifies rollback restores the exact prior project snapshot, process hash, and both prior Markdown contents. A second fresh manual case verifies successful apply when both Markdown destinations are absent before publication.
- `docs/specification-authoring-tasks.md` records the review resolutions and keeps E3 pending. The signed-off D3/E1 changes remain part of this uncommitted diff; no CLI or E3 work was added.

Focused attachment regression passed **1 test, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
```

Focused planning, transaction, and store suite passed **12 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

**Sol final re-review of M2-E2 · Signed off.** Reviewed the uncommitted changes on `be461b07` with planner blob `eaca2763`, staging blob `88a0fb6f`, and regression blob `0b7089d1`. Planning and apply use the same normalization, and the saved-baseline case applies its unchanged approval under the original case ID. The interruption test observes the new process and both Markdown documents before throwing, then verifies restoration of the prior project snapshot. A fresh manual case also gets both documents when the destinations are absent. The focused rerun passed **12 tests, with 0 failures and 0 skips**. Both E2 findings are resolved. Proceed to E3 and return for the final M2 review before M3.

#### M2-E3 handoff

**Luna handoff · Ready for final M2 review; M3 remains pending.** Continued from the signed-off uncommitted D3/E1/E2 working tree on `be461b07`; no commit was created. Exact diff against that base:

```powershell
git diff be461b07 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring.Cli/Program.cs src/Pixel.Automation.Authoring/AutomationSpec.cs src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/NativeProjectVerifier.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/ProjectExporter.cs src/Pixel.Automation.Authoring/ProjectInspectionService.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
```

Changed files: `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring.Cli/Program.cs`, `src/Pixel.Automation.Authoring/AutomationSpec.cs`, `src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs`, `src/Pixel.Automation.Authoring/NativeProjectVerifier.cs`, `src/Pixel.Automation.Authoring/ProjectAppendService.cs`, `src/Pixel.Automation.Authoring/ProjectExporter.cs`, `src/Pixel.Automation.Authoring/ProjectInspectionService.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`.

- `src/Pixel.Automation.Authoring.Cli/Program.cs` exposes `case-attach-plan` and `case-attach-apply`, requiring explicit `--fixture-id` and `--case-id` and using `CaseSpecificationAttachmentPlan` as the saved approval. It follows D3 report destination and diagnostic behavior. If report publication fails after apply, it returns a committed outcome with fixture/case IDs and a `spec-read` command; stdout failure preserves the completed report.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs` adds a separate-process end-to-end regression. CLI fixture plan/apply creates an empty fixture, then fresh `case-spec-plan`/`case-spec-apply` processes add its first case. The test creates another native empty case manually, plans and applies attachment by IDs in separate processes, and verifies the preserved case ID and `spec-read` contents for both approved documents. A stale attachment plan is rejected with exit 2, no report, and an unchanged post-edit project snapshot. A report-write injection after another attachment commit verifies exit 1, `outcome: committed`, IDs, and the readback instruction.
- The same regression renames the attached case in native metadata and confirms `spec-read` still resolves the association by native case ID. It renames one captured control and advances its central reference pin to `10.2`; a separate `project-inspect` process reports the same stable control ID and current version for both cases sharing it. Hash comparisons confirm both Markdown documents for both cases remain byte-for-byte unchanged by the capture rename.
- `docs/specification-authoring-tasks.md` records this final M2 review handoff. M3 changes have not started.

Focused M2-E3 end-to-end regression passed **1 test, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~M2AttachmentCliCompletesSeparateProcessWorkflowAndTracksDesignerChanges" --logger "console;verbosity=minimal"
```

Focused planning, transaction, store, and CLI suite passed **13 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

**Sol review of M2-E3 · CLI verified, final M2 sign-off pending.** Reviewed the uncommitted changes on `be461b07` with CLI blob `52729c4c` and regression blob `05136abb`. All **13 focused tests passed, with 0 failures and 0 skips**. The separate-process regression verifies fixture creation, adding the first case, attaching to the second by native ID, Markdown readback, stale approval rejection, and the committed diagnostic after a report-write failure.

- **Designer acceptance evidence · Completed.** The project was opened from `E:\dev\pixel-automation-1\.builds\Debug\Designer\net10.0-windows\Automations\328a7874-87d1-69b4-e50f-6ea8d469278c`. Its first case was added by separate `case-spec-plan` and `case-spec-apply` CLI processes after creating fixture `7b458f43-18dd-4bc6-3cfb-3073c90d5f72`; the first case ID is `8ec34f40-ba47-162e-a3e4-a2322664c5c6`. Designer then created `Test#2`, native case ID `bf380f87-e83b-4029-810b-33f9dbaffa24`. Before the attachment command could plan, CLI verification exposed that Designer saves a new case root with type tag `TestCase`, while the verifier accepted only the case ID tag. `src/Pixel.Automation.Authoring/NativeProjectVerifier.cs` now accepts either native case ID or `TestCase` for that root tag while still checking the path and metadata IDs; the separate-process regression now builds its manual case with the Designer tag. The focused regression passed after this correction.
- Attachment planning and apply ran in separate CLI processes with the explicit fixture/case IDs and saved approval. The plan retained display name `Test#2`, used registered source `88b1a24c-6174-b29a-4d48-02cda63d08b4` (`Stock Search Rows`), and resolved four existing pins at `1.0`. Apply populated the existing case ID `bf380f87-e83b-4029-810b-33f9dbaffa24`. `spec-read` invoked with that original case ID returned both `editable.md` and `applied.md` under `Specifications/Fixtures/7b458f43-18dd-4bc6-3cfb-3073c90d5f72/Cases/bf380f87-e83b-4029-810b-33f9dbaffa24/`; both documents retain key `verify-stock-search-second` and were readable at 1,924 characters each.
- The user renamed the attached case to `Verify Search` and the shared control capture from `Search Box` to `Search Bar` through Designer. Re-catalog discovered `Search Bar` as control ID `58a74cfc-174b-420e-a293-5b87b742ce28`, still at version `1.0`. `project-inspect` reports that same stable ID and version `1.0` for both first case `8ec34f40-ba47-162e-a3e4-a2322664c5c6` and attached case `bf380f87-e83b-4029-810b-33f9dbaffa24`; the central pin is `1.0`. `spec-read` by the original attached case ID still returns both documents.
- SHA-256 values before rename → after rename (identical): first case `8ec34f40-ba47-162e-a3e4-a2322664c5c6/editable.md` and `applied.md`: `F20E4C82E9479F3CB6323AAD0B1349209431F036AB88FAF2FF25CA976DA7DB31`; attached case `bf380f87-e83b-4029-810b-33f9dbaffa24/editable.md` and `applied.md`: `D184E6A7619DBDDF61649BBAE168959581B773DC765C4FBDD7EA844A01C87373`. The four byte-for-byte hash comparisons all passed.
- `project-inspect`, `spec-read`, and post-rename `catalog` results are retained under `.builds/m2-e3-designer-session-7b8ec1f62c96493890c8f4e4d1693a14/` (`post-rename-inspection.json`, `post-rename-spec-read.json`, and `post-rename-catalog/context.json`). Project ID: `328a7874-87d1-69b4-e50f-6ea8d469278c`; application ID: `fe1c0b00-a372-43a8-b27d-d61d9d099401`.

Focused separate-process regression passed **1 test, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~M2AttachmentCliCompletesSeparateProcessWorkflowAndTracksDesignerChanges" --logger "console;verbosity=minimal"
```

Focused planning, transaction, store, and CLI suite rerun passed **13 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~ProjectWriteTransactionTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

`git diff --check` passed. No commit was created; M2-E3 is ready for final Sol review, and M3 remains pending.

**Sol final M2 review · Signed off.** Reviewed the uncommitted changes on `be461b07` with CLI blob `52729c4c`, verifier blob `02388457`, and regression blob `8cade0c0`. The verifier accepts the Designer `TestCase` root tag and still checks the native fixture and case IDs against the path. The focused rerun passed **13 tests, with 0 failures and 0 skips**. The retained inspection and readback reports confirm that the existing case ID survives attachment and the Designer rename. The before and after catalogs show `Search Box` becoming `Search Bar` under the same control ID, and both cases report the central pin `1.0`. The four live Markdown hashes match the recorded pre-rename hashes and the approved input files. Proceed to the first M3 checkpoint for scoped case-edit planning.

## M3 checkpoint and session handoff

Start with M3-A1 only. Each Luna session takes one row, records its diff or commit, test commands, results, and any remaining checks, then stops for Sol review. The acceptance criteria below define the evidence for each review. M4 begins after final M3 sign-off.

| Checkpoint | Status | Deliverable |
| --- | --- | --- |
| M3-A1 | Ready | Case baseline format and readback |
| M3-A2 | Pending | Capture the baseline on case creation and attachment |
| M3-B1 | Pending | Read-only three-way case edit plan |
| M3-B2 | Pending | Transactional scoped case apply |
| M3-B3 | Pending | Explicit case regeneration |
| M3-B4 | Pending | Case edit CLI and fresh-session verification |
| M3-C1 | Pending | Fixture lifecycle baseline capture and readback |
| M3-C2 | Pending | Read-only plan for one fixture lifecycle scope |
| M3-C3 | Pending | Transactional fixture lifecycle apply |
| M3-C4 | Pending | Fixture CLI, runner verification, and final M3 review |

### M3-A1 · Define and read the case baseline

Define a versioned native workflow baseline stored beside the case specification, outside `Temp`. Associate it with the native project version, fixture and case IDs, and the exact `applied.md` revision. Represent stable specification step keys, their native component ownership, and the native content and ordering needed to detect an overlapping edit. Reuse existing provenance where it provides these associations. Implement library readback with a hand-built test baseline. Production capture belongs to A2 and edit planning belongs to B1.

**Acceptance.** A fresh reader resolves the baseline by native IDs after a case display-name change. It returns the saved content even when the live process has changed. An M2 case without the new baseline reports it as missing. Wrong ownership, an incompatible baseline version, or a mismatched applied Markdown digest gives an actionable diagnostic. All reads leave the project snapshot unchanged.

### M3-A2 · Capture the case baseline on create and attach

Wire the A1 format into the existing case creation and attachment transactions. Capture the generated native case from staging and publish its baseline with both Markdown documents and the native workflow. Existing M2 cases keep their missing-baseline status until a qualifying approved apply records a baseline.

**Acceptance.** Create one case and attach one manually created case. In a fresh reader, each baseline matches the exact approved Markdown and staged native step associations. A stale approval or interruption after publication starts leaves the prior files intact and adds no baseline for an unsuccessful apply. Existing M2 case CLI flows still pass.

### M3-B1 · Plan one scoped case edit

Build a library planner for one existing case. Compare the last applied Markdown and native baseline, the revised enriched spec and proposed workflow, and the live case. Reuse M1's step matching. Use stable keys and native ownership to identify the affected step and distinguish live edits outside its scope from overlap or ambiguous ownership. Emit a review with the target IDs, project revision, the proposed step and write scope, old and new check expectations, and the data source and resolved pins used by the change. Apply belongs to B2.

**Acceptance.** Replace one spec step while retaining an unrelated Designer change and an unmapped native component in the staged proposal. Editing the same native step in Designer produces a conflict with the affected key and both changes. A changed expected value is visible in review. Missing baseline and ambiguous ownership yield diagnostics and no approvable scoped plan. Each scenario leaves the project snapshot unchanged.

### M3-B2 · Apply the scoped case edit

Apply an approved B1 plan under the project write lock. Revalidate the revision, baseline, approved Markdown and workflow, resolved bindings, and staged write scope. Publish the scoped native edit, approved Markdown, and the updated baseline in the existing recoverable transaction. Full case replacement belongs to B3.

**Acceptance.** Apply the one-step proposal and read back the same native case ID, the intended changed step, the unrelated Designer edit, and the advanced baseline in a fresh reader. Sibling case files and native content outside the approved scope have matching before and after hashes. An unresolved overlap, altered or stale approval, and interruption after native and specification publication starts each leave the original project and baseline intact.

### M3-B3 · Add explicit full-case regeneration

Add a separate library plan and apply operation for intentionally replacing the workflow of one existing case. Show the replacement scope and any existing native content that would be removed. If the baseline is missing, show the available stored Markdown and live native evidence, and bind approval to the explicit replacement. Reuse the B2 transaction and baseline publication.

**Acceptance.** A baseline-less case can be regenerated only with approval for that exact replacement. A scoped edit approval cannot authorize regeneration. A successful replacement keeps the native case ID and sibling cases, and writes a baseline usable by B1. A changed expectation appears in review, and stale or altered replacement approval leaves the project unchanged.

### M3-B4 · Expose case operations and verify across sessions

Expose the approved case operations through the CLI. Use explicit native fixture and case IDs, a saved approval, and the M2 diagnostics and report handling conventions. Exercise the scoped edit through separate plan and apply processes, then use the existing local runner on the selected case.

**Acceptance.** Create a baseline-backed case, make an unrelated edit in Designer, and update one specification step from a fresh CLI process. Read back the same case ID, the preserved Designer edit, unchanged sibling cases, and the approved expectation. Show the overlap diagnostic on an independent conflicting edit. Verify regeneration is an explicit CLI operation and record the scoped case's run result, data rows, and check outcome.

### M3-C1 · Capture and read fixture lifecycle baselines

Extend the baseline store to fixture lifecycle workflows. Record each of the four lifecycle scopes separately and bind them to the native fixture and applied fixture Markdown. Capture the baseline when creating a fixture specification through the existing transaction. Lifecycle edit planning belongs to C2.

**Acceptance.** Create a fixture with once-per-fixture and per-row hooks. A fresh reader distinguishes all four saved scopes, including empty scopes, and resolves their stable step keys and native ownership. A legacy M2 fixture reports a missing baseline. An interrupted fixture creation restores the prior project state, including the native fixture list, Markdown destinations, and baseline destination.

### M3-C2 · Plan one fixture lifecycle scope

Build a read-only library plan that selects a fixture by native ID and targets one lifecycle scope. Compare the saved, revised, and live scope, and show proposed writes, control pins, scope, execution frequency, and the affected case IDs and names. Use the existing review rules for changed expectations and overlapping Designer edits.

**Acceptance.** Exercise a once-per-fixture plan and a per-row plan with two cases in the fixture. Both cases appear in the impact review. A Designer edit in another lifecycle scope is preserved in the staged proposal. An overlapping change identifies the affected scope and step and blocks the plan pending a decision. The live project and case workflows stay unchanged during planning.

### M3-C3 · Apply the fixture lifecycle edit

Revalidate the approved C2 scope and affected cases under the project write lock. Publish the targeted native lifecycle change, fixture Markdown, and updated fixture baseline through the recoverable transaction.

**Acceptance.** Apply a lifecycle edit and read back the changed native steps in the selected scope under the same fixture ID. Other lifecycle scopes and case workflows retain their prior content. A changed affected-case list or revision invalidates approval. An interruption after both native and specification writes have landed restores the prior project snapshot and fixture baseline.

### M3-C4 · Expose fixture editing and verify M3 in the runner

Expose the fixture lifecycle plan and apply through the CLI with explicit fixture ID and scope. Verify the saved approval across separate processes. Run all affected cases with enough rows to distinguish once-per-fixture from per-row behavior.

**Acceptance.** Record the chosen scopes, affected case IDs, actual case and row counts, and setup and teardown observations. The runner evidence shows a once-per-fixture hook firing once for the fixture and a per-row hook firing for each executed row. Run the focused authoring regression suite and hand off the case-edit, overlap, and fixture-lifecycle evidence for final M3 review.
