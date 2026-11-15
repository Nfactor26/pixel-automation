# Pixel agent authoring implementation tasks

Use this queue with the [implementation plan](agent-authoring-plan.md). Complete one task at a time in `E:/dev/pixel-automation-1`, starting from the `pixel/agent-driven` branch. The first release targets local Windows workspaces and Playwright. QA captures controls in Designer. The agent discovers those captures and authors native Pixel artifacts through the CLI.

## How to use the queue

- Give Luna one task ID and the shared prompt below. At the end of the task, record the changed files or commit range, verification commands and results, and any decisions the next task depends on. Keep this information in the task handoff.
- At each review gate, bring the implementation diff and handoff back to this chat. Address review findings before starting the next task. For review of a change on another branch or worktree, include its path and base revision.
- Use the saved example from the authoring proof of concept to verify the port. Later checks exercise the new CLI and native behavior, using controlled fixtures and real runtime results where specified. The existing successful Luna authoring run is the starting point.
- Reuse the current checkout and its build outputs for builds, unit tests, and read-only checks. Create scratch data for checks that modify inputs, import projects, or verify isolation. Put heavy scratch data on the checkout drive under an ignored path such as `.builds/verification`. Run probes sequentially, record the evidence each probe needs, and remove only that probe's scratch data on success or failure.

**Prompt for Luna**

> Read `docs/agent-authoring-plan.md` and `docs/agent-authoring-tasks.md`. Implement **Txx only** in the current checkout. Follow the task's acceptance checks and reuse the native Pixel paths and existing build outputs. Use scratch data only where a check needs it, and clean up each iteration. When finished, report changed files, verification commands and results, and any remaining blocker. Stop at the task boundary.

**Prompt for review**

> Review **Rxx** in `docs/agent-authoring-tasks.md`. The implementation is at [branch or worktree path], relative to [base revision]. Here are the task handoffs and verification results. Check the diff against the review criteria and tell me what needs fixing before Luna starts the next task.

## Milestone A · Port and isolate the existing authoring path

### T01 · Port the minimum authoring projects

- [x] Bring over `Pixel.Automation.Authoring`, its CLI and its tests from the working tree at `E:/dev/pixel-automation`. Retarget to the Windows framework defined by the .NET 10 solution. Port the smallest saved example and dependencies needed to exercise compile, validation and export.
- **Done when** the authoring projects build on the target branch, the ported tests pass, and the existing CLI commands are available. Record any behavior changed by the retarget. Keep the source checkout as the reference.

### T02 · Establish the local workspace and native compatibility check

- [x] Make the workspace root explicit for authoring operations. Where the native runtime still uses the current directory, invoke it in a worker pinned to a disposable workspace. Use the saved plan to compile, validate and export one native project. Compare its layout with an equivalent Designer-authored project.
- **Done when** the exported project opens in Designer and a selected case executes in the normal runner. Record the actual case result and prove the check can run with a separate workspace root. A manual Designer open is sufficient.

### R01 · Review the port before adding authoring capabilities

Review the source-to-target diff, framework and package choices, path isolation, and the native fixture/test layout. Confirm the runtime evidence identifies the case that ran. The goal is a reproducible port that the next tasks can build on. **Next task is T03.**

## Milestone B · Scenario contract, applications, fixtures and tests

### T03 · Define the scenario and profile contracts

- [ ] Turn the plan's scenario example into a versioned input contract with validation and examples. Keep expected outcomes and ordered steps in the scenario, plugin and environment bindings in the profile, and native actions in the existing `WorkflowPlan` and `AutomationSpec`. Define how stable case, step and check keys map to generated artifacts. Treat natural-language normalization as an agent task and validate the resulting record in the library.
- **Done when** a valid scenario parses, invalid inputs identify the exact field or step, and two target profiles can refer to the same scenario and expected outcomes. Cover missing checks, duplicate keys, unknown fields, and ambiguous application scope. Record the mapping from requested lifecycle scopes to native fixture behavior, including the per-data-row setup and teardown.

### R02 · Review the scenario contract before it becomes a dependency

Review the schemas and examples for what QA has to provide, how uncertainty is surfaced, and whether regeneration can preserve expected outcomes and identities across profiles. Confirm plugin-specific details stay in the profile or generated plan. **Next task is T04.**

### T04 · Create local applications and screens

- [ ] Implement application creation and lookup by stable alias and plugin. For Playwright, accept explicit launch settings and screen names, write native application metadata, and return IDs for manual capture. Keep project application-pool registration as a distinct operation.
- **Done when** Designer lists the new app and screens, identical requests reuse the same IDs, and conflicting launch settings or plugin bindings produce an actionable diagnostic.

### T05 · Discover captures and resume a blocked plan

- [ ] Extend workspace inspection and control resolution to show app, screen, type, ID and version. When a required control is missing, return the app, screen, target description and blocked step. Refresh discovery after QA saves a capture and retry the same plan.
- **Done when** a missing control yields a capture request, a newly saved control resolves on refresh, and ambiguous or wrong-application captures are rejected. A version conflict with an existing project pin should be explicit.

### T06 · Scaffold a native automation project

- [ ] Create a local automation project before fixtures exist. Register its applications and write the native root, application pool, environment lifecycle, data model, initialization and references. Reuse the exporter and native file-system helpers.
- **Done when** Designer opens the empty project, verification distinguishes a valid scaffold from a runnable suite, and a duplicate request keeps the existing project and version IDs.

### T07 · Append fixtures, tests and data sources as one staged change

- [x] Implement plan/apply for adding a fixture and its tests together, or adding a test to an existing fixture. Persist native metadata, process, scripts, data source, ordering, root tags and references. Stage and verify the affected files before committing them.
- **Done when** a fixture and test can be added to an existing project, a data-driven case runs all expected rows, and unrelated project files and IDs are preserved. A validation failure leaves no partial fixture or test.

### T08 · Update a single scenario and protect existing work

- [x] Add targeted test updates with a stable case-to-native ID mapping. Preserve untouched cases and hand-authored files. Check the base revision before apply, guard the write against competing applies, and add rollback or recovery for interrupted multi-file changes.
- **Done when** a QA-described edit updates the same test ID, replaying the same edit is a no-op, a Designer edit after planning yields a stale-revision diagnostic, and an injected write failure leaves the project recoverable. Verify two cases can reuse the same local step key.

### R03 · Review persistence and incremental edits before prefabs

Review a native project before and after create, append and edit. Check stable IDs, file scope, `References.ref`, test data association, stale revision handling and failed-apply behavior. Confirm the normal editor and runner agree on the project structure. **Passed. T11 is the next run milestone.**

## Milestone C · Create and invoke prefabs

T09, T10 and R04 are deferred. Continue with the local run and repair workflow. The current release exercise can use a fixture and test with direct actions.

### T09 · Build a versioned prefab definition

- [ ] Generate a single-application prefab with a screen registration, typed input/output properties and a body that uses captured controls. Emit the native prefab and editor template, data model, initialization and references. Build the DLL and write the version metadata needed by the runtime loader.
- **Done when** Designer can find and open the prefab, and the native loader can resolve its pinned version and compiled model. Verify that an unavailable control or missing model assembly produces a specific diagnostic.

### T10 · Invoke a prefab from fixture setup and a test body

- [ ] Lower a call into the correct application sequence with typed input/output mappings. Keep mappings specific to each call. Pin the prefab version, include required control references, and reconcile fixture/test usage metadata.
- **Done when** the same prefab runs in fixture setup and in a test body with different bindings, including a test-row input and an output consumed by a later assertion. Check invalid binding types and conflicting version pins. Use the existing runner for this check in the isolated workspace from T02.

### R04 · Review prefab compatibility before building repair tooling

Review the native prefab and its two call sites. Check model assembly packaging, fixture versus test scope, argument mappings, version and control pins, and usage metadata. Require real runtime evidence that the caller receives the output. **Next task is T11.**

## Milestone D · Run, diagnose and repair

### T11 · Return structured results from an isolated local run

- [x] Add a narrow CLI entry point that selects a project version and fixture or case and uses the existing runtime. Return case and row outcomes, lifecycle phase, available native component IDs and evidence links. Distinguish assertion/test failure, runner/process failure, setup failure, skipped cases and zero executed cases.
- **Done when** one passing test, one failing assertion and one zero-case selection produce distinct machine-readable results. Verify the runner uses an isolated workspace and records cleanup outcomes where available.

**T11 re-review fixes are complete and ready for review.** See the [latest T11 verification handoff](t02-verification-handoff.md#t11-pending-mutation-checks-completed). Keep T12 unstarted until the re-review passes.

### T12 · Map failures to scenario steps and support scoped repairs

- [x] Carry step/check provenance through the plan, native output and run report. Make it possible for an agent to use a failure to propose a narrow change to an implementation detail. Surface any change to QA's expected value or comparison as a scenario edit.
- **Done when** the agent can identify a broken step from the run result, repair the implementation and replay from a clean state. A deliberately incorrect application outcome still fails the intended assertion. Demonstrate fixture teardown after a failure.
- Use the [Notepad UIA trial](t02-verification-handoff.md#notepad-uia-trial-and-recovery-evidence) as a recovery case. Distinguish a launcher PID that differs from the window owner's PID from a locator whose root name changes after editing. Keep proposed repairs scoped to the affected app or control and surface ambiguous window matches.

## Milestone E · Package the local authoring workflow

### T13 · Write the quickstart and exercise the release workflow

- [x] Write a Windows PowerShell quickstart and agent playbook using the built CLI's actual commands and outputs. Cover application/screen ensure, manual capture and inventory refresh, resuming the same scenario draft, fixture/test authoring with direct actions, runtime results and an incremental case update. Include supported lifecycle scopes, representative diagnostics and reusable scenario/profile inputs.
- **Done when** the documented workflow produces a runnable native project using direct actions in fixture and test scopes, a later scenario change updates only the selected test, and the same assertion passes on the correct result and fails on a deliberately wrong observed value. Record fixture teardown, native ID and hash evidence. Prefab authoring and invocation remain deferred with T09, T10 and R04.

### R05 · Review the local release

Review the CLI quickstart, scenario and profile examples, the generated project and the two run reports. Confirm that the workflow can resume after manual capture and the incremental edit preserves unrelated files and reference pins. This is the point to decide whether the next user needs MCP discovery or another plugin. Either can reuse the reviewed authoring library.
