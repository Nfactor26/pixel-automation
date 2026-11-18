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
| M3-A1 | Signed off | Durable case baseline readback supports ordered component mappings and saved script digests |
| M3-A2 | Signed off | Capture case baselines on creation and attachment, with ownership validation before publication |
| M3-B1 | Signed off | Read-only scoped staging preserves native slot identity and prior evidence for unrelated steps |
| M3-B2 | Signed off | Scoped apply validates approval and active version under the write lock and publishes through the recoverable transaction |
| M3-B3 | Signed off | Explicit regeneration reviews prior script evidence and transactionally replaces the approved case workflow and case-owned scripts |
| M3-B4 | Signed off | Genuine Designer preservation, separate-process CLI edit/regeneration, conflict rejection, and passing scoped local check |
| M3-C1 | Signed off | Four-scope fixture lifecycle baselines preserve complete provenance-to-spec associations, legacy missing state, and transaction rollback |
| M3-C2 | Signed off | Read-only selected-scope lifecycle planning reports impacts, bindings, expectations, topology conflicts, and preserves live state |
| M3-C3 | Signed off | Lock-time plan revalidation and recoverable publication preserve other scopes and cases |
| M3-C4 | Signed off | Separate-process lifecycle CLI approval and four-row runner evidence confirm once-per-fixture and per-row hook frequency |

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

## M4 checkpoint and session handoff

M3 is complete. Implement one M4 checkpoint per Luna session and stop for Sol review at each gate. The M4 goal is to add row models and sources to an existing project, let a later session select the source by native ID or unique name, and report actual execution rows.

| Checkpoint | Status | Deliverable |
| --- | --- | --- |
| M4-A1 | Pending | Read-only row model/source inventory, field compatibility, and source resolution |
| M4-A2 | Pending | Read-only plan for row model and source creation or compatible source selection |
| M4-B1 | Pending | Transactional apply for an approved row model/source plan |
| M4-B2 | Pending | CLI, fresh-session source selection, and runner row-count verification |

### M4-A1 · Inspect row models and resolve sources

Add read-only inspection for the existing project's row models and data sources. Report stable native IDs, unique names, row-model fields and types, source row types, and field compatibility with a requested row shape. Resolve a source by ID or unique name. When selection is omitted, return compatible candidates with a concise reason for each; do not silently choose among multiple candidates. No project writes or new-source questionnaire in this checkpoint.

**Acceptance.** Cover a project with no sources, exactly one compatible source, multiple compatible sources, a duplicate/ambiguous name, and an incompatible field type. ID and unique-name selection resolve the same native source. Reports explain compatibility or the precise mismatch and leave the project snapshot unchanged.

### M4-A2 · Plan row model and source changes

Create a read-only plan for the requested row model fields and data source. It may use an explicitly selected compatible existing source or propose a new source when none is suitable or the user requested one. Include the model/source write set, field/type compatibility, native IDs or planned IDs, base revision, and a short rationale for the source recommendation. Mark a short questionnaire as required only when new-source details are genuinely missing; return only the missing inputs the agent needs to ask for. Do not publish files.

**Acceptance.** A compatible existing source produces a plan without requesting new-source details. Ambiguous candidates require explicit selection and produce no approvable plan. An incompatible source identifies the field mismatch. A new-source proposal lists the minimal missing questionnaire inputs; once supplied, it produces a deterministic reviewable plan. Planning is read-only in every case.

### M4-B1 · Apply an approved model/source plan

Apply the approved M4-A2 plan under the project write lock and existing recoverable transaction. Revalidate project/version, revision, model/source destinations, field compatibility, and the approved write contents. Publish only the planned model, source, and required native references; preserve existing models, sources, fixtures, and cases.

**Acceptance.** Apply a new row model and source, then read both back by stable native identity and verify the source references the requested row type and fields. Stale or altered approval is rejected without writes. An injected interruption after publication starts restores the complete project snapshot. Selecting an existing compatible source does not rewrite its files.

### M4-B2 · Expose the flow and verify across sessions

Expose inspection, planning, and apply through the authoring CLI using explicit project/version and saved approvals. Exercise model/source creation in one process/session, then select the created source by ID and unique name from a fresh process/session. Run the resulting cases through the existing runner and report the actual rows executed. Surface recommendation rationale and questionnaire-required state in agent-readable output without adding free-form user interaction to the CLI.

**Acceptance.** Separate CLI processes can inspect, plan, apply, read back, and select the saved source. Verify no-input compatible-source recommendation, explicit ID/name selection, ambiguity rejection, and new-source questionnaire metadata. Run a case with known data rows and confirm the reported executed row count matches the runner evidence. Run focused authoring regressions and record commands, outputs, changed files, and remaining limitations. Stop for final M4 review; do not begin future framework portability or prefab work.
#### M3-A1 handoff

**Luna handoff · Ready for Sol review; M3-A2 and later checkpoints remain pending.** Started from clean `pixel/agent-driven` at `c669c82892dc6a92200e5949fc405107d95b4a89`; no commit was created. Exact diff:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/AutomationSpec.cs src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs src/Pixel.Automation.Authoring/ProvenanceMetadata.cs src/Pixel.Automation.Authoring/SpecificationStore.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs
```

Changed files: `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/AutomationSpec.cs`, `src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs`, `src/Pixel.Automation.Authoring/ProvenanceMetadata.cs`, `src/Pixel.Automation.Authoring/SpecificationStore.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs`.

- `src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs` defines schema version 1 at `Specifications/Fixtures/{fixtureId}/Cases/{caseId}/workflow-baseline.json`, beside the case Markdown and outside `Temp`. The header records project version, fixture/case IDs, and uppercase SHA-256 of the exact `applied.md` bytes. Each saved step carries the stable spec key, provenance key, native component ID/type, scope and fixture/case owner, parent and slot, native order, and serialized native content.
- `src/Pixel.Automation.Authoring/SpecificationStore.cs` adds read-only `ReadCaseWorkflowBaseline`. It resolves and validates the native IDs, reports a missing baseline for M2 cases, rejects unsupported schema versions, wrong version/fixture/case or component ownership, missing provenance, malformed saved content, and a changed applied Markdown digest with specific diagnostics. It returns the saved baseline content and does not reconstruct it from the live process.
- `src/Pixel.Automation.Authoring/ProvenanceMetadata.cs` exposes a read-only merged provenance view that preserves the original associations even when a native component has since changed or disappeared. Baseline validation uses the saved `StepOrigin` mapping to verify stable step keys and component ownership.
- `src/Pixel.Automation.Authoring/AutomationSpec.cs` extends `AuthoringException` to populate file/line diagnostic fields for actionable baseline read errors.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs` hand-builds the baseline and provenance. It renames native case metadata and mutates live component content/order, then verifies ID-based readback returns the saved native content/order. It also verifies M2 missing status, incorrect baseline/component ownership, unsupported schema, and applied digest mismatch. Snapshots confirm successful, missing, and rejected reads do not modify project files.
- No production baseline capture, CLI behavior, or edit planning was added; those remain A2 and B1 work.

Focused baseline and existing specification-store tests passed **2 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

`git diff --check` passed. Stop here for Sol review; M3-A2 remains pending.

**Sol review of M3-A1 · Changes requested.** Reviewed the uncommitted changes on `c669c828` with baseline blob `0e0bf34c`, store blob `9c3acca9`, provenance blob `cd576939`, and regression blob `52245fd2`. Both focused tests passed. The current regression verifies read-only lookup after a rename and the requested header diagnostics. The following format and readback findings were identified by inspection. Keep A2 pending.

- **[P2] A saved baseline becomes unreadable after Designer clears `Temp`.** The reader requires a matching live provenance entry for every saved component. Designer can delete the version's `Temp` directory on open when compiling its data model, so an intact baseline and matching `applied.md` can fail with `CASE_BASELINE_STEP_OWNER_MISMATCH`. Store enough provenance in the baseline to validate the saved associations without the live provenance file. Add a readback regression with `Temp` absent and preserve the existing provenance lookup behavior for other callers. [Baseline provenance check](../src/Pixel.Automation.Authoring/SpecificationStore.cs#L155) · [Designer temp cleanup](../src/Pixel.Automation.Designer.ViewModels/AutomationBuilder/ProjectManager.cs#L269)
- **[P2] The reader rejects a spec step implemented by multiple native components.** It requires `SpecStepKey` to be globally unique across component records. The checked-in workflow maps multiple distinct actions to `enter-email`, which the compiler records as the same scenario step key. Support an ordered set of distinct native components per spec step while rejecting duplicate or conflicting component ownership. Test a real key from `applied.md` with two distinct component mappings. [Duplicate-key validation](../src/Pixel.Automation.Authoring/SpecificationStore.cs#L147) · [Example workflow](../examples/authoring/pixel-identity-smoke-plan.json#L130)
- **[P2] The format cannot detect edits to referenced scripts when the component JSON is unchanged.** Native component JSON stores paths for actor scripts and scripted arguments. Their executable content lives in separate files, so a Designer edit to a script can leave the saved component JSON and order unchanged. Include a durable per-component representation of referenced script paths and their saved contents or digests. Hand-build a baseline for a script-backed step and verify readback retains evidence of the original script after the live file changes. [Baseline component format](../src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs#L18) · [Actor script export](../src/Pixel.Automation.Authoring/ProjectExporter.cs#L938) · [Scripted argument export](../src/Pixel.Automation.Authoring/ProjectExporter.cs#L1037)

**Luna response to Sol review · Ready for re-review; M3-A2 remains pending.** Continued in the uncommitted working tree on `c669c82892dc6a92200e5949fc405107d95b4a89`; no commit was created. Exact diff against the base:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/AutomationSpec.cs src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs src/Pixel.Automation.Authoring/SpecificationStore.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs
```

Changed files: `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/AutomationSpec.cs`, `src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs`, `src/Pixel.Automation.Authoring/SpecificationStore.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs`. The existing `ProvenanceMetadata.Read` implementation remains unchanged.

- The baseline stores each component's owner scope and native fixture/case IDs, provenance key, and saved scenario-step key. Readback validates these saved associations without consulting `Temp`. The hand-built regression reads successfully after deleting `Temp`; separately, `ProvenanceMetadata.Read` still returns its filtered entries while `Temp` exists and returns empty after it is removed.
- A stable spec step key may now own multiple distinct native component IDs. Each mapping records a zero-based `ComponentOrder`; readback requires contiguous distinct order values, unique native component IDs and provenance keys, and that the stable key exists in `applied.md`. The test maps two real native components to the applied key `check-ticker` and verifies their saved order; duplicate component and provenance mappings remain rejected.
- Each baseline component can record script references with slash-separated version-relative paths and SHA-256 digests. The test hand-builds evidence for an actor script and a scripted argument, captures the native component JSON, changes both live script files, and confirms the component JSON stays byte-identical while readback retains the original paths and digests.
- Existing read-only checks remain: native ID lookup after case display-name change, saved content after live process edits, missing-baseline status, ownership/association/schema/applied-digest diagnostics, and unchanged project snapshots for successful and rejected reads.
- Production baseline capture remains M3-A2 work; edit planning remains M3-B1 work.

Focused baseline and specification-store tests passed **2 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

`git diff --check` passed. Stop for Sol re-review at M3-A1; M3-A2 remains pending.

#### M3-A2 handoff

**Luna handoff · Ready for Sol review; M3-B1 remains pending.** Continued from the signed-off, uncommitted M3-A1 working tree on `c669c82892dc6a92200e5949fc405107d95b4a89`; no commit was created. Exact diff against that base:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/AutomationSpec.cs src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/SpecificationStore.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
```

Changed files: `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/AutomationSpec.cs`, `src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs`, `src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs`, `src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs`, `src/Pixel.Automation.Authoring/ProjectAppendService.cs`, `src/Pixel.Automation.Authoring/SpecificationStore.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`.

- `CaseWorkflowBaselineCapture` reads the staged native case and staged provenance, keeps only stable step associations represented in the exact staged `applied.md`, captures native component IDs, ownership, parent/slot and process order, and hashes each referenced version-relative actor or argument script. It hashes the exact staged `applied.md` bytes. Empty created cases receive a valid baseline with an empty step collection.
- Case creation and attachment plans include the baseline destination. Apply recreates it from staged outputs while validating the approved writes; the transaction publishes the baseline with the staged native workflow and editable/applied Markdown. Rejected or stale approvals are checked before baseline capture/publication.
- The creation regression reads a baseline from a fresh `SpecificationStore` and checks the exact applied Markdown digest. The attachment regression starts with a manually created case and reads its baseline through a fresh store. It verifies two components associate to `check-ticker`, and a captured actor script has a saved digest.
- Stale approval is verified to leave no baseline. The injected interruption checks that the native process, both Markdown files, and baseline have all been published before it throws; rollback restores the prior project snapshot and Markdown contents and removes the newly published baseline. Existing M2 cases continue to report the baseline as missing in the A1 regression.
- The focused `FixtureSpecificationPlannerTests` set includes the existing separate-process case-spec CLI regressions.

Focused M3 baseline, specification-store, case transaction, and CLI regression tests passed **9 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

`git diff --check` passed. Stop for Sol review at M3-A2; M3-B1 remains pending.

**Sol final re-review of M3-A1 · Signed off.** Reviewed the uncommitted changes on `c669c828` with baseline blob `93b42493`, store blob `0945ccdf`, and regression blob `d3b4a513`. The baseline reads after `Temp` removal and keeps two ordered native components under the same applied step key while rejecting duplicate ownership. The regression edits both a referenced actor script and a scripted argument file without changing the process JSON, then verifies the saved digests and unchanged project snapshot on readback. Existing provenance lookup code matches the base revision. The focused baseline, store, planning, and transaction suite passed **14 tests, with 0 failures and 0 skips**. Proceed to A2 for production capture and return for review before B1.

**Sol review of M3-A2 · Changes requested.** Reviewed the uncommitted changes on `c669c828` with capture blob `048a759e`, staging blob `8c98e548`, planner blob `51d09053`, and regression blob `bc593d21`. All **14 focused tests passed, with 0 failures and 0 skips**. The tests verify baseline publication and readback, stale rejection, and rollback after the workflow, both Markdown files, and baseline have landed. Inspection found two gaps in the captured native evidence. Keep B1 pending.

- **[P2] Component order can disagree with the staged workflow.** Capture sorts mapped components by their local `ProcessOrder`, then by provenance key, before assigning `ComponentOrder`. Two control actions in the same spec step can each have `ProcessOrder = 1` inside different control parents, even when the parents execute in a defined sequence. The tie then sorts by implementation name. Derive the saved order from native parent and slot traversal while retaining the local order separately. Add a production capture test with two actions for one step under distinct parents, with implementation keys that sort in reverse execution order. [Capture ordering](../src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs#L21)
- **[P2] The baseline omits generated components that carry part of the step's behavior.** The exporter creates separate control entities for an action and records provenance only for its configured actor. Capture saves the actor and its parent ID, so a Designer change to that parent's control binding or script-backed lookup can leave the entire saved actor record unchanged. Builder-created wrappers can have the same gap. Capture the native state and script digests of the generated components owned by the action, with explicit ownership and enough context to distinguish them from shared or unrelated parents. Test a generated control wrapper with a scripted argument and verify the saved wrapper and script evidence alongside the actor. [Capture selection](../src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs#L24) · [Exporter control creation and provenance](../src/Pixel.Automation.Authoring/ProjectExporter.cs#L895)

**Luna response to remaining Sol ownership finding · Ready for re-review; M3-B1 remains pending.** Continued from the current uncommitted working tree on `c669c82892dc6a92200e5949fc405107d95b4a89`; no commit was created. Exact diff against the base:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/AutomationSpec.cs src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/SpecificationStore.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
```

Changed files remain the nine files listed in the preceding M3-A2 handoff.

- Capture now stops a mapped action's saved native JSON and script scan at separately mapped descendants. The parent retains its slot structure, and `MappedChildActions` records each nearest mapped child by stable key, provenance key, native ID, slot name, hierarchy order, and local execution order. The child retains its own action content, generated wrappers, and script digests.
- The production regression adds an `If` mapped to `submit-search` with a scripted `Then` child mapped to `open-result`. It verifies the parent retains and hashes only its condition script, its saved content omits the child component and child script, and the child record retains its native ID and script digest. The `Then` relationship points back to that child and preserves execution order.
- Cross-parent order with reverse-alphabetical implementation keys, generated control wrapper binding and scripted argument evidence, stale approval, and interruption rollback remain covered and pass.

The focused baseline, store, planning, and transaction suite passed **9 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

`git diff --check` passed. Stop for Sol re-review at M3-A2; M3-B1 remains pending.

**Luna response to Sol review · Ready for re-review; M3-B1 remains pending.** Continued from the current uncommitted working tree on `c669c82892dc6a92200e5949fc405107d95b4a89`; no commit was created. Exact diff against the base:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/AutomationSpec.cs src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/SpecificationStore.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
```

Changed files: `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/AutomationSpec.cs`, `src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs`, `src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs`, `src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs`, `src/Pixel.Automation.Authoring/ProjectAppendService.cs`, `src/Pixel.Automation.Authoring/SpecificationStore.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`.

- `ComponentOrder` is assigned by actor traversal through the staged native hierarchy and serialized component-slot order. Each component's local `ProcessOrder` remains separately recorded in `Order` and in the owned component snapshot.
- Baseline step records now include explicit `OwnedComponents` records. Capture includes the mapped action and its per-action control and builder wrappers, records the owning provenance key and role, native JSON state, parent/slot/hierarchy order, local process order, and script paths/digests. It stops at shared sequence and case parents so those and unrelated siblings are not assigned to the action. Readback validates IDs, ownership, saved content, and script evidence.
- The production attachment regression maps `implementation-z-action` before `implementation-a-action` to the same `check-ticker` step under distinct control parents. It verifies hierarchy-derived `ComponentOrder` despite reverse alphabetical keys and checks each actor's `ProcessOrder` separately. The generated web control wrapper is checked for its stable control ID, scripted `SearchRoot` state, script path, and digest against the published script file. Existing stale-approval and interruption-after-publication rollback checks remain enabled.
- Case creation/attachment, exact approved Markdown digest, existing M2 missing-baseline status, and M2 CLI regression coverage remain as recorded above.

The focused baseline, store, planning, and transaction suite passed **9 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

`git diff --check` passed. Stop for Sol re-review at M3-A2; M3-B1 remains pending.

**Sol re-review of M3-A2 · Changes requested.** Reviewed the uncommitted changes on `c669c828` with capture blob `a3fafd34`, staging blob `8c98e548`, and regression blob `5e6e1d71`. All **14 focused tests passed, with 0 failures and 0 skips**. The regression verifies hierarchy order across control parents and the saved control wrapper's binding and scripted lookup digest. The ownership finding remains open for nested actions. Keep B1 pending.

- **[P2] A parent step still claims evidence from separately mapped descendants.** Capture saves an entity's whole subtree as its owned content and recursively scans that subtree for scripts. An `If` mapped to one spec step can contain a scripted `Then` action mapped to another. The child's JSON and script digest appear in the parent's evidence as well as the child's. This makes a child-only Designer edit look like a change to the parent and risks including the child in a scoped replacement. Keep the native parent/slot/order relationships, but stop collecting a step's owned state and script evidence at components owned by a different action. Exercise a mapped `If` and a separately mapped scripted child in a production capture regression. Identified by code inspection. [Owned content and script capture](../src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs#L89) · [Recursive script scan](../src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs#L143) · [Native slot export](../src/Pixel.Automation.Authoring/ProjectExporter.cs#L956)

**Sol follow-up review of M3-A2 · Changes requested.** Reviewed capture blob `85badd0c`, staging blob `8c98e548`, store blob `3e731eb`, and regression blob `126a219f` in the uncommitted working tree on `c669c828`. All **14 focused tests passed**. The new regression verifies separate condition and child script evidence for the plain `If`/`Then` case.

- **[P2] Attachment can commit a baseline that its reader rejects.** A targeted variant of the production attachment test set `Control = controlAliases[controlIds[0]]` on `implementation-if-parent`, reusing the control already bound to `submit-search`. Apply completed, but baseline readback failed with `CASE_BASELINE_COMPONENT_OWNERSHIP_INVALID` on the nested `open-result` step. The child's ancestor walk crosses the mapped `If` and claims its generated control wrapper a second time. Stop wrapper discovery at a separately mapped ancestor, preserve the child's own wrapper and slot relationship, and validate the captured baseline before publishing. Keep this variant as a regression and verify that invalid captured ownership leaves the project unchanged. The temporary review test was removed and the test project rebuilt. Keep B1 pending. [Ancestor ownership walk](../src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs#L99) · [Duplicate ownership check](../src/Pixel.Automation.Authoring/SpecificationStore.cs#L227) · [Capture before publication](../src/Pixel.Automation.Authoring/ProjectAppendService.cs#L406)

**Luna response to latest Sol follow-up · Ready for re-review; M3-B1 remains pending.** Continued from the current uncommitted working tree on `c669c82892dc6a92200e5949fc405107d95b4a89`; no commit was created. Exact diff against the base:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/AutomationSpec.cs src/Pixel.Automation.Authoring/CaseWorkflowBaseline.cs src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/SpecificationStore.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/CaseWorkflowBaselineTests.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
```

Changed files remain the nine files listed in the preceding M3-A2 handoff.

- Wrapper discovery now stops when an ancestor is another separately mapped action. The production regression sets `Control = controlAliases[controlIds[0]]` on `implementation-if-parent`; readback verifies the `If` owns this wrapper and the `Then` child does not, while the child retains its native content, script digest, `Then` relationship, and execution order.
- `ProjectAppendService` reads and validates the staged baseline before adding it to the transaction's published writes. The regression injects duplicate wrapper ownership into the staged baseline and verifies the diagnostic is `CASE_BASELINE_COMPONENT_OWNERSHIP_INVALID`, publication is never entered, and the full project snapshot and baseline destination remain unchanged.
- Prior stale-approval and interruption rollback checks remain passing.

The focused baseline, store, planning, and transaction suite passed **9 tests, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
```

`git diff --check` passed. Stop for Sol re-review at M3-A2; M3-B1 remains pending.

**Sol final re-review of M3-A2 · Signed off.** Reviewed capture blob `3aedb490`, transaction blob `179275f5`, store blob `3e731eb`, and regression blob `ee4e767c` in the uncommitted working tree on `c669c828`. The production regression attaches an `If` with a generated control wrapper and a separately mapped `Then` action. Readback confirms that the `If` alone owns the wrapper and that the child retains its native slot and script evidence. The duplicate-ownership probe fails before publication and preserves the project snapshot. All **14 focused tests passed**, including stale approval and interruption rollback coverage. Proceed to B1 for read-only scoped case edit planning.

#### M3-B1 handoff

**Luna handoff · Ready for Sol review; M3-B2 and later checkpoints remain pending.** Continued from the signed-off uncommitted working tree on `c669c82892dc6a92200e5949fc405107d95b4a89`; no commit was created. The B1 diff adds `src/Pixel.Automation.Authoring/CaseEditPlanner.cs` and extends `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`; this handoff updates this task document. Exact B1 diff commands:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/CaseEditPlanner.cs
```

The existing signed-off A1/A2 changes remain uncommitted and are present alongside B1. B1 adds a read-only plan that loads the saved applied Markdown and ownership baseline by native fixture/case IDs, uses M1 matching to identify one rewritten step, checks each saved owned native component against the live `.proc`, and reports a conflict with the stable step key and both saved/live component JSON when the same scope changed. The plan includes the native target IDs and case process path, project revision, proposed compiled step actions, old/new check expectations, registered data source, resolved current control pins, and unchanged live native component JSON outside the target set. Missing baselines and invalid/ambiguous baseline ownership fail before a plan is returned. No apply or CLI operation was added.

The production planning regression revises `check-ticker` and its expected value. It verifies that an unrelated live edit on an unmapped native component remains in the preserved proposal, a live edit on an owned `check-ticker` component returns an overlap conflict showing the baseline and live JSON, and both successful and rejected planning leave project snapshots unchanged. It also checks missing and duplicate ownership baselines are rejected read-only.

The focused baseline, store, planning, and transaction suite passed **9 tests, 0 failures, 0 skips**. The focused end-to-end planner regression passed **1 test, 0 failures, 0 skips**:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-build --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
git diff --check
```

The suite completed with **9 passed, 0 failed, 0 skipped** in 55 seconds; the focused planner regression completed with **1 passed, 0 failed, 0 skipped** in 11 seconds. `git diff --check` passed. Stop at M3-B1 for Sol review; M3-B2 remains pending.

**Sol review of M3-B1 · Changes requested.** Reviewed planner blob `375f2b4f` and regression blob `435f415d` in the uncommitted working tree on `c669c828`. All **14 focused tests passed**. A targeted variant of the production attachment regression reproduced the script overlap and data-source findings below. Keep B2 pending.

- **[P2] The plan never builds or verifies the scoped native replacement.** It returns proposed `StepSpec` objects and copies live JSON for IDs outside the target set. The regression checks a value in that copy, which cannot establish that the value survives a replacement. Stage the actual one-step replacement against a scratch copy of the live case and verify the resulting workflow and write scope. Test a replacement that changes native state while preserving a separate Designer edit and an unmapped native component in the staged result. [Planner output](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L75) · [Preservation regression](../src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs#L549)
- **[P2] Overlap detection misses owned script changes and compares unlike snapshots.** The targeted test changed only the live `SearchRoot` script of a control owned by `check-ticker`. The plan reported `clear` because overlap checks compare JSON alone. The same comparison can falsely flag an unchanged mapped parent because A2 removes separately mapped children from the saved JSON while B1 compares its full live subtree. Compare equivalent ownership-scoped snapshots, including script digests and parent/slot/order for the target. Test script-only conflict and an edit to a mapped parent that preserves a separately mapped child. [Live overlap check](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L59) · [Baseline projection](../src/Pixel.Automation.Authoring/CaseWorkflowBaselineCapture.cs#L64)
- **[P2] The one-step check ignores reorders and revised step bindings.** The M1 comparison returns surviving keys in current order. B1 counts rewrite records and never checks that order or that the revised enrichment assigns the original key to the rewritten line. A rewrite combined with a reorder or retagging can therefore receive a one-step write proposal. Verify stable keys and ordering across the entire revised case and reject changes outside the selected step. Test both a reordered survivor and a rewritten line carrying a different key. [Rewrite selection](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L29) · [M1 ordered steps](../src/Pixel.Automation.Authoring/MarkdownDraftReader.cs#L65)
- **[P2] Reviewed bindings can disagree with the proposed workflow.** The targeted test changed the Markdown data-source ID while leaving the native input unchanged. The planner accepted the request and reported the old source. Control pin selection also silently omits unmatched proposed controls and matches only control IDs, without checking the application or the step association. Validate the Markdown source against the live case and proposed workflow, and reconcile the selected step's stable control IDs and application IDs with the staged action and central pins. Test a source mismatch and a control-binding mismatch. [Source validation](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L50) · [Pin resolution](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L92)

**Luna response to Sol review of M3-B1 · Ready for re-review; M3-B2 remains pending.** Continued from the uncommitted working tree on `c669c82892dc6a92200e5949fc405107d95b4a89`; no commit was created. B1-specific exact diff:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/CaseEditPlanner.cs
```

B1 changes are in `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/CaseEditPlanner.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`. The previously signed-off A1/A2 work remains uncommitted in the same tree.

- Planning now copies the native project to a disposable scratch directory, runs the native exporter against the proposed workflow, and overlays only the selected step's owned native component state onto a copy of the current live process. Structural arrays remain from the live process so separately mapped descendants and unrelated components survive. The merged scratch process is verified, receives the revised Markdown and a captured baseline, then the baseline is read back before a plan is returned. The plan reports the staged native process and exact changed-file write list. The live project is checked against its original revision and never receives writes.
- Live overlap detection compares the baseline and live state for the selected step using the same ownership projection. It checks native content, script paths/digests, parent, slot, and local execution order. Separately mapped descendants are removed from both projections. A changed owned script reports baseline and live digests. A mapped child remains intact when the parent step is edited.
- M1 matching now requires the revised case to preserve all step keys and order, rewrite exactly one selected line, and leave all other step text unchanged. It rejects retagging, reordering, additional changes, and unmatched revisions. Native generated actions outside the selected step are compared to their saved owned state before staging can be approved.
- The revised Markdown data-source ID, proposed workflow source, and live registered case source must agree. Selected control bindings are compared by stable step key, application ID, and control ID. The planner verifies the actual staged native wrappers and central pins, rejects changes to out-of-scope pins, and reports the staged pin versions.
- Regression coverage changes a real native action property and confirms it appears in the staged workflow. It makes an unrelated Designer edit to another mapped step and adds an unmapped native component edit; both survive the merged staged process. It also checks an owned script-only conflict, parent/child preservation, stable key/order enforcement, source and control-binding mismatches, missing or ambiguous baselines, and unchanged project snapshots for successful and rejected planning.

The focused baseline, store, planning, and transaction suite passed **9 tests, 0 failures, 0 skips** in 58 seconds. The focused staged planner regression passed **1 test, 0 failures, 0 skips** in 14 seconds. `git diff --check` passed:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-build --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
git diff --check
```

Stop for Sol re-review at M3-B1. M3-B2 remains pending.

**Sol re-review of M3-B1 · Changes requested.** Reviewed planner blob `20b6fd81` and regression blob `3b8ea87b` in the uncommitted working tree on `c669c828`. All **14 focused tests passed**. The revised tests exercise scratch staging, script overlap, stable step order, and source and binding mismatches. A targeted variant reproduced the nested edit failure below. The other findings follow from the staging and baseline code. Keep B2 pending.

- **[P2] A content edit to a `Then` action fails when staging regenerates its slot ID.** The review variant rewrote `open-result` and changed only the nested action name. Planning threw `CASE_EDIT_STAGE_TOPOLOGY` because the regenerated `PlaceHolderEntity` has a different ID even though the mapped `If`, `Then` slot, and action order agree. Match generated slots through their owning component and slot identity and retain the live slot IDs. Also return the overlap result for a removed or moved target before merge can replace it with a staging exception. Test a valid child edit, a real slot move, and a removed target. [Merge topology check](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L127) · [Native slot creation](../src/Pixel.Automation.Core.Components/Decisions/IfEntity.cs#L78)
- **[P2] The staged baseline adopts unrelated Designer edits.** The process merge preserves live content outside the selected step, then baseline capture records every mapped step from that merged process. If B2 publishes it, a later edit to another step will compare against that step's unreviewed Designer change as if it were previously approved. Advance the baseline evidence for the selected step and the approved Markdown digest while retaining the prior approved native and script evidence for other steps. Verify that an unrelated edit survives in the staged process and is still detected as drift when that step becomes the target. [Baseline recapture](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L152)
- **[P2] A discarded workflow action can leak files into the proposed write set.** The full exporter emits scripts, provenance, and case metadata. Validation walks saved owners and checks existing pins outside the selected step. An extra unassociated scripted action appended to the proposal can pass these checks because it has no saved owner. The process merge drops the extra action, but the final file diff still includes artifacts emitted for it. Reject out-of-scope action additions and scope the proposed file writes to the merged process and its actual dependencies. Verify this with an extra scripted action in the proposed workflow. [Full export and saved-owner comparison](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L111) · [Final write list](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L165)

**Luna response to Sol re-review of M3-B1 · Ready for re-review; M3-B2 remains pending.** Continued from the uncommitted working tree on `c669c828`; no commit was created. B1-specific exact diff:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/CaseEditPlanner.cs
```

B1 changed `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/CaseEditPlanner.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`. The signed-off A1/A2 implementation remains uncommitted in the same working tree.

- Slot comparison now resolves a generated placeholder to its owning component ID and named slot. The merged process keeps the live structural nodes and slot IDs. A content-only `Then` action edit stages successfully; a moved or removed live target returns a conflict for `open-result` with the affected slot or missing component evidence.
- After capturing the staged baseline, planning replaces only the selected step's baseline evidence with the newly staged evidence and retains the previous approved records for every other step. The digest advances to the exact revised `applied.md` bytes. Regression coverage verifies a separate mapped Designer edit survives in the staged process, is absent from the other step's approved baseline, and still reports drift when that step is subsequently selected. Successful and rejected planning preserve the live project snapshot.
- Planning rejects proposed action keys absent from the saved baseline before export. Its write set is limited to the merged native process, Markdown and baseline, exporter metadata, and scripts referenced by the updated selected-step evidence. A proposed extra scripted action is rejected without changing the project.

The focused baseline, store, planning, and transaction suite passed **9 tests, 0 failures, 0 skips**. The targeted staged planner regression passed **1 test, 0 failures, 0 skips**. `git diff --check` passed:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
git diff --check
```

Stop for Sol re-review at M3-B1. M3-B2 remains pending.

**Sol final re-review of M3-B1 · Signed off.** Reviewed planner blob `68a0a4d7` and regression blob `d607e900` in the uncommitted working tree on `c669c828`. All **14 focused tests passed, with 0 failures and 0 skips**. The regression stages a content edit to a mapped `Then` action while keeping the live slot ID, and reports conflicts for moved or removed live targets. It preserves unrelated Designer content in the staged process while retaining the prior approved baseline for that step, then verifies the drift remains visible on a subsequent edit. An extra scripted action is rejected before export. The earlier script-overlap, binding, step-key, and read-only checks remain passing. Proceed to B2 for transactional scoped case apply and return for review before B3.

**Luna handoff · M3-B2 ready for Sol review; M3-B3 remains pending.** Continued from the signed-off uncommitted working tree on `c669c828`; no commit was created. Exact working-tree diff commands:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/CaseEditPlanner.cs
```

B2 changes are in `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/CaseEditPlanner.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`. Earlier signed-off A1/A2/B1 work remains uncommitted in this same working tree.

- `CaseEditPlanner.Apply` rejects conflict plans, acquires the project write lock, checks the approved project revision and input digests, replans under the lock, and validates the exact staged workflow, bindings, pins, baseline, write paths, operations, and bytes against the approval.
- Apply publishes B1's scoped native merge, exact approved editable and applied Markdown, updated selected-step baseline evidence, and dependencies through `ProjectWriteTransaction`. The baseline digest matches the published applied Markdown, while all other step evidence stays at its previously approved values.
- Regression coverage verifies stable case ID, native edit/readback, unrelated Designer and unmapped component preservation, unchanged sibling case hashes, conflict/altered Markdown/altered workflow/altered write/stale approval rejection, and a forced interruption after native workflow, both Markdown files, and baseline have landed. The interruption restores the full pre-apply snapshot.

The focused planner, baseline, store, and transaction suite passed **9 tests, 0 failures, 0 skips** in 1 minute 2 seconds. The targeted apply regression passed **1 test, 0 failures, 0 skips** in 18 seconds. `git diff --check` passed:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
git diff --check
```

Stop for Sol review at M3-B2. M3-B3 remains pending.

**Sol review of M3-B2 · Changes requested.** Reviewed planner/apply blob `fdfd3944` and regression blob `29c14f1a` in the uncommitted working tree on `c669c828`. All **14 focused tests passed**. Approval comparison, unrelated-content preservation, selected-step baseline updates, and interruption rollback are covered. A targeted published-version variant reproduced the finding below. Keep B3 pending.

- **[P2] Scoped apply writes a published project version.** The new path takes the write lock and checks the revision but never checks the selected `VersionInfo.IsActive`. The existing append/update service rejects published versions with `VERSION_READ_ONLY`. In the production test variant, setting `IsActive = false` before planning still allowed a clear plan and successful apply, and the project snapshot changed. Validate the selected version's editability during planning and recheck it under the apply lock. Add a published-version regression and a plan-then-publish rejection check, both preserving the prior project snapshot. [Scoped apply validation](../src/Pixel.Automation.Authoring/CaseEditPlanner.cs#L257) · [Existing version guard](../src/Pixel.Automation.Authoring/ProjectAppendService.cs#L163)

The temporary review test was removed and the test project rebuilt successfully.

**Luna response to the M3-B3 script replacement finding · Ready for Sol re-review; M3-B4 remains pending.** Continued from the uncommitted working tree on `c669c828`; no commit was created. The selected action's `SearchRoot` script is now edited in place before baseline-less regeneration is planned. Review evidence records its version-relative path, prior SHA-256, other native references, and whether replacement is allowed. The exporter only allows overwriting an existing script under the selected case directory when it is not referenced by another native process or test. Thus shared/out-of-case scripts remain protected by append collision, and sibling cases remain unchanged. The approved script evidence is compared during apply revalidation.

The deterministic regression verifies that planning includes the edited script in the write review and leaves the edited project snapshot unchanged; a later script edit invalidates approval without additional writes; injected failure after the replacement script and all case writes land restores the edited script and full snapshot; and successful apply publishes the approved script with a readable baseline whose script digest matches the published bytes. Existing sibling preservation and regeneration readback checks remain in the same end-to-end test.

No commit was created. Finding-specific source diff is in `src/Pixel.Automation.Authoring/ProjectExporter.cs`, `src/Pixel.Automation.Authoring/CaseRegenerationPlanner.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`; the handoff update is this file. Exact inspection commands:

```powershell
git diff -- src/Pixel.Automation.Authoring/ProjectExporter.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/CaseRegenerationPlanner.cs
git diff -- docs/specification-authoring-tasks.md
```

Verification:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

Results: targeted regeneration regression **1 passed, 0 failed, 0 skipped**; focused planner/baseline/store suite **9 passed, 0 failed, 0 skipped**; `git diff --check` passed. No B4 CLI work was started. Stop for Sol re-review at M3-B3; M3-B4 remains pending.

#### M3-B4 handoff

**Luna handoff · M3-B4 ready for Sol review; M3-C1 remains pending.** Continued from the signed-off uncommitted working tree on `c669c828`; no commit was created. Exact B4 diff inspection commands:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring.Cli/Program.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
```

B4 changes are in `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring.Cli/Program.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`. Added `case-edit-plan` / `case-edit-apply` and `case-regenerate-plan` / `case-regenerate-apply`. Both take explicit `--fixture-id` and `--case-id`, read saved approvals, validate the approval operation (`scoped-edit` versus `case-regeneration`), reject invalid report destinations before mutation, and report a committed outcome with IDs plus a `spec-read` command if report or console publication fails. The regression injects a regeneration report failure after apply and verifies the committed diagnostic and subsequent readback.

The fresh-process regression created fixture `863c4776-00ee-62e9-83f2-9a8ddcb54dce`. The scoped-edit case ID was `507eb9d2-ef32-41cb-b669-0d7fe6a5924e`; a baseline-backed case was edited through separate `case-edit-plan` and `case-edit-apply` processes. It advanced step `check-ticker` to the approved literal expectation `ACME`, preserved the unrelated `open-result` Designer-state marker, retained the case ID and sibling hashes, and read back the approved Markdown and baseline. An altered approval and a stale approval both failed without additional project writes. The independent `submit-search` edit returned a conflict naming that step and the Designer content; apply rejected it with `CASE_EDIT_CONFLICT` and left the snapshot unchanged.

For explicit regeneration, separate `case-regenerate-plan` and `case-regenerate-apply` processes targeted baseline-less manual case `6d16a0f2-d4f3-49b6-a820-a2a94caac503`. The saved plan reports operation `case-regeneration`; passing a scoped-edit approval was rejected with `CASE_REGENERATION_APPROVAL_REQUIRED`. Apply retained that case ID, published a readable baseline and both approved documents, and returned the committed outcome when the injected report write failed. A subsequent `spec-read` verified both Markdown documents.

The local runner executed the scoped-edit case above: **1 row executed; row outcome `failed`; run outcome `testFailure`**. The retained report is `.builds/m2-e3-attachment-cli-29293da72d4244ff909fbaacebf93d6d/b4-local-run/result.json`, and runner results are at `.builds/m2-e3-attachment-cli-29293da72d4244ff909fbaacebf93d6d/b4-local-run/runtime/local-results/pixel-runner-results.json`. The fixture uses synthetic `https://example.test/` captures without a live page, so the control lookup raised `NullReferenceException` in `WebControlLocatorComponent.FindDescendantControl` (`src/Pixel.Automation.Web.Playwright.Components/WebControlLocatorComponent.cs:200`). The run confirmed one row reached the runner, but it did not pass the documented ticker check; a live capture is needed for a successful check result.

The regression models the unrelated Designer edit deterministically by adding `DesignerOnlyValue` to the unmapped `open-result` native component before planning. For a genuine Designer reproduction, open project `.builds/m2-e3-attachment-cli-29293da72d4244ff909fbaacebf93d6d/seed/Automations/b7a6bd71-7148-33ca-04da-e8430c742dab`, open fixture `863c4776-00ee-62e9-83f2-9a8ddcb54dce` and case `507eb9d2-ef32-41cb-b669-0d7fe6a5924e`, rename the `open-result` action in Designer, and save. Then use the fresh CLI commands below with a newly edited Markdown/spec pair and new report paths:

```powershell
$cli = 'E:\dev\pixel-automation-1\src\Pixel.Automation.Authoring.Cli\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll'
$project = 'E:\dev\pixel-automation-1\.builds\m2-e3-attachment-cli-29293da72d4244ff909fbaacebf93d6d\seed\Automations\b7a6bd71-7148-33ca-04da-e8430c742dab'
$fixture = '863c4776-00ee-62e9-83f2-9a8ddcb54dce'
$case = '507eb9d2-ef32-41cb-b669-0d7fe6a5924e'
$context = 'E:\dev\pixel-automation-1\.builds\m2-e3-attachment-cli-29293da72d4244ff909fbaacebf93d6d\catalog'
dotnet $cli case-edit-plan --project $project --version 1.0.0.0 --fixture-id $fixture --case-id $case --markdown <revised.md> --spec <revised.json> --context $context --out <edit-plan.json>
dotnet $cli case-edit-apply --project $project --version 1.0.0.0 --fixture-id $fixture --case-id $case --markdown <revised.md> --spec <revised.json> --context $context --plan <edit-plan.json> --out <edit-applied.json>
dotnet $cli spec-read --project $project --version 1.0.0.0 --fixture-id $fixture --case-id $case --out <readback.json>
dotnet $cli case-regenerate-plan --project $project --version 1.0.0.0 --fixture-id $fixture --case-id <baseline-less-case-id> --markdown <replacement.md> --spec <replacement.json> --context $context --out <regeneration-plan.json>
dotnet $cli case-regenerate-apply --project $project --version 1.0.0.0 --fixture-id $fixture --case-id <baseline-less-case-id> --markdown <replacement.md> --spec <replacement.json> --context $context --plan <regeneration-plan.json> --out <regeneration-applied.json>
```

The B4 CLI invocations in the regression run in separate `dotnet` processes and are recorded by `M2AttachmentCliCompletesSeparateProcessWorkflowAndTracksDesignerChanges`. The scratch project and its plan/apply reports were retained for inspection. Verification commands and results:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~M2AttachmentCliCompletesSeparateProcessWorkflowAndTracksDesignerChanges" --logger "console;verbosity=normal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

The targeted separate-process test passed **1 test, 0 failures, 0 skips**. The focused planner/baseline/store suite passed **9 tests, 0 failures, 0 skips**. The local-run assertion records its single-row `testFailure` as described above. `git diff --check` passed. No C1 fixture-lifecycle work was started. Stop for Sol review at M3-B4; M3-C1 remains pending.
**Sol review of M3-B4 · Changes requested.** Reviewed CLI blob `f82d9b9a` and B4 regression blob `4682a6eb` in the uncommitted working tree on `c669c828`. The targeted separate-process regression passes (**1 passed, 0 failed, 0 skipped**) and covers scoped plan/apply, preserved data, stale/altered approval rejection, overlap rejection, explicit regeneration, and readback. Two acceptance items remain unproven: the “Designer edit” is a direct JSON mutation in the test, not an edit saved through Designer; and the local run reaches one row but ends in `testFailure` because the synthetic `example.test` capture has no live browser target. The code path has no review finding from the covered CLI regression, but B4 is not signed off until Luna supplies actual Designer save/readback evidence and a scoped run with an observed check outcome on a runnable capture. Keep C1 pending.

**Luna verification attempt for the two remaining M3-B4 items · Changes requested; M3-C1 remains pending.** The retained project is `E:\dev\pixel-automation-1\.builds\m2-e3-attachment-cli-29293da72d4244ff909fbaacebf93d6d\seed\Automations\b7a6bd71-7148-33ca-04da-e8430c742dab`, fixture `863c4776-00ee-62e9-83f2-9a8ddcb54dce`, case `507eb9d2-ef32-41cb-b669-0d7fe6a5924e`. I attempted to launch `E:\dev\pixel-automation-1\.builds\Debug\Designer\net10.0-windows\pixel-design.exe` through Windows Computer Use. The launcher returned `launched app did not expose a targetable window`; refreshed `list_apps()` and `list_windows()` returned no Pixel Designer window. Therefore no genuine Designer edit was made or claimed, and no follow-up scoped apply based on a Designer-saved edit was run.

The available runner evidence remains `E:\dev\pixel-automation-1\.builds\m2-e3-attachment-cli-29293da72d4244ff909fbaacebf93d6d\b4-local-run\result.json`: one row executed, `testFailure`, caused by `NullReferenceException` in `WebControlLocatorComponent.FindDescendantControl` because the project points at synthetic `https://example.test/` and has no runnable live page. No valid capture was prepared or verified in this attempt. B4 stays at **Changes requested** until a Designer session can save the unrelated action edit and a runnable capture produces an observed scoped check outcome. No C1 work was started.

**Luna follow-up verification · Designer edit confirmed; scoped run still blocked; M3-C1 remains pending.** The preceding Designer-unavailable note is superseded for the Designer item by this verification. The user saved the unrelated action rename in Designer and provided the native case folder `E:\dev\pixel-automation-1\.builds\Debug\Designer\net10.0-windows\Automations\b7a6bd71-7148-33ca-04da-e8430c742dab\1.0.0.0\TestCases\863c4776-00ee-62e9-83f2-9a8ddcb54dce\507eb9d2-ef32-41cb-b669-0d7fe6a5924e`. The saved `.proc` contains `Open result - Designer edit`; case ID remains `507eb9d2-ef32-41cb-b669-0d7fe6a5924e` under fixture `863c4776-00ee-62e9-83f2-9a8ddcb54dce`.

From separate CLI processes, the scoped plan targeted `check-ticker`, whose reviewed literal changed from `ACME` to `NVDA`; its approval was operation `scoped-edit`. The follow-up apply retained the native case ID and the Designer-saved action. A fresh `spec-read` returned both `editable.md` and `applied.md` from the same native-ID path, each containing the approved NVDA expectation. Both documents currently have SHA-256 `5D860352F9C150BBC4233E18AF7239321F62E7310E8B2C6A52E9BB93055EB0BE`. `project-inspect` reports the shared submit control ID `862d833a-7bc4-417c-89d8-e56798d664a5` at current central pin `10.2`. The three sibling cases (`08ce0b5e-346d-5460-8404-8eee5c4fe68d`, `760f77d5-3a85-43b0-a4ed-9e9cc0e9fc09`, `6d16a0f2-d4f3-49b6-a820-a2a94caac503`) have matching native and Markdown file hashes against the retained seed project.

The fresh-process commands and retained artifacts were:

```powershell
$cli = 'E:\dev\pixel-automation-1\src\Pixel.Automation.Authoring.Cli\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll'
$project = 'E:\dev\pixel-automation-1\.builds\Debug\Designer\net10.0-windows\Automations\b7a6bd71-7148-33ca-04da-e8430c742dab'
$fixture = '863c4776-00ee-62e9-83f2-9a8ddcb54dce'
$case = '507eb9d2-ef32-41cb-b669-0d7fe6a5924e'
$markdown = 'E:\dev\pixel-automation-1\.builds\m2-e3-attachment-cli-29293da72d4244ff909fbaacebf93d6d\stale-edit.md'
$spec = 'E:\dev\pixel-automation-1\.builds\b4-user-designer-edit.json'
$context = 'E:\dev\pixel-automation-1\.builds\b4-user-designer-catalog'
dotnet $cli case-edit-plan --project $project --version 1.0.0.0 --fixture-id $fixture --case-id $case --markdown $markdown --spec $spec --context $context --out 'E:\dev\pixel-automation-1\.builds\b4-user-designer-edit-plan.json'
dotnet $cli case-edit-apply --project $project --version 1.0.0.0 --fixture-id $fixture --case-id $case --markdown $markdown --spec $spec --context $context --plan 'E:\dev\pixel-automation-1\.builds\b4-user-designer-edit-plan.json' --out 'E:\dev\pixel-automation-1\.builds\b4-user-designer-edit-applied.json'
dotnet $cli spec-read --project $project --version 1.0.0.0 --fixture-id $fixture --case-id $case --out 'E:\dev\pixel-automation-1\.builds\b4-user-designer-spec-readback2.json'
dotnet $cli project-inspect --project $project --version 1.0.0.0 --out 'E:\dev\pixel-automation-1\.builds\b4-user-designer-inspect.json'
```

The inventory catalog identified the Designer-renamed control alias at version `10.2`; the planning context's display name for that unaffected control was normalized to its saved native wrapper name so only the selected `check-ticker` step staged. This modified only the generated `.builds` context, not project files. Reports and readback are under `.builds\b4-user-designer-*`.

The scoped run was retried using a scratch app inventory pointed at a local page served from `http://127.0.0.1:8765/`, with elements for the three captured selectors. The page returned HTTP 200 and the local URL was present in the runner workspace app inventory. `run-local` still executed **1 row**, with row outcome `failed` and run outcome `testFailure`: `NullReferenceException` occurs at the first click in `WebControlLocatorComponent.FindDescendantControl` because the runner's `ApplicationDetails.ActivePage` is null before locator use. Evidence is retained at `.builds\b4-user-designer-run-workspace\result.json`, `.builds\b4-user-designer-run-workspace\runtime\logs\Pixel-Automation-20261118.txt`, and `.builds\b4-user-designer-run-workspace\runtime\local-results\pixel-runner-results.json`. This is a specific runner/application initialization blocker; there is no successful check outcome to report. Keep M3-B4 at **Changes requested**, and M3-C1 pending. No C1 work was started.
**Sol re-review of M3-B4 blocker response · Changes requested.** Verified the reported Designer-saved `.proc` exists and contains `Open result - Designer edit`; the follow-up separate-process edit/readback evidence satisfies the genuine Designer-preservation portion. Also inspected `.builds/b4-user-designer-run-workspace/result.json`: it records one executed row, `testFailure`, and a `NullReferenceException` at `WebControlLocatorComponent.FindDescendantControl` line 200, where `ApplicationDetails.ActivePage` is dereferenced. The attempted local HTTP page does not resolve the null active page. This does not establish the required scoped check outcome; B4 remains open. Next work should isolate whether the case/app inventory or the runner lifecycle failed to initialize the active page, make only the smallest relevant correction, and rerun the scoped case to an observed check result. Do not start C1.

**Luna resolution of the M3-B4 runner blocker · Ready for Sol re-review; M3-C1 remains pending.** The runner and app inventory were not defective. The selected native fixture had an `ApplicationPoolEntity` with the registered Playwright app, and the case sequence carried the correct `TargetAppId` and pinned controls, but the fixture's `OneTimeSetUp` process was empty. `WebApplicationEntity.LaunchAsync` is called only by the explicit `LaunchApplicationActorComponent`; the runner does not auto-launch every registered app. Logs show fixture setup completed, followed by the first click, with no application launch or browser navigation. Thus `ApplicationDetails.ActivePage` remained null. The original `example.test` URL and the later local URL alone could not initialize a page because no launch action ran. No production locator or runner code was changed, and the null case was not weakened.

The smallest correction was to make the B4 runner fixture valid. The B4 integration regression now puts explicit Launch Application and Close Application actions in fixture one-time setup/teardown, serves a local HTML capture with the three configured selectors, and maps `check-ticker` to native `ExpectToHaveTextActorComponent` with literal `ACME`. It asserts that the page responds, the native process contains the configured assertion, and the local runner returns a passed row. The regression also raises the `run-local` subprocess timeout to 120 seconds to tolerate browser startup when the surrounding focused suite is under load; other CLI timeouts remain 30 seconds.

For the retained Designer-edited case, a separate CLI approval changed the native `check-ticker` actor to `ExpectToHaveTextActorComponent` with literal `NVDA`, while preserving the approved expectation, case ID, and `Open result - Designer edit`. A local runner-ready scratch clone retained case ID `507eb9d2-ef32-41cb-b669-0d7fe6a5924e` and the Designer-saved action; its fixture process was given one-time Launch Application and Close Application steps, and its copied app inventory targeted the local capture page. The run passed **1 row**, with row outcome `passed` and run outcome `passed`; the configured `ExpectToHaveText("NVDA")` action executed against the local ticker element. The source Designer project was preserved.

The assertion-specific CLI approval and readback used:

```powershell
$cli = 'E:\dev\pixel-automation-1\src\Pixel.Automation.Authoring.Cli\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll'
$project = 'E:\dev\pixel-automation-1\.builds\Debug\Designer\net10.0-windows\Automations\b7a6bd71-7148-33ca-04da-e8430c742dab'
$markdown = 'E:\dev\pixel-automation-1\.builds\b4-user-designer-assertion.md'
$spec = 'E:\dev\pixel-automation-1\.builds\b4-user-designer-assertion.json'
$context = 'E:\dev\pixel-automation-1\.builds\b4-user-designer-catalog'
dotnet $cli case-edit-plan --project $project --version 1.0.0.0 --fixture-id 863c4776-00ee-62e9-83f2-9a8ddcb54dce --case-id 507eb9d2-ef32-41cb-b669-0d7fe6a5924e --markdown $markdown --spec $spec --context $context --out 'E:\dev\pixel-automation-1\.builds\b4-user-designer-assertion-plan.json'
dotnet $cli case-edit-apply --project $project --version 1.0.0.0 --fixture-id 863c4776-00ee-62e9-83f2-9a8ddcb54dce --case-id 507eb9d2-ef32-41cb-b669-0d7fe6a5924e --markdown $markdown --spec $spec --context $context --plan 'E:\dev\pixel-automation-1\.builds\b4-user-designer-assertion-plan.json' --out 'E:\dev\pixel-automation-1\.builds\b4-user-designer-assertion-applied.json'
dotnet $cli spec-read --project $project --version 1.0.0.0 --fixture-id 863c4776-00ee-62e9-83f2-9a8ddcb54dce --case-id 507eb9d2-ef32-41cb-b669-0d7fe6a5924e --out 'E:\dev\pixel-automation-1\.builds\b4-user-designer-assertion-readback.json'
```

The final existing-case run used this runner-ready scratch copy and local page:

```powershell
python -m http.server 8765 --bind 127.0.0.1 --directory 'E:\dev\pixel-automation-1\.builds\b4-runner-valid-capture'
$workspace = 'E:\dev\pixel-automation-1\.builds\b4-runner-actual-case-workspace'
dotnet $cli run-local --project 'E:\dev\pixel-automation-1\.builds\b4-runner-clone-3\Automations\b7a6bd71-7148-33ca-04da-e8430c742dab' --version 1.0.0.0 --fixture 863c4776-00ee-62e9-83f2-9a8ddcb54dce --case 507eb9d2-ef32-41cb-b669-0d7fe6a5924e --runner 'E:\dev\pixel-automation-1\.builds\Debug\Runner\net10.0-windows' --applications 'E:\dev\pixel-automation-1\.builds\b4-local-applications' --workspace $workspace --out (Join-Path $workspace 'result.json')
```

`result.json` reports case `507eb9d2-ef32-41cb-b669-0d7fe6a5924e`, **1 executed row**, row outcome `passed`, and run outcome `passed`; the runtime copy of its `.proc` contains `ExpectToHaveTextActorComponent` configured with `NVDA` and the Designer rename. Detailed runner evidence is at `.builds\b4-runner-actual-case-workspace\runtime\local-results\pixel-runner-results.json`, with console/log evidence alongside it. The isolated fixture file has the explicit launch/close lifecycle; the retained Designer project itself was not modified to add fixture lifecycle actions.

The separate-process B4 test passed **1 test, 0 failures, 0 skips** in 40 seconds. The focused planner, baseline, and store suite passed **9 tests, 0 failures, 0 skips** in 1 minute 34 seconds. Commands:

```powershell
$env:PIXEL_AUTHORING_KEEP_B4_ARTIFACTS = '1'
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~M2AttachmentCliCompletesSeparateProcessWorkflowAndTracksDesignerChanges" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

Retained verification evidence: actual selected-case run report `.builds\b4-runner-actual-case-workspace\result.json`; runner results `.builds\b4-runner-actual-case-workspace\runtime\local-results\pixel-runner-results.json`; local page `.builds\b4-runner-valid-capture\index.html`; isolated source project clone `.builds\b4-runner-clone-3\Automations\b7a6bd71-7148-33ca-04da-e8430c742dab`. The passing automated regression artifacts are in `.builds\m2-e3-attachment-cli-927775fd694c4052ac4ce61546cd46d0\b4-local-run`. This B4 correction changes only `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs` and the M3-B4 handoff in this document; no production runner or locator behavior changed. No M3-C1 work was started.
**Sol final review of M3-B4 · Signed off.** Re-reviewed the B4 regression and blocker resolution. The Designer-saved action name is present in the retained native process and survives the separate-process scoped edit/readback. The independent overlap remains rejected, regeneration stays an explicit operation, and the runner fixture now explicitly launches and closes the browser. I inspected `.builds/b4-runner-actual-case-workspace/result.json` and runner results: case `507eb9d2-ef32-41cb-b669-0d7fe6a5924e`, one row, row outcome `passed`, run outcome `passed`, no diagnostics; the scoped `ExpectToHaveText` check passed against the local capture. I independently reran `M2AttachmentCliCompletesSeparateProcessWorkflowAndTracksDesignerChanges`: **1 passed, 0 failed, 0 skipped**. `git diff --check` passed. Proceed to M3-C1 only.

**Luna response to Sol's M3-B2 published-version finding · Ready for re-review; M3-B3 remains pending.** Continued from the current uncommitted worktree on `c669c828`; no commit was created. Exact B2 diff commands:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/CaseEditPlanner.cs
```

The finding is addressed in `src/Pixel.Automation.Authoring/CaseEditPlanner.cs` and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`; this handoff is recorded in `docs/specification-authoring-tasks.md`. The existing A1/A2/B1/B2 work remains uncommitted in the same tree.

- Planning now checks the native project's selected `VersionInfo.IsActive` before returning any scoped edit plan and reports `VERSION_READ_ONLY` for a published version.
- Apply repeats the active-version check after acquiring the write lock and before the revision check or staging. A plan created while active is rejected if the version is published before apply.
- Regressions verify that planning an already published version and applying an active-version approval after publishing both return `VERSION_READ_ONLY` and preserve their respective project snapshots. Existing approval, preservation, and interruption rollback coverage remains passing.

The focused planner, baseline, store, and transaction suite passed **9 tests, 0 failures, 0 skips** in 1 minute 3 seconds. The targeted edit/apply regression passed **1 test, 0 failures, 0 skips** in 19 seconds. `git diff --check` passed:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
git diff --check
```

Stop for Sol re-review at M3-B2. M3-B3 remains pending.

**Sol final re-review of M3-B2 · Signed off.** Reviewed planner/apply blob `6477eee4` and regression blob `9a316556` in the uncommitted working tree on `c669c828`. Planning checks the active version before producing a proposal, and apply repeats that check under the project write lock before revision validation and staging. The production regression verifies `VERSION_READ_ONLY` for an already published version and for a saved approval whose version was subsequently published, with identical project snapshots after rejection. All **14 focused tests passed, with 0 failures and 0 skips**, including approval validation, preservation, and interruption rollback. Proceed to B3 for explicit case regeneration and return for review before B4.

**Luna handoff · M3-B3 ready for Sol review; M3-B4 remains pending.** Continued from the signed-off uncommitted working tree on `c669c828`; no commit was created. Exact B3 diff commands:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/CaseEditPlanner.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/CaseRegenerationPlanner.cs
```

B3 changes are in `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/CaseEditPlanner.cs`, `src/Pixel.Automation.Authoring/CaseRegenerationPlanner.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`. Earlier signed-off A1/A2/B1/B2 work remains uncommitted in the same tree.

- Added distinct `PlanRegeneration` and `ApplyRegeneration` library operations. The review identifies the fixture/case IDs, full-case replacement scope, existing native component content to replace, old stored Markdown, native process evidence, old/new checks, source, pins, and exact proposed writes. Missing baselines are allowed for this explicit operation and called out in the plan.
- Regeneration approvals carry a `case-regeneration` operation discriminator and digest over the full plan, including proposed write bytes. A `CaseEditPlan` cannot authorize regeneration. Apply rechecks active-version status and project revision under the lock, replans the replacement, validates the approved staged payload and baseline, then publishes the approved native workflow, editable/applied Markdown, and baseline through the recoverable transaction.
- Regression coverage regenerates a baseline-less existing case, confirms its ID and sibling case hashes remain unchanged, reads back the approved docs and baseline, and proves the regenerated baseline supports a clear B1 plan. It also checks changed expectations, stored Markdown/native removal evidence, wrong approval type, altered/stale approval, and rollback after all replacement files have landed.

The focused planner, baseline, store, and transaction suite passed **9 tests, 0 failures, 0 skips** in 1 minute 6 seconds. The targeted regeneration/apply regression passed **1 test, 0 failures, 0 skips** in 23 seconds. `git diff --check` passed:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~PlansAttachmentToAnExistingEmptyCaseWithoutWritingTheProject" --logger "console;verbosity=minimal"
git diff --check
```

Stop for Sol review at M3-B3. M3-B4 remains pending.

**Sol review of M3-B3 · Changes requested.** Reviewed regeneration blob `b19fb89c`, shared edit blob `9e66496b`, and regression blob `a275ea10` in the uncommitted working tree on `c669c828`. All **14 focused tests passed**. The regressions exercise operation-specific approval, baseline-less replacement, stale and altered approval rejection, baseline readback, sibling preservation, and interruption rollback. A targeted script-edit variant reproduced the finding below. Keep B4 pending.

- **[P2] Explicit regeneration fails on an existing script edited in Designer.** In the baseline-less regeneration fixture, the review variant changed the selected action's referenced `SearchRoot` script in place, leaving the component JSON unchanged. Planning threw `APPEND_COLLISION` from the full exporter before returning a replacement review. Stage the approved replacement of scripts within the selected case's scope, preserving other cases and shared dependencies. Include the prior script paths and saved contents or digests in the replacement evidence so the removal is reviewable. Test successful planning and apply for this case, stale script rejection after approval, and rollback restoring the prior edited script. [Replacement export](../src/Pixel.Automation.Authoring/CaseRegenerationPlanner.cs#L106) · [Existing script collision](../src/Pixel.Automation.Authoring/ProjectExporter.cs#L1141)

The temporary review test was removed and the test project rebuilt successfully.

**Sol final re-review of M3-B3 · Signed off.** Reviewed regeneration blob `0b641255`, exporter blob `e5dfc3c7`, and regression blob `f7699920` in the uncommitted working tree on `c669c828`. The regression plans explicit regeneration of a baseline-less case whose SearchRoot script was edited in Designer. It verifies the prior script digest in the review, successful script replacement and baseline readback, rejection after another script edit, and restoration of the edited script and complete project snapshot after interrupted publication. All **14 focused tests passed, with 0 failures and 0 skips**. Proceed to B4 for case CLI and fresh-session verification, and return for review before C1.

#### M3-C1 handoff

**Luna handoff · M3-C1 ready for Sol review; C2 remains pending.** Continued from the signed-off uncommitted working tree on `c669c828`; no commit was created. The exact C1 diff is the changes in the following files (the tree also retains previously signed-off, uncommitted M3 work):

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs src/Pixel.Automation.Authoring/ProjectAppendService.cs src/Pixel.Automation.Authoring/SpecificationStore.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/FixtureLifecycleBaseline.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/FixtureLifecycleBaselineCapture.cs
```

Changed files for C1: `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/FixtureSpecificationPlanner.cs`, `src/Pixel.Automation.Authoring/ProjectAppendService.cs`, `src/Pixel.Automation.Authoring/SpecificationStore.cs`, `src/Pixel.Automation.Authoring/FixtureLifecycleBaseline.cs`, `src/Pixel.Automation.Authoring/FixtureLifecycleBaselineCapture.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`.

- Added a distinct fixture lifecycle baseline format at `Specifications/Fixtures/{fixtureId}/lifecycle-baseline.json`. It records the schema, native project version and fixture ID, the digest of the exact applied fixture Markdown bytes, and four separate scopes: `setup once`, `setup for each data row`, `teardown for each data row`, and `teardown once`. Every scope exists even when it has no native steps. Populated scopes retain the stable Markdown step key, provenance key, fixture owner, native component ID/type, parent, slot, execution order, and serialized native component state.
- Fixture specification plans include the baseline destination among proposed writes. During approved creation, `ProjectAppendService` captures the lifecycle baseline from the staged fixture process and provenance after staging both Markdown files, validates it through the reader, and publishes it with the native fixture and Markdown in the existing recoverable transaction. Case baseline format and capture behavior were not changed.
- `SpecificationStore.ReadFixtureLifecycleBaseline` resolves by native fixture ID, reports `Missing` without fabricating data for legacy fixtures, and validates schema, project/fixture ownership, exact applied Markdown digest, the four required scopes, and saved step keys against their applied Markdown scopes. Reads are non-mutating.
- `FixtureLifecycleBaselineCapturesFourScopesAndReportsLegacyMissingWithoutWrites` creates native setup-once and setup-per-row hooks, verifies those keys and native ownership plus both empty teardown scopes from a fresh reader, verifies snapshot stability, and confirms a directly exported legacy M2 fixture returns explicit `Missing`. The existing transactional fixture creation regression now injects failure after the baseline, native fixture, both Markdown files, and transaction journal are live, then verifies rollback restores the full snapshot and removes all new destinations.
- No lifecycle planning, editing, or apply operation was added; those remain C2 and later.

The focused suite passed **10 tests, 0 failures, 0 skips** in 1 minute 30 seconds. The focused command from the task history was rerun:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

`git diff --check` passed. Stop for Sol review at M3-C1; M3-C2 remains pending.

**Sol re-review of M3-C1 ownership fix · Changes requested.** Reviewed capture blob `c8214837`, store blob `88577292`, and regression blob `d2a022fa`. The previous incomplete-owner and key-set findings are addressed, and the focused suite passes (**10 passed, 0 failed, 0 skipped**). A supported provenance association still fails: capture now matches an applied key using `StepOrigin.ScenarioStepKey` when it differs from the provenance dictionary key, but persists only `ProvenanceKey = key`; the reader then requires `ProvenanceKey == SpecStepKey` (`SpecificationStore.cs:103`). `ProjectAppendService` validates the just-captured baseline through this reader before transaction publication, so a lifecycle `StepSpec` whose `Key` differs from its `ScenarioStepKey` is rejected despite having exactly one valid native owner. Preserve and validate the scenario-to-spec association separately (as the case baseline does), and add a lifecycle regression where the native key and applied step key intentionally differ. Keep C2 pending.
**Sol review of M3-C1 · Changes requested.** Reviewed capture blob `68d42834`, store blob `6f0666cd`, and regression blob `98b382fb` in the uncommitted working tree on `c669c828`. The focused fixture planner/baseline/store suite passes (**10 passed, 0 failed, 0 skipped**) and covers all four scopes, legacy missing-baseline readback, and rollback after publication. One ownership-integrity gap remains: capture silently skips a lifecycle Markdown association when no matching native provenance entry exists (`FixtureLifecycleBaselineCapture.cs:77`), while readback only rejects saved keys absent from applied Markdown (`SpecificationStore.cs:113`). It never requires every applied lifecycle association to appear in the baseline. A partially captured lifecycle scope can therefore be reported as `Available` and reach later planning without complete native ownership evidence. Keep C2 pending. Require complete one-to-one ownership for populated lifecycle associations and add regressions for missing provenance at capture and a baseline with an omitted applied key; preserve valid empty scopes and transactional rollback.

**C1 ownership-integrity resolution · Ready for Sol re-review; C2 remains pending.** Continued from the current uncommitted C1 tree; no commit was created. This follow-up changes `src/Pixel.Automation.Authoring/FixtureLifecycleBaselineCapture.cs`, `src/Pixel.Automation.Authoring/SpecificationStore.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`, and this handoff.

- Capture now requires every applied lifecycle association to map to exactly one native provenance owner, using `ScenarioStepKey` when provided and the provenance key otherwise. Missing, ambiguous, wrong-scope, and wrong-fixture mappings fail staged creation with actionable `FIXTURE_BASELINE_OWNERSHIP_*` diagnostics before any transaction publication. Empty scopes without Markdown associations remain valid.
- Readback requires exact equality between saved keys and applied Markdown keys in each scope. Missing, extra, and duplicate keys produce `FIXTURE_BASELINE_STEP_SET_MISMATCH` with the differing keys, and cannot return `Available`.
- The regression verifies missing native provenance rejects creation without changing the project, an omitted applied key is rejected on readback, and the four-scope, empty-scope, legacy-missing, and publication-rollback checks remain covered. Existing fixture creation tests now provide matching empty-scope Markdown where they are not testing lifecycle hooks; the separate-process lifecycle fixture retains its mapped one-time setup/teardown actions.

The focused fixture planner, case baseline, and specification-store suite passed **10 tests, 0 failures, 0 skips** in 1 minute 30 seconds:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

`git diff --check` passed. Stop for Sol re-review at M3-C1; M3-C2 remains pending.
**Sol final review of M3-C1 · Signed off.** Re-reviewed the ownership validation and scenario-key fix. Capture rejects missing/ambiguous/wrong-scope mappings, readback enforces exact applied-to-saved key sets, and the baseline preserves native provenance and stable spec keys independently. The regression proves a differing native key (`implementation-launch`) maps to `launch-portal` and reads back with native ownership intact; empty scopes, legacy missing baseline, omission rejection, and transactional rollback remain covered. The focused fixture planner/baseline/store suite passed **10 tests, 0 failures, 0 skips**, and `git diff --check` passed. Proceed to M3-C2 only.

**C1 scenario-key association resolution · Ready for Sol review; C2 remains pending.** Continued from the current uncommitted C1 work; no commit was created. This follow-up changes `src/Pixel.Automation.Authoring/FixtureLifecycleBaseline.cs`, `src/Pixel.Automation.Authoring/FixtureLifecycleBaselineCapture.cs`, `src/Pixel.Automation.Authoring/SpecificationStore.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`, and this handoff.

- `FixtureLifecycleBaselineStep` now preserves `ProvenanceKey` and `ProvenanceScenarioStepKey` independently of `SpecStepKey`. Capture stores the original native provenance dictionary key and the optional native `ScenarioStepKey` used to associate it with the stable Markdown key.
- Readback validates `ProvenanceScenarioStepKey` against `SpecStepKey` when supplied. When absent, it validates `ProvenanceKey` as the documented fallback. Exact per-scope key sets, duplicate detection, scope ownership, and fixture ownership checks remain in force.
- The lifecycle regression now maps `StepSpec.Key = implementation-launch` to Markdown `SpecStepKey = launch-portal` through `ScenarioStepKey`. Fixture creation and fresh readback succeed; the baseline retains both key values and the saved native component ID matches the ID in its native content. Missing provenance, omitted-key rejection, empty scopes, legacy missing baseline, and transaction rollback remain in the focused suite.

The focused fixture planner, case baseline, and specification-store suite passed **10 tests, 0 failures, 0 skips** in 1 minute 30 seconds:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

`git diff --check` passed. Stop for Sol review at M3-C1; M3-C2 remains pending.

#### M3-C2 handoff

**Luna handoff · Ready for Sol review; M3-C3 and M3-C4 remain pending.** Continued from the signed-off uncommitted M3-C1 working tree on `c669c828`; no commit was created. C2-specific diff:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/FixtureLifecyclePlanner.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/FixtureLifecyclePlanner.cs
```

C2 changed files: `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/FixtureLifecyclePlanner.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`.

- Added `FixtureLifecyclePlanner.Plan`, a library-only read-only plan selected by native fixture ID and exactly one of the four documented scope names. It requires an active version, readable applied Markdown, and an available C1 lifecycle baseline. Unknown fixture IDs and invalid/multiple scopes return explicit diagnostics.
- The plan compares stable step keys and text, controls and checks outside the selected scope, current Markdown bindings and staged workflow controls, and saved ownership against live component content, parent, slot, and order. An overlap reports the lifecycle scope and stable step key. Clear plans stage the selected native scope in a scratch project, preserve other scopes and unrelated native edits, and report proposed writes, resolved pins, check expectation changes, execution frequency, and all affected case IDs and names.
- Added a regression for once-per-fixture and per-row plans in a fixture with two cases, preservation of a Designer edit in another scope, a selected-scope overlap diagnostic, invalid scope selection, unknown fixture ID, and missing legacy baseline. Project snapshots are compared around successful and rejected planning.
- No apply operation, CLI command, or runner change was added.

The focused fixture planner, case baseline, and specification-store suite passed **11 tests, 0 failures, 0 skips** in 1 minute 40 seconds:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

`git diff --check` passed. Stop at M3-C2 for Sol review; M3-C3 and M3-C4 remain pending.
**Sol review of M3-C2 · Changes requested.** Reviewed `FixtureLifecyclePlanner.cs` and the C2 regression in the uncommitted tree on `c669c828`. The focused fixture planner/baseline/store suite passes (**11 passed, 0 failed, 0 skipped**), including clear planning, another-scope edit preservation, mapped-step overlap, impact, scope frequency, and read-only snapshots. Two acceptance gaps remain. First, `FindLiveConflicts` compares only component IDs already saved in the baseline; an additional unowned native component in the selected scope is not detected, while `Stage` replaces that entire scope from the proposed workflow. Such a Designer addition can disappear from the proposed process without a conflict. Second, `BuildChanges` only compares lifecycle step keys/text and returns `FIXTURE_LIFECYCLE_NO_CHANGES` when text is unchanged, even if the selected scope's check expectation changed; the plan's `OldChecks`/`NewChecks` are never returned for this case. Keep C3 pending. Add regressions and fix both behaviors while preserving read-only planning.
**C2 Sol-review follow-up · Ready for Sol re-review; C3 and C4 remain pending.** Continued in the same uncommitted tree; no commit was created. The follow-up changes only `docs/specification-authoring-tasks.md`, `src/Pixel.Automation.Authoring/FixtureLifecyclePlanner.cs`, and `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`. The planner detects unowned IDs anywhere under the exact selected lifecycle scope and reports the scope plus the affected component name/ID or step. Exact scope type matching prevents `SetUpEntity` from accidentally selecting `OneTimeSetUpEntity`. A conflicted plan retains the live process in `StagedNativeProcessJson`, so an added native component is not silently dropped. `BuildChanges` includes selected-scope check-only changes and carries the previous/proposed `DraftCheck` values in the review entry. Plans with no step, binding, or expectation changes remain rejected as `FIXTURE_LIFECYCLE_NO_CHANGES`.

The regression adds an unmapped native action inside the selected scope and verifies conflict detail, preservation in the staged process, and snapshot stability. It changes only a selected-scope literal expectation and verifies the old and new values with no live writes. Existing mapped-action overlap, other-scope preservation, two-case impact, frequency, and read-only assertions remain covered.

The focused fixture planner, case baseline, and specification-store suite passed **11 tests, 0 failures, 0 skips** in 1 minute 33 seconds:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

`git diff --check` passed. Stop for Sol re-review at M3-C2; do not start C3.
**Sol final review of M3-C2 · Signed off.** Reviewed planner blob `8662300c` and regression blob `e45fb0a9`. Selected-scope conflict detection now checks mapped content plus unowned components across the exact native scope and retains the live process in conflicted plans. Check-only expectation edits produce reviewable changes; unchanged proposals remain rejected. Regressions verify both findings, other-scope Designer preservation, two-case impact, frequency, and read-only snapshots. The focused fixture planner/baseline/store suite passed **11 tests, 0 failures, 0 skips**, and `git diff --check` passed. Proceed to M3-C3 only.

#### M3-C3 handoff

**Luna handoff · Ready for Sol review; M3-C4 remains pending.** Continued from the signed-off uncommitted C2 work on `c669c828`; no commit was created. C3-specific changes are in `src/Pixel.Automation.Authoring/FixtureLifecyclePlanner.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`, and this handoff. Exact diff inspection:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring/FixtureLifecyclePlanner.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --no-index -- /dev/null src/Pixel.Automation.Authoring/FixtureLifecyclePlanner.cs
```

- Added library `Apply` for an approved C2 `FixtureLifecycleEditPlan`. It acquires the project write lock, requires a clean recovery state and active version, rechecks target fixture/scope, revision, Markdown/workflow digests, and recomputes the complete plan under lock. Approval comparison covers proposed changes and checks, affected case IDs/names, pins, staged native process/baseline, and exact proposed write bytes. Altered plans, stale revisions, and C2 conflicts reject before publication.
- Plan contents now carry staged write bytes. Publication is limited to the selected fixture native process and its staged fixture-level script dependencies, the approved `editable.md`/`applied.md`, and lifecycle baseline. Other fixture scopes and case workflows remain preserved. The baseline is published after both Markdown files through `ProjectWriteTransaction`.
- Added a transactional regression covering successful application and fresh readback, preserved nonselected scope evidence and sibling case workflow hashes/IDs, stale revision after adding an affected case, altered approval rejection, conflicted-plan rejection, and injected interruption after all proposed writes have landed. Rollback is checked against the complete pre-interruption snapshot and baseline readback.
- No CLI or runner behavior was added.

The focused transactional apply regression passed **1 test, 0 failures, 0 skips**. The focused fixture planner, case baseline, and specification-store suite passed **12 tests, 0 failures, 0 skips** in 1 minute 40 seconds:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~AppliesReviewedFixtureLifecycleScopeTransactionallyAndRejectsInvalidApprovals" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

`git diff --check` passed. Stop at M3-C3 for Sol review; M3-C4 remains pending.
**Sol final review of M3-C3 · Signed off.** Reviewed apply implementation blob `88713958` and transactional regression blob `42b3fe14`. Apply locks and requires clean recovery, verifies active version and revision, recomputes and compares the full approved plan under lock, and rejects conflicted/stale/altered approvals before publication. Transaction writes are constrained to the fixture process/root process, fixture-level script dependencies, two Markdown documents, and lifecycle baseline. The regression verifies stable fixture and case identities, other-scope/case preservation, stale affected-case revision, altered/conflicted plan rejection, fresh readback, and rollback after all writes land. The focused fixture planner/baseline/store suite passed **12 tests, 0 failures, 0 skips**, and `git diff --check` passed. Proceed to M3-C4 only.

#### M3-C4 handoff

**Luna handoff · M3-C4 ready for Sol review; M3 is complete pending final review, and M4 remains pending.** Continued from signed-off uncommitted C1–C3 work on `c669c828`; no commit was created. C4-specific changes are limited to `src/Pixel.Automation.Authoring.Cli/Program.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs`, and this handoff. The exact cumulative diff can be inspected with:

```powershell
git diff c669c828 -- docs/specification-authoring-tasks.md src/Pixel.Automation.Authoring.Cli/Program.cs src/Unit.Tests/Pixel.Automation.Authoring.Tests/FixtureSpecificationPlannerTests.cs
git diff --check
```

- Added `fixture-lifecycle-plan` and `fixture-lifecycle-apply`. Both require the native `--fixture-id` and exactly one `--scope`; accepted scopes are `setup once`, `setup for each data row`, `teardown for each data row`, and `teardown once`. Plan serializes the C2 plan as the saved approval. Apply reads that approval and delegates to the lock/revalidation/transaction behavior signed off in C3. New report paths must be unlinked, absent, and outside the project.
- A report publication failure after apply returns `FIXTURE_LIFECYCLE_APPLIED_REPORT_FAILED` with `outcome: committed`, fixture ID, scope, and a `spec-read` command. A stdout-summary failure similarly reports committed state and the published report path. The deterministic CLI regression verifies committed report failure, invalid report destination, stale and altered approval rejection, and rejection of an actual conflicted C2 plan, with project snapshots around rejected applies.
- The separate-process integration creates fixture `3a991f77-924a-6704-d9dc-281925e4b12b` with cases `edbbc20c-f42a-4738-87f1-0e15bc81d085` (`C4 case one`) and `ef7867e1-19f5-4b30-a3b3-541706e76f0b` (`C4 case two`). It runs lifecycle plan and apply in independent `dotnet` processes for `setup once` (`once per fixture`), then checks `spec-read`, the approved Markdown, native script content, and available lifecycle baseline under that same fixture ID.
- For exact invocation paths and arguments, see the retained `.builds/m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642/cli-commands.txt`. The saved plan/report/readback inputs are `lifecycle-approved.md`, `lifecycle-approved.json`, `lifecycle-approval.json`, `lifecycle-report.json`, and `fixture-read.json` in that directory. The integration process creates fresh CLI processes through `RunCli` for each command.

  Exact successful commands from that retained run (plan and apply were separate processes):

  ```powershell
  dotnet "E:\dev\pixel-automation-1\src\Unit.Tests\Pixel.Automation.Authoring.Tests\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll" fixture-lifecycle-plan --project E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\seed\Automations\cb21bc68-62f2-fc32-f87d-079bd1f1954c --version 1.0.0.0 --fixture-id 3a991f77-924a-6704-d9dc-281925e4b12b --scope "setup once" --markdown E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\lifecycle-approved.md --spec E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\lifecycle-approved.json --context E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\catalog --out E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\lifecycle-approval.json
  dotnet "E:\dev\pixel-automation-1\src\Unit.Tests\Pixel.Automation.Authoring.Tests\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll" fixture-lifecycle-apply --project E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\seed\Automations\cb21bc68-62f2-fc32-f87d-079bd1f1954c --version 1.0.0.0 --fixture-id 3a991f77-924a-6704-d9dc-281925e4b12b --scope "setup once" --markdown E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\lifecycle-approved.md --spec E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\lifecycle-approved.json --context E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\catalog --plan E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\lifecycle-approval.json --out E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\lifecycle-report.json
  dotnet "E:\dev\pixel-automation-1\src\Unit.Tests\Pixel.Automation.Authoring.Tests\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll" spec-read --project E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\seed\Automations\cb21bc68-62f2-fc32-f87d-079bd1f1954c --version 1.0.0.0 --fixture-id 3a991f77-924a-6704-d9dc-281925e4b12b --out E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\fixture-read.json
  dotnet "E:\dev\pixel-automation-1\src\Unit.Tests\Pixel.Automation.Authoring.Tests\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll" run-local --project E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\seed\Automations\cb21bc68-62f2-fc32-f87d-079bd1f1954c --version 1.0.0.0 --fixture 3a991f77-924a-6704-d9dc-281925e4b12b --runner E:\dev\pixel-automation-1\.builds\Debug\Runner\net10.0-windows --workspace E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\runner-workspace --out E:\dev\pixel-automation-1\.builds\m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642\runner-workspace\runner-result.json
  ```
- `run-local` selected the entire fixture in one runner session. It executed **4 rows across 2 cases**, all rows passed, and the run outcome was `passed` (`runnerExitCode: 0`). Event evidence in `.builds/m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642/events.log` is exactly:

  ```text
  fixture-setup
  row-setup
  row-teardown
  row-setup
  row-teardown
  row-setup
  row-teardown
  row-setup
  row-teardown
  fixture-teardown
  ```

  Thus once-per-fixture setup and teardown each ran once, and per-row setup and teardown each ran four times in row order. Runner report: `.builds/m3-c4-lifecycle-cli-d2f6e5bc7fe4496aae5afbd348986642/runner-workspace/runner-result.json`; underlying runtime results, console, stderr, and log are retained under `runner-workspace/runtime/local-results` and `runner-workspace/evidence`.
- The runner fixture was created with the local runner's configured assembly references and scripting plugin copied into its scratch authoring context; no production runner code changed. All C1–C3 behavior remained unchanged.

Focused C1–C4 authoring regression suite passed **13 tests, 0 failures, 0 skips** in 2 minutes:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~FixtureSpecificationPlannerTests|FullyQualifiedName~CaseWorkflowBaselineTests|FullyQualifiedName~SpecificationStoreTests" --logger "console;verbosity=minimal"
git diff --check
```

The new CLI/runner regression also passed independently (**1 passed, 0 failed, 0 skipped**). The required final checkpoint summary is A1, A2, B1, B2, B3, B4, C1, C2, C3, and C4 signed off; M3 is complete; M4 has not started and remains pending. Stop here for Sol review.
**Sol final review of M3-C4 · Signed off; M3 complete.** The CLI exposes fixture lifecycle planning and apply with explicit fixture/scope, saved approval, separate process execution, rejection paths, and committed-outcome diagnostics. I verified the retained local run: **4 rows across 2 cases, all passed**. The event log shows once-per-fixture setup/teardown once each and per-row setup/teardown four times each. The C1–C4 focused authoring suite passed **13 tests, 0 failures, 0 skips**, and `git diff --check` passed. All M3 checkpoints are signed off; M4 is next and has not started.
