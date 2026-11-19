# Prompt guide for Pixel specification authoring

Use these prompts with a coding language model in the `E:\dev\pixel-automation-1` repository. Bracketed values are only needed when the model cannot determine them from the current conversation or project. You do not need to repeat stable paths each turn: instruct the model to reuse the project, catalog, and input paths already established, and ask only when a path or choice is missing or ambiguous. The commands are plan/apply workflows: review the saved plan before applying it. All report files should be new files outside the native project directory.

### What the input files mean

- **Native workflow spec** is a JSON `AutomationSpec` (or a `WorkflowPlan` compiled into one). It describes the concrete Pixel actions, fixture/case steps, arguments/scripts, data-source references, and application/control bindings to generate or update. It is the executable workflow proposal, distinct from the human-readable Markdown specification.
- **Catalog context** is the directory created by `catalog`; it contains `context.json` and the discovered application, screen, control, and capture information needed to resolve aliases to native IDs and current control versions. CLI plan/apply commands use it to validate and stage bindings.
- A plan and its apply must use the same approved workflow, Markdown, context, and saved plan. The CLI asks for these paths on each command because each command is a separate process and apply recomputes/revalidates the approved proposal. The language model can reuse the same paths for you; if the files changed since planning, it should create a new plan.

## Common instructions

Paste this before a task when the model needs a reminder of the authoring rules:

```text
Work in E:\dev\pixel-automation-1. Read the authoring CLI help, the relevant section of docs/specification-authoring-tasks.md, and examples/authoring/agent-playbook.md before changing a project.

Use the existing native IDs from project-inspect and the current catalog. Do not invent application, screen, control, fixture, case, or source IDs. Preserve QA step wording and stable Markdown step keys unless I ask to change them. Explain any expectation change in the plan. Keep reports and temporary files outside the native project. Show me the plan and wait for my approval before running an apply command. After apply, read back the result and report changed IDs/files. If a plan reports a conflict, missing baseline, unsupported data model/source operation, or missing UIA capture, stop and explain what input is needed; do not work around it by editing project files directly.
```

## Windows application: inventory and capture readiness

Use this first for a Windows desktop target. The CLI can catalog an existing UIA `WinApplication` inventory, but `application-ensure` creates Playwright applications only. Capture the app, screen, and controls in Designer when they are missing, then rebuild the catalog.

```text
I want to automate the Windows application [application name] for [user task]. Inspect the configured PixelHome and saved application inventory, then run catalog into a scratch directory. Tell me whether the target is a supported Windows UIA application and whether its required screen/control captures are present. List the native application, screen, control IDs, and capture versions you found. Do not create or guess captures. If something is missing, tell me exactly what I should capture in Designer, then stop. If the inventory is ready, propose a minimal test workflow using only those captured controls.
```

After Designer capture:

```text
I captured [application/screen/control] in Designer. Refresh catalog from the configured PixelHome and application inventory, then confirm the new capture resolves to the intended native IDs and current versions. Do not edit the project yet. Tell me which control IDs and versions the proposed workflow should use.
```

## Create a project

Use `scaffold` for an empty native project; use `export` for a complete project that already has its fixture/case workflows. Include required row models and data sources in the initial spec because adding them to an existing project is not supported yet.

```text
Create a Pixel project for [purpose], named [project name], namespace [namespace], version [version]. Use the catalog context at [context directory] and the Windows UIA app/control IDs confirmed above. Include [fixture and case outline] and use only existing row models/data sources [IDs/names]. First compile/validate the spec and show me the project output path and any unresolved bindings. Do not export until I approve the validated result. After export, run verify and report its diagnostics.
```

## Add a fixture or a case

To create a fixture with its lifecycle steps:

```text
Add fixture [fixture key/name] to native project [path], version [version]. Use fixture Markdown [path], native workflow spec [path], and catalog context [path]. Run fixture-spec-plan, summarize proposed native/Markdown/baseline writes, resolved control pins, and any conflicts. Wait for approval before fixture-spec-apply. Then run spec-read and verify the fixture under the same native fixture ID.
```

To add a case to a fixture:

```text
Add test case [case key/name] to fixture ID [fixture ID] in project [path], version [version]. Use case Markdown [path], native workflow spec [path], and catalog context [path]. Use data source [existing source ID or unique name]. Run case-spec-plan and summarize the new case ID, mapped steps, expectation changes, source, control pins, and proposed writes. Wait for approval before case-spec-apply. Then run spec-read and report the case ID and baseline status.
```

To attach a spec to an empty case already created in Designer:

```text
Attach this case specification [Markdown path] and workflow [spec path] to existing empty native case ID [case ID], fixture ID [fixture ID], in project [path], version [version]. Use catalog context [path]. Run case-attach-plan and verify the case is empty and belongs to that fixture. Show the plan and wait for approval before case-attach-apply. Read back the case afterward and confirm its native case ID did not change.
```

## Update a case

For a one-step edit that preserves unrelated Designer changes:

```text
Update stable step [step key] in case ID [case ID], fixture ID [fixture ID], project [path], version [version]. Revised Markdown: [path]. Proposed workflow: [path]. Catalog context: [path]. Run case-edit-plan. Summarize the selected native step, old/new expectation, preserved live edits, sibling-case impact, control pins, and conflicts. If there is an overlap or stale plan, stop and show the diagnostic. Otherwise wait for approval, run case-edit-apply with that exact approval and inputs, then spec-read the same case ID.
```

For an intentional full replacement, including a case without a baseline:

```text
I explicitly want to replace the full workflow for case ID [case ID] in fixture ID [fixture ID], project [path], version [version]. This is full-case regeneration, not a one-step edit. Use replacement Markdown [path], workflow [path], and context [path]. Run case-regenerate-plan and show what current content will be replaced and what evidence is available. Wait for approval before case-regenerate-apply. Then read back the same case ID and confirm the new baseline is available.
```

## Update fixture lifecycle

Edit exactly one scope per plan/apply cycle: `setup once`, `setup for each data row`, `teardown for each data row`, or `teardown once`.

```text
Update lifecycle scope [one exact scope] for fixture ID [fixture ID] in project [path], version [version]. Revised fixture Markdown: [path]. Proposed native workflow: [path]. Catalog context: [path]. Run fixture-lifecycle-plan. Summarize the scope/frequency, affected case IDs and names, step and expectation changes, control pins, preserved edits, and conflicts. If the plan is clear, wait for approval before fixture-lifecycle-apply. Then spec-read the fixture and report the updated baseline and unchanged scopes.
```

## Run and diagnose

```text
Run [fixture ID or name] [and optionally case ID or name] from project [path], version [version], using runner [path]. Use application inventory [path] if the runner does not contain the project captures. Use a new isolated workspace [path]. After run-local, report the actual case and row counts, each outcome, assertion/check results, diagnostics, and evidence paths. If the app did not launch or a control lookup failed, diagnose from the report and logs; do not treat a row reaching the runner as a successful check.
```

## Current boundaries to keep in mind

- Supported catalog application types are Windows UIA `WinApplication` and Playwright `WebApplication`. The CLI's `application-ensure` path is Playwright-only; UIA apps/captures must already exist in Designer's saved inventory.
- Existing-project authoring can add fixtures and cases, attach specs to empty cases, edit one case step, explicitly regenerate a full case, and edit one fixture lifecycle scope at a time.
- Case step editing needs a saved case baseline. Full case regeneration is the explicit path for a baseline-less case. Fixture lifecycle editing needs a saved fixture lifecycle baseline; there is no legacy fixture baseline migration command yet.
- Adding a new row data model or data source to an existing project is M4 work. Reuse a compatible existing source or include known models/sources when creating/exporting the project.
- Prefab execution and cross-framework specification regeneration remain deferred.

## References

- [Authoring CLI commands](../src/Pixel.Automation.Authoring.Cli/Program.cs)
- [M3/M4 checkpoint scope and acceptance criteria](specification-authoring-tasks.md)
- [Authoring agent playbook](../examples/authoring/agent-playbook.md)
- [Authoring quickstart](../examples/authoring/README.md)
