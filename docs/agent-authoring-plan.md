# Agent authoring for Pixel Automation

Use the [implementation task queue](agent-authoring-tasks.md) to hand Luna one task at a time and identify when to bring the work back for review.

The first release should let a QA user describe a scenario, select a local Pixel workspace, and get a native project that opens in Designer and runs through the existing runtime. An agent can create application definitions and screens, create and reuse prefabs, and add fixtures and tests to new or existing projects. Users capture controls in Designer. The agent discovers and references those captures. Start with Playwright on Windows and keep the authoring contract open to other plugins. Shared-server authoring and publishing can follow the local release.

Treat the existing Luna 6 Medium result as evidence that a capable agent can author Pixel tests. Use it to exercise the new interface as it is built. The work below is about making authoring repeatable, incremental, and maintainable across Pixel versions. Saved tests continue to run with the normal Pixel runtime.

## 1. Build on the authoring proof of concept

The `E:/dev/pixel-automation` checkout contains `Pixel.Automation.Authoring`, its CLI and tests, and the `WorkflowPlan` and `AutomationSpec` contracts. These are working-tree changes in that checkout. The target `E:/dev/pixel-automation-1` checkout has moved to .NET 10. Port the authoring library, CLI, tests, and a small reference example onto the target branch. Review dependencies and retarget to the solution's Windows framework. Use the existing compiler, catalog, typed data sources, script templates, and native verifier. Keep the training harness and experiment artifacts available in their existing checkout.

The CLI already discovers saved applications and controls, resolves candidates, compiles a plan, validates it, exports to a new destination, and verifies native output. The exporter currently expects an existing Playwright application and builds the full project in a new directory. The key extensions are **application creation, incremental writes, prefab packaging and calls, and a run command with actionable results**.

| Area | Existing code to follow | Contract the agent tools must preserve |
| --- | --- | --- |
| Application | `ApplicationExplorerViewModel.AddApplication`, `ApplicationDataManager`, `ApplicationFileSystem` | Create the native application type and screen IDs, persist the app and its screen inventory, and use plugin-specific launch settings. A repository application and its registration in a project's application pool are distinct. |
| Project | `NewProjectViewModel`, `AutomationProjectManager`, `ProjectFileSystem`, POC `ProjectExporter` | Preserve project ID and version, root and application pool, environment setup/teardown, data model, initialization scripts and references. Use the exporter for the new-project path. |
| Fixture and test | `TestExplorerViewModel`, `ProjectAssetsDataManager`, `ReferenceManager`, `TestFixtureFiles` and `TestCasesFiles` | Save metadata, process and scripts at their native locations. Keep the fixture ID in the manifest, the test's parent and data-source association, root tags and ordering consistent. Store test roots in their own process files. |
| Prefab definition | `PrefabExplorerViewModel.AddPrefab`, `PrefabProjectManager`, `PrefabVersionViewModel`, `PrefabFileSystem` | A prefab belongs to an application and screen. Save its versioned body and model, plus the native template needed by the editor and any referenced scripts and controls. Update the screen's prefab inventory. |
| Prefab invocation | `PrefabDropHandlerViewModel`, `PrefabVersionSelectorViewModel`, `PrefabEntity`, `PrefabLoader` | Emit a call in the correct application sequence, persist its mappings, pin the prefab version in project references, include required controls and maintain the relevant fixture/test usage counts. |

Extract headless routines where rules currently live in WPF code. Keep the existing editor behavior as the reference. Reuse shared routines from the editor when that avoids two implementations of the same persistence rule.

## 2. Separate the scenario from its implementation

Use three layers, each with a distinct owner.

1. **QA scenario.** Intent, starting state, ordered business steps, inputs, expected outcomes and cleanup when needed. QA can write prose or a template. Normalize it to a versioned JSON record so it can be validated, versioned and updated by stable case key. QA should see a readable rendering of the normalized intent, including any material assumptions, before accepting the test.
2. **Workspace and target profile.** The local workspace, approved test environment, application aliases, launch settings, plugin choice, credential references and aliases for saved controls. Configure this once per environment. Keep it separate from the scenario. The agent can propose application or screen additions when supplied with the necessary launch details. A logical application can map to a different native application and set of captures under another plugin.
3. **Generated plan and native artifacts.** Extend the existing `WorkflowPlan` and `AutomationSpec`. This is where component types, version pins, typed arguments, mappings, locator references and C# belong. Keep provenance from scenario step/check IDs to generated components. Record the scenario revision and target profile used to generate each test.

### Proposed scenario v1

QA can submit “Given a pending invoice I own, open it in the Billing Portal, approve it, and verify that its status becomes Approved.” This is an example of the normalized record, with the test-data source defined by the workspace or suite.

```json
{
  "schemaVersion": 1,
  "key": "billing.approve-pending-invoice",
  "title": "Approve a pending invoice",
  "applications": ["billing-portal"],
  "data": {
    "source": "pending-test-invoices",
    "inputs": ["invoiceNumber"]
  },
  "preconditions": [
    "A test approver is signed in.",
    "The invoice for this row is pending and owned by the test environment."
  ],
  "steps": [
    {
      "key": "open-invoice",
      "instruction": "Open the invoice identified by the invoiceNumber input."
    },
    {
      "key": "approve",
      "instruction": "Approve the invoice.",
      "checks": [
        {
          "key": "approved-status",
          "observable": "The status displayed for this invoice",
          "comparison": "equals",
          "expected": "Approved"
        }
      ]
    }
  ],
  "cleanup": [
    "Return the test-owned invoice to Pending using the environment's approved reset procedure."
  ]
}
```

- Require a stable case key, title, at least one declared application, ordered steps and at least one explicit observable check. Give steps and checks stable keys scoped to the case. Support checks at intermediate points as well as the end. The first comparison vocabulary can cover equality, contains, visibility/presence and count, with explicit expected values where applicable. Use separate scenarios for distinct business outcomes, or explicit typed data rows when the behavior is the same.
- Let steps use business language and named inputs. For multiple applications, require the application alias on steps or checks where it is ambiguous. Allow preconditions to describe starting state. The agent must report which conditions it can establish or verify and which it needs the user to supply. A missing expected outcome, ambiguous target, unknown test data or unavailable reset procedure blocks a verified result until resolved.
- Treat expected values and matching rules as QA intent. Preserve them on regeneration. Changes to selectors, timeouts or application bindings can be proposed separately. A run against the current UI cannot be used to derive the expected value for an assertion.
- Keep fixture grouping, environment lifecycle and reusable operations in a suite or project brief. QA can say “sign in once for this fixture” or “restore the data before each row.” The agent maps that intent to actual native scopes. In the current runner, fixture Setup and Tear Down run around **each data row**, while fixture One Time SetUp and One Time TearDown run at the fixture level. Keep fixture data independent of a test's row except where the runtime supplies the intended scope and the mapping has been checked.
- Supply data as typed rows or approved named sources. Reference credentials by alias. Avoid embedding passwords, production URLs, raw locators, plugin class names or scripts in scenario records. Those details belong in the workspace profile or generated plan.
- Reject unknown fields in the machine contract and return a diagnostic with the field or step key. Keep QA prose flexible. Only ask for information that changes what the test does or how its success can be verified. For an unexpressible check or unsupported action, return the exact gap.

## 3. Expose a small CLI first

Put operations in the shared authoring library. Keep CLI parsing and output at the edge. Prefer stable JSON inputs and results, with human-readable help, an example for each operation, and a versioned catalog of component capabilities, argument types, scripts and supported scopes. A single staged authoring change can include several related objects. The agent should be able to create a fixture and its first test together without leaving half a fixture behind.

| Operation family | Initial responsibilities |
| --- | --- |
| `workspace inspect`, `catalog`, `resolve-controls` | List project/fixture/test keys, application profiles, screens, manually captured controls and prefab signatures/versions. Look up relevant components and resolve names to exact resources. Return candidates for ambiguous names and a capture request for missing controls. |
| `application ensure` | Create or resolve an application by stable alias and plugin, with approved launch settings and named screens. Return identifiers for the manual capture handoff. Re-running the command should reuse the existing definition. Report a conflict if the alias points to a materially different app or plugin. |
| `project plan`, `project apply` | Build a change from a typed request. Create a project or target an explicit existing version. Add or update a fixture, a test, lifecycle steps, a data source or a prefab invocation. Plan returns the proposed changes and dependencies. Apply takes an expected workspace/project revision. |
| `prefab plan`, `prefab apply` | Create a native reusable operation with a stable key, application/screen, typed inputs and outputs, and a body. Show the declared contract and exact dependency versions. For revisions, preserve existing pins and make adoption an explicit project change. |
| `verify`, `run` | Verify the draft or saved project with the native verifier, and run a chosen case or fixture in a specified test profile using the real Pixel runtime. Return status, native and logical IDs, lifecycle phase, check/failure details, data row and available evidence. |

These names are illustrative. Keep working POC commands as long as they are useful. An agent session should be able to start from `help`, inspect only the relevant catalog entries, submit a draft, and see how to fix it using diagnostics such as `CONTROL_CAPTURE_REQUIRED`, `PREFAB_VERSION_CONFLICT` or `STALE_REVISION`. A capture request should include the application and screen, visible label or purpose, and the blocked scenario step. It should be possible to create the app, stop for manual capture, refresh the inventory, then continue the same draft.

Use one writer per local workspace during apply. Stage affected files, verify the staged result, check the base revision again, and commit with rollback/recovery for multi-file changes. Preserve native IDs and untouched files when adding to or editing a project. The POC derives IDs from project name, namespace and plan key. For incremental edits, resolve existing objects by stored ID and qualify step keys by case and lifecycle scope so two cases can use the same local step key. Reapplying an identical request should be a no-op. Reject or explicitly reconcile changes made in Designer since the draft was prepared. For a hand-authored test, require an explicit target native ID before adopting it into agent ownership. Use native IDs for runner history and stable logical keys for the agent. Resolve all generated paths under the selected workspace and run generated scripts in an isolated test workspace with the same review policy as code changes.

## 4. Implement and verify in this order

### A. Port the working compiler and nail down the local workspace

- Port the POC and its existing tests. Make one explicit workspace root and runtime profile the input to every command. Audit path handling because several native file systems use `Environment.CurrentDirectory`. Prefer explicit roots for library calls, or use a worker process pinned to the workspace where the runtime still requires that convention.
- Keep a fixture with an existing Designer-authored project as a compatibility reference. Lock down the shape of a generated project using compile, native verify and the normal runtime. Document the local CLI and scenario contract for the implementing agent.
- **Done when** the .NET 10 target builds, the existing authoring tests pass, and a known plan still produces a native project that opens and runs. This is a port check for Pixel's code.

### B. Create applications, projects, fixtures and tests

- Add Playwright app and screen creation using the native application type and application persistence. Bind application entities to the project using the plugin's native entity. Start with explicit URL/browser settings. Expose manually captured controls with application, screen, type, ID and version. Validate ownership, existence and compatible action types before lowering references. Never silently select a different control version on an existing project.
- Allow project creation before a fixture is defined. The POC exporter currently requires a fixture, so separate scaffolding a valid empty project from verifying a runnable suite. Add scoped create/append/update commands for fixtures, tests and their data sources. Use the existing builder and initializer rules for component graphs, and update `References.ref` alongside metadata and scripts. Keep environment, fixture and test scope explicit.
- **Done when** the agent can register a new app, pause for manual capture, generate a project with a fixture and tests, then append a second fixture and another test to the first fixture. Designer and the runner should find them under the correct parents. Verify that an interrupted or stale update leaves existing cases intact and that repeating a request creates no duplicates.

### C. Create a prefab, then call it from fixture and test scopes

1. **Definition.** Start with a single-application prefab, with named typed input/output properties and ordered actions against captured controls. Emit the application/screen registration, prefab metadata and version, `Prefab.proc`, editor `Template.proc`, `PrefabDataModel`, initialization and other scripts, and references. Reuse native lifecycle and template conventions. The runtime loads the prefab model DLL from the prefab version's References directory using `VersionInfo.DataModelAssembly`. Compile and package it when preparing a version for consumption. Verify this with the actual loader as well as the editor. Keep the native source and compiled dependency together.
2. **Invocation.** A prefab call supplies the application and prefab identity and names input/output bindings at the call site. Generate the native `Action<object>` mapping scripts from typed bindings. Compile them against the caller's scope and the prefab model. Use separate mapping files for different invocations when their bindings differ. Emit a `PrefabEntity` in the matching application sequence, pin the prefab in project references, merge its control dependencies, and reconcile fixture/test usage metadata from the resulting graph. Current runtime references choose a version per prefab per project. Reject a second pin for that prefab and incompatible control-version requirements before writing.
3. **Scope.** Support calls in fixture lifecycle steps and test bodies. First demonstrate literal or initialized fixture inputs, test row bindings, and an output consumed by a later step. Keep nested prefabs and automatic upgrades of existing consumers outside the first implementation.
- **Done when** a newly created prefab appears under the correct screen in Designer, opens with its native template, and runs from both fixture setup and a test body with distinct mappings. A test should assert on an output from the prefab. Verify that missing controls, a wrong binding type, a missing model assembly and a conflicting version pin each yield an actionable failure.

### D. Close the run and repair loop

- Run drafts in an isolated local workspace using the same execution path as the normal runner. Prefer a narrow runner command that takes an explicit project/version and returns structured local results. The current `run with-import` removes configured application and automation directories before extraction, disables traces and can return zero after executing tests. If used for bootstrap, give it a disposable root and read actual case results. Treat process failure, test failure, skipped tests, zero executed tests and missing evidence as separate outcomes.
- Reuse the checkout's built runner as the source runtime for verification. Routine builds, unit tests, and read-only checks can use the checkout directly. For import or isolation checks, put the writable run workspace on the checkout drive, consume its results and logs, then clean up that run before starting the next probe.
- Report failures using the scenario step/check key where available, plus the corresponding fixture, case, native component and run phase. Start with replay from a clean initial state. Expose step or prefix execution only where the session has explicitly established the required fixture and application state. Any accepted draft should complete a full run from a clean state.
- Keep repair scoped to the failed implementation. Surface changes to assertions, lifecycle and scripts in the plan. Validate generated scripts, and execute them with test credentials and scoped filesystem/app access. Distinguish compile success from correct behavior using a check that fails for a known wrong outcome. Store local machine-readable results and link evidence when the runner captures it.
- **Done when** the agent can use a structured failure to fix a bad implementation, run it again, and leave a readable change summary. An injected wrong outcome still fails and fixture cleanup is exercised after a failure.

### E. Package the agent experience

- Ship a quickstart and a short agent playbook with the CLI. Describe the discovery → missing-control handoff → plan → verify/run → apply loop. Include one native application, one fixture with prefab setup, one test with a prefab call and output assertion, and an example of adding to an existing project. Use real command examples and generated schema help as the source for documentation.
- Add a local MCP adapter if QA's client needs tool discovery without shell access. Reuse the CLI library and the same validation and apply rules. Expose a small set of operations with typed inputs/results, including a clear distinction between inspecting, staging, running and applying a change. [MCP tool contract](https://modelcontextprotocol.io/specification/2025-11-25/server/tools)
- Add the next plugin behind the existing profile and capability boundary. Regenerate from the QA scenario using that plugin's manually captured controls and validate the expected behavior. Keep plugin-specific actions, data bindings and prefab dependencies in the generated plan. A migration can require new captures and a corresponding prefab for the new application binding.

The next phase covers durable Markdown specifications and safe editing of existing cases and fixtures. See the [implementation plan](specification-authoring-plan.md).

## First release acceptance

On a local Windows workspace, a QA user supplies a Playwright scenario and target profile. The agent ensures the application and named screens, provides a clear capture request, and resumes the same draft after the user saves controls and refreshes the inventory. It creates a runnable native project using direct actions in fixture and test scopes and produces visible structured results. A later QA-described change updates one case while unrelated project files and reference pins survive. The positive case passes and a known incorrect application outcome fails the unchanged assertion; fixture teardown completes after that failure. Prefab authoring and invocation remain deferred with T09, T10 and R04.

Start with **T01** in the [implementation task queue](agent-authoring-tasks.md). Keep prefab definition and invocation together for the milestone C review, since the runtime loader is the acceptance boundary. The initial product can run against local workspaces using a CLI and an existing agent client. Server publishing, a dedicated QA frontend and further fine-tuning can be evaluated after the local workflow is usable.
