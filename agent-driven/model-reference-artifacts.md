# Reference materials for the authoring language model

This note lists the repository documents that teach a language model how to use Pixel Automation authoring. It excludes task-specific inputs and outputs such as catalog context, native workflow specs, case Markdown, plans, and reports.

## Core references by workflow

### Markdown specification authoring

For case and fixture authoring through the specification CLI, read:

- `docs/specification-authoring-prompt-guide.md` — command workflow, plan/apply usage, review expectations, and prompts for common operations.
- `examples/authoring/specifications/README.md` — accepted case and fixture Markdown formats and the separation between QA-authored wording and agent-generated mappings.

### Workflow-plan authoring

If using the WorkflowPlan authoring path, also read:

- `examples/authoring/agent-playbook.md` — application binding, plan compilation, validation, export, execution, and update guidance.

## Setup and examples

- `examples/authoring/README.md` — local build/runtime prerequisites and an end-to-end quickstart. Read when setting up or troubleshooting the authoring environment.
- Other scenario, profile, plan, and enriched-spec examples under `examples/authoring/` are illustrative. Consult them when a task matches that workflow; they are not universal instructions and need not be supplied on every request.

## Practical use

When the model can access this repository, ask it to read the relevant reference documents once per session and reuse them. For Markdown case authoring, the minimum reference set is the specification prompt guide and the specifications README. Add the agent playbook when using WorkflowPlan authoring. Add the authoring README when build/runtime setup matters.

The M3/M4 task breakdowns are project tracking documents, not operational instructions for using the authoring CLI.
