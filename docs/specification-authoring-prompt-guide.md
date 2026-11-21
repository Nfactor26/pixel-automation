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

Derive `PixelHome` from the parent of the selected `pixel-design.exe`, reuse that executable path across turns, and ask which installation to use if more than one is plausible. Read that runtime's `appsettings.json`; resolve relative `applicationDirectory` and `automationDirectory` settings against `PixelHome` and use those absolute paths for overlap checks and catalog. Reject scratch path junctions/symlinks before writing. Put the shared catalog and each operation's draft, workflow, plan, apply report, and readback under the `agent-temp` layout in this guide. Use the CLI's existing `--out` options; do not place outputs in the native project or resolved inventories.
```

## Working files beside the selected Designer

Choose the `pixel-design.exe` installation for this task before creating a catalog or scratch files. Derive `PixelHome` from that executable's parent directory. Reuse the same executable path on later turns. If more than one installation is plausible, ask which one to use instead of choosing based on recency or path order.

The example starts in a shell outside `PixelHome`, uses a quoted executable path with spaces, reads the selected runtime's `appsettings.json`, and resolves relative inventory settings against `PixelHome`. The overlap and reparse-point guards run before any scratch directory is created or catalog file is written.

```powershell
Set-Location $env:TEMP
$designerExe = 'C:\Program Files\Pixel Automation\Designer\net10.0-windows\pixel-design.exe'
$pixelHome = [System.IO.Path]::GetDirectoryName($designerExe)
if ([string]::IsNullOrWhiteSpace($pixelHome)) { throw "Cannot derive PixelHome from '$designerExe'." }
$settingsPath = Join-Path $pixelHome 'appsettings.json'
$jsonOptions = [System.Text.Json.JsonDocumentOptions]::new()
$jsonOptions.CommentHandling = [System.Text.Json.JsonCommentHandling]::Skip
$jsonOptions.AllowTrailingCommas = $true
$settingsDocument = [System.Text.Json.JsonDocument]::Parse([System.IO.File]::ReadAllText($settingsPath), $jsonOptions)
try {
    $applicationSettings = $settingsDocument.RootElement.GetProperty('applicationSettings')
    $applicationDirectorySetting = $applicationSettings.GetProperty('applicationDirectory').GetString()
    $automationDirectorySetting = $applicationSettings.GetProperty('automationDirectory').GetString()
} finally {
    $settingsDocument.Dispose()
}
function Resolve-DesignerDirectory([string]$Setting) {
    if ([string]::IsNullOrWhiteSpace($Setting)) { throw 'Designer inventory setting is empty.' }
    if ([System.IO.Path]::IsPathRooted($Setting)) { return [System.IO.Path]::GetFullPath($Setting) }
    return [System.IO.Path]::GetFullPath((Join-Path $pixelHome $Setting))
}
$applicationInventory = Resolve-DesignerDirectory $applicationDirectorySetting
$automationInventory = Resolve-DesignerDirectory $automationDirectorySetting
$agentTemp = Join-Path $pixelHome 'agent-temp'
$catalog = Join-Path $agentTemp 'catalog'
$operations = Join-Path $agentTemp 'operations'

# Supply these paths from the selected project and Designer settings.
$nativeProject = [System.IO.Path]::GetFullPath('<selected native project directory>')

# Existing case attachment example. Use the real IDs selected from the project.
$projectId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'
$version = '1.0.0.0'
$fixtureId = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
$caseId = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc'
$operationId = 'attach-stock-search-2026-11-19-01' # unique for this review/apply cycle
$operation = Join-Path $operations "$projectId\$version\$fixtureId\$caseId\$operationId"

function Test-PathOverlap([string]$Left, [string]$Right) {
    $leftPath = [System.IO.Path]::GetFullPath($Left).TrimEnd([char]'\')
    $rightPath = [System.IO.Path]::GetFullPath($Right).TrimEnd([char]'\')
    return $leftPath.Equals($rightPath, [System.StringComparison]::OrdinalIgnoreCase) -or
        $leftPath.StartsWith($rightPath + '\', [System.StringComparison]::OrdinalIgnoreCase) -or
        $rightPath.StartsWith($leftPath + '\', [System.StringComparison]::OrdinalIgnoreCase)
}

function Test-ScratchPathsSafe([string[]]$ScratchPaths, [string[]]$ProtectedPaths) {
    foreach ($scratchPath in $ScratchPaths) {
        foreach ($protectedPath in $ProtectedPaths) {
            if (Test-PathOverlap $scratchPath $protectedPath) { return $false }
        }
    }
    return $true
}

function Assert-NoReparsePointInPath([string]$Path) {
    $fullPath = [System.IO.Path]::GetFullPath($Path)
    $pathRoot = [System.IO.Path]::GetPathRoot($fullPath)
    $currentPath = $pathRoot
    foreach ($part in ($fullPath.Substring($pathRoot.Length) -split '[\\/]')) {
        if ([string]::IsNullOrEmpty($part)) { continue }
        $currentPath = Join-Path $currentPath $part
        try {
            $item = Get-Item -Force -LiteralPath $currentPath -ErrorAction Stop
        } catch [System.Management.Automation.ItemNotFoundException] {
            continue
        }
        if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Scratch path contains a junction or symlink: '$currentPath'. Stop before writing or cleanup."
        }
    }
}

$protectedPaths = @($nativeProject, $applicationInventory, $automationInventory)
$scratchPaths = @($catalog, $operation)
if (-not (Test-ScratchPathsSafe $scratchPaths $protectedPaths)) {
    throw 'A scratch path overlaps the native project or a configured inventory. Stop before writing.'
}
foreach ($scratchPath in $scratchPaths) {
    Assert-NoReparsePointInPath $scratchPath
}
Write-Output "Shell=$([System.IO.Path]::GetFullPath((Get-Location).Path))"
Write-Output "PixelHome=$pixelHome"
Write-Output "Applications=$applicationInventory"
Write-Output "Automations=$automationInventory"
Write-Output "Catalog=$catalog"
```

For a no-write guard check, deliberately put a probe beneath the resolved application inventory and confirm the overlap check rejects it before running `New-Item` or `catalog`:

```powershell
$overlappingCatalogProbe = Join-Path $applicationInventory ('agent-temp\overlap-probe-' + [guid]::NewGuid().ToString('N') + '\catalog')
if (Test-Path -LiteralPath $overlappingCatalogProbe) { throw 'Choose a new overlap probe path.' }
if (Test-ScratchPathsSafe @($overlappingCatalogProbe) @($applicationInventory)) {
    throw 'Expected the overlapping scratch path to be rejected.'
}
if (Test-Path -LiteralPath $overlappingCatalogProbe) { throw 'The overlap check unexpectedly wrote scratch files.' }
Write-Output "Rejected before any write: '$overlappingCatalogProbe' overlaps '$applicationInventory'; the path remains absent."
```

With default relative settings `applicationDirectory: "Applications"` and `automationDirectory: "Automations"`, this example derives `C:\Program Files\Pixel Automation\Designer\net10.0-windows\Applications` and `...\Automations`. If either setting is absolute, `Resolve-DesignerDirectory` preserves it as an absolute path.

Expected path output from this example:

```text
Shell=C:\Users\<user>\AppData\Local\Temp
PixelHome=C:\Program Files\Pixel Automation\Designer\net10.0-windows
Applications=C:\Program Files\Pixel Automation\Designer\net10.0-windows\Applications
Automations=C:\Program Files\Pixel Automation\Designer\net10.0-windows\Automations
Catalog=C:\Program Files\Pixel Automation\Designer\net10.0-windows\agent-temp\catalog
```

### Catalog setup or refresh

After the overlap and reparse-point checks pass, create or refresh the shared catalog only when needed. Reuse it for normal operations with the same installation and application inventory; do not rebuild it before every plan. Repeat the reparse-point check immediately before writing the catalog.

The supported optional component plugins are `Pixel.Automation.Window.Management.Components`, `Pixel.Automation.Windows.Shell`, `Pixel.Automation.CloudFile`, and `Pixel.Automation.Assertions.Components`. Select the intended Designer installation first; plugin availability and component schemas come from its `Plugins.json` and `Plugins` folder. Pass that installation's PixelHome to `catalog` and `compile-plan`, or use a context created from it for commands that accept `--context`. Refresh catalog after changing installations, plugin builds, or the application/capture inventory. Otherwise reuse the shared catalog. Data model and script types from a plugin still require the corresponding project references, as described in the project-reference rules below.

```powershell
# $cli is the existing authoring CLI DLL/path; use the resolved absolute inventory path.
$catalogContext = Join-Path $catalog 'context.json'
$catalogDescription = Join-Path $catalog 'catalog.json'
Assert-NoReparsePointInPath $catalogContext
Assert-NoReparsePointInPath $catalogDescription
dotnet $cli catalog --pixel-home $pixelHome --applications $applicationInventory --out $catalog
```

The shared discovery cache uses `<PixelHome>\agent-temp\catalog\catalog-cache.json` as its inventory/format manifest and stores parsed metadata in separate files under `catalog-cache-apps\<native-app-guid>.json`. Paths in those files are relative to PixelHome. A scoped refresh opens only the selected apps' cache files and capture trees; it does not read another app's cache. The default command scans the full inventory. To assemble context for one or more project apps, pass their native GUIDs as a comma-separated value; use registered app IDs from the selected project's references when available. If the target app is unclear, narrow to that project's registered apps rather than parsing every installed app's captures. When multiple apps participate, include all their IDs in one scope. Force parsing selected entries when a change may have preserved size and last-write time:

```powershell
$registeredAppIds = @('<native-application-id-1>', '<native-application-id-2>')
Assert-NoReparsePointInPath $catalogContext
Assert-NoReparsePointInPath $catalogDescription
dotnet $cli catalog --pixel-home $pixelHome --applications $applicationInventory --out $catalog --application-ids ($registeredAppIds -join ',')

# Use this form only when a forced parse is needed:
Assert-NoReparsePointInPath $catalogContext
Assert-NoReparsePointInPath $catalogDescription
dotnet $cli catalog --pixel-home $pixelHome --applications $applicationInventory --out $catalog --application-ids ($registeredAppIds -join ',') --force-refresh true
```

Scoped runs retain cache files for unselected apps, and shared `context.json` contains all apps in the requested scope. Keep the discovery cache shared. For each plan/apply operation, snapshot the shared context into that operation folder and use that same operation-local context path for both plan and apply; a later refresh must not change the approved operation's context. Reuse a prior context for operations that need no new discovery; do not run `catalog` before every plan. Refresh after application/capture changes or settings changes that affect catalog discovery. `context.json` contains absolute inventory paths, so rebuild the catalog once after moving the Designer installation. Project creation reads the selected installation's current reference defaults; changing `defaultEditorReferences`, `defaultCodeReferences`, `defaultScriptReferences`, `defaultScriptImports`, or `whiteListedReferences` does not require a catalog refresh. Existing projects keep their saved `References.ref`, which verification checks against the selected runtime.

### Control version selection and approval

Resolve a control by its native application ID and control ID before choosing a capture version. The selected project version's `References.ref` pin wins exactly. If that pinned capture is missing or deleted, stop with the app, control, and pinned version; do not substitute a newer capture or change the pin automatically. With no pin, choose the highest available non-deleted version using numeric version ordering (`1.10.0.0` is newer than `1.2.0.0`); match score and text order do not select versions. A binding written as `<app-id>/<control-id>@<version>` names an explicit capture and must agree with the project pin or unpinned latest policy. Use `<app-id>/<control-id>` for identity-only binding that follows the pin/latest policy. Do not pair a versioned binding with a conflicting explicit `controlVersion` or nested `ControlPath[].Version`; correct the proposal instead of silently changing it. If the binding could refer to multiple native identities, ask which app/control the user means.

Plans for Markdown fixture/case creation and attachment, scoped case edit, case regeneration, and fixture lifecycle edit review every selected binding: native app ID, control ID, exact version, whether the pin exists or is proposed, screen association, and capture SHA-256. Apply rechecks those selected captures in the live inventory, even when using an operation-local saved catalog context. Get a fresh plan if a selected capture disappears, is deleted, its bytes or screen association change, or an unpinned control would now select a newer version. Unrelated app or control changes do not require replanning. If an older approval has no capture evidence, create a fresh plan.

### One operation: plan, review, apply, read back

Only after the overlap checks pass, create the operation folder. Keep the user's original QA files untouched. Each plan/apply report and readback output must be a new filename in this operation folder.

```powershell
Assert-NoReparsePointInPath $operation
New-Item -ItemType Directory -Path $operation | Out-Null
Assert-NoReparsePointInPath $operation
$draft = Join-Path $operation 'draft.md'
$workflow = Join-Path $operation 'workflow.json'
$approval = Join-Path $operation 'approved-plan.json'
$applyReport = Join-Path $operation 'apply-report.json'
$readback = Join-Path $operation 'readback.json'
$operationContext = Join-Path $operation 'context'
$approvedMarkdownSource = '<path to enriched case Markdown>'
$workflowSource = '<path to native workflow JSON>'
```

Place both inputs at the operation's documented paths before planning. This copies the supplied files and leaves their originals untouched:

```powershell
Assert-NoReparsePointInPath $operation
Copy-Item -LiteralPath $approvedMarkdownSource -Destination $draft
Copy-Item -LiteralPath $workflowSource -Destination $workflow
if (-not (Test-Path -LiteralPath $draft -PathType Leaf) -or -not (Test-Path -LiteralPath $workflow -PathType Leaf)) {
    throw 'The enriched Markdown draft and workflow JSON must both exist before planning.'
}
Assert-NoReparsePointInPath $operationContext
New-Item -ItemType Directory -Path $operationContext | Out-Null
Assert-NoReparsePointInPath (Join-Path $catalog 'context.json')
Assert-NoReparsePointInPath (Join-Path $operationContext 'context.json')
Copy-Item -LiteralPath (Join-Path $catalog 'context.json') -Destination (Join-Path $operationContext 'context.json')
```

Run plan only after both inputs exist:

```powershell
# $cli and $nativeProject are the existing CLI build and selected native project.
if (-not (Test-Path -LiteralPath $draft -PathType Leaf) -or -not (Test-Path -LiteralPath $workflow -PathType Leaf)) {
    throw 'Do not plan until both operation inputs exist.'
}

Assert-NoReparsePointInPath $catalog
Assert-NoReparsePointInPath $operation
dotnet $cli case-attach-plan --project $nativeProject --version $version --fixture-id $fixtureId --case-id $caseId --markdown $draft --spec $workflow --context $operationContext --out $approval
```

**Stop after planning.** Inspect the saved plan, proposed writes, source, bindings, and diagnostics with the user. Wait for explicit user approval before running apply. If anything changed after planning, create a fresh operation/approval.

```powershell
Assert-NoReparsePointInPath $catalog
Assert-NoReparsePointInPath $operation
dotnet $cli case-attach-apply --project $nativeProject --version $version --fixture-id $fixtureId --case-id $caseId --markdown $draft --spec $workflow --context $operationContext --plan $approval --out $applyReport
```

Run readback only after apply exits successfully:

```powershell
Assert-NoReparsePointInPath $catalog
Assert-NoReparsePointInPath $operation
dotnet $cli spec-read --project $nativeProject --version $version --fixture-id $fixtureId --case-id $caseId --out $readback
```

The resulting example paths are:

```text
<PixelHome>\agent-temp\catalog\
<PixelHome>\agent-temp\operations\aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa\1.0.0.0\bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb\cccccccc-cccc-4ccc-8ccc-cccccccccccc\attach-stock-search-2026-11-19-01\draft.md
...\workflow.json
...\approved-plan.json
...\apply-report.json
...\readback.json
```

For fixture creation, omit fixture and case ID segments that do not exist yet. For a new project, omit the project ID too. Use a new operation ID for each plan; keep that operation's Markdown draft, workflow JSON, approved plan, apply report, and readback together. Catalog output uses the existing `catalog --out` directory option; plan, apply, and `spec-read` use their existing `--out` file options. Check both `<PixelHome>\agent-temp\catalog` and the operation folder against the selected project and configured application/automation inventories before writing.

After a successful apply and readback, offer to clean up that operation's scratch files and wait for confirmation. On confirmation, resolve and verify that the cleanup target is exactly the operation directory constructed for this project/version/fixture/case/operation under `agent-temp\operations`; never target the parent operations directory. Run `Assert-NoReparsePointInPath` on the resolved target immediately before cleanup and stop if any component is a junction or symlink. Preserve a QA draft if it has no other copy (remove other generated files and leave the draft in place). Leave the shared catalog and native project intact.

```powershell
# Run only after successful readback and the user's cleanup confirmation.
$expectedOperation = [System.IO.Path]::GetFullPath((Join-Path $operations "$projectId\$version\$fixtureId\$caseId\$operationId"))
$cleanupTarget = [System.IO.Path]::GetFullPath((Resolve-Path -LiteralPath $operation).Path)
if (-not $cleanupTarget.Equals($expectedOperation, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Cleanup target '$cleanupTarget' is not the selected operation folder '$expectedOperation'."
}
Assert-NoReparsePointInPath $cleanupTarget
# Remove generated operation files only; retain draft.md if it has no other copy.
```

## Windows application: inventory and capture readiness

Use this first for a Windows desktop target. Reuse the selected `pixel-design.exe` and derive `PixelHome` from its parent. The CLI can catalog an existing UIA `WinApplication` inventory, but `application-ensure` creates Playwright applications only. After verifying the catalog path does not overlap the project or configured inventories, reuse `<PixelHome>\agent-temp\catalog` if it matches this installation and inventory; otherwise set it up or refresh it there. Capture the app, screen, and controls in Designer when they are missing, then refresh that same shared catalog after capture.

```text
I want to automate the Windows application [application name] for [user task]. Use the selected Designer executable already established in this conversation to derive PixelHome; if several installations are plausible, ask which one to use. Resolve relative application/automation inventory settings from its `appsettings.json` against PixelHome. Before writing, check that `<PixelHome>\agent-temp\catalog` is outside the native project and resolved inventories and reject junction/symlink components in the scratch path. Reuse that shared catalog when it matches the selected installation and inventory; run catalog there only if it is missing or needs refresh. Tell me whether the target is a supported Windows UIA application and whether its required screen/control captures are present. List the native application, screen, control IDs, and capture versions you found. Do not create or guess captures. If something is missing, tell me exactly what I should capture in Designer, then stop. If the inventory is ready, propose a minimal test workflow using only those captured controls.
```

After Designer capture:

```text
I captured [application/screen/control] in Designer. Reuse the selected Designer executable and shared `<PixelHome>\agent-temp\catalog` path. Resolve relative inventory settings against PixelHome; check the catalog path against the project and resolved inventories and reject junction/symlink components before writing. Refresh that same catalog from the configured PixelHome and resolved application inventory. Confirm the new capture resolves to the intended native IDs and current versions. Do not edit the project yet. Tell me which control IDs and versions the proposed workflow should use.
```

## Create a project

Use `scaffold` for an empty native project; use `export` for a complete project that already has its fixture/case workflows. Include required row models and data sources in the initial spec because adding them to an existing project is not supported yet.

New project references come from the selected PixelHome's current `appsettings.json` and the application types selected in the project spec. A reference-default change applies to the next new project without refreshing the shared catalog. Existing projects continue using their saved `References.ref`.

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
