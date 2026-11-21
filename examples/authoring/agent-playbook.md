# Agent playbook for local Pixel authoring

Use [the scenario](scenarios/pixel-identity-registration.json) as QA-owned intent and [the profile](profiles/pixel-identity-local-playwright.json) as the plugin and environment binding. Keep native controls, component choices, arguments, scripts, and lifecycle implementation in the generated [WorkflowPlan](pixel-identity-smoke-plan.json). Preserve the scenario/case key `email-roundtrip`, step keys `open-registration` and `enter-email`, and check key `email-domain` in generated artifacts and updates.

## Discover and bind

Run the full CLI exercise from the repository root with `pwsh -NoProfile -File examples/authoring/quickstart.ps1`. Build outputs are local and are not checked into the repository. The quickstart is a fixed-path regression exercise: it expects the .NET 10 authoring CLI and runner at the paths listed in the README, plus the saved Pixel Identity app and captures in the .NET 10 Designer inventory, and stages them under `.builds/t13-verification` on E:. For normal authoring work, use the selected-Designer-relative scratch layout below; do not use the quickstart's fixed test staging path for user drafts or approvals. Before using `agent-temp`, verify its resolved catalog/operation paths are outside the selected native project, configured application inventory, and configured automation inventory. If a configured inventory overlaps this layout, stop and ask for a suitable location rather than writing into it.

## Scratch paths and shared catalog

Select the intended Designer installation first. Set `PixelHome` to the parent directory of its `pixel-design.exe`, and reuse that exact executable path across turns. If multiple installations could be intended, ask which one to use. Derive catalog and operation paths from that executable so they continue to work if the installation moves. This example starts outside `PixelHome`, uses a quoted executable path with spaces, and resolves both inventory settings from the selected runtime's `appsettings.json`.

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
$nativeProject = [System.IO.Path]::GetFullPath('<selected native project directory>')
$cli = '<existing authoring CLI DLL/path>'

# Example existing case; use the real IDs selected from the project.
$projectId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'
$version = '1.0.0.0'
$fixtureId = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
$caseId = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc'
$operationId = 'attach-stock-search-2026-11-19-01' # choose a new unique ID per operation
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

The default relative `applicationDirectory: "Applications"` and `automationDirectory: "Automations"` resolve to `C:\Program Files\Pixel Automation\Designer\net10.0-windows\Applications` and `...\Automations`. Absolute settings remain absolute. The resolved application path is the value passed to `catalog --applications`.

Expected output from a shell outside the selected Designer runtime:

```text
Shell=C:\Users\<user>\AppData\Local\Temp
PixelHome=C:\Program Files\Pixel Automation\Designer\net10.0-windows
Applications=C:\Program Files\Pixel Automation\Designer\net10.0-windows\Applications
Automations=C:\Program Files\Pixel Automation\Designer\net10.0-windows\Automations
Catalog=C:\Program Files\Pixel Automation\Designer\net10.0-windows\agent-temp\catalog
```

To demonstrate fail-closed overlap handling without writing anything, test a catalog probe placed under the resolved application inventory:

```powershell
$overlappingCatalogProbe = Join-Path $applicationInventory ('agent-temp\overlap-probe-' + [guid]::NewGuid().ToString('N') + '\catalog')
if (Test-Path -LiteralPath $overlappingCatalogProbe) { throw 'Choose a new overlap probe path.' }
if (Test-ScratchPathsSafe @($overlappingCatalogProbe) @($applicationInventory)) {
    throw 'Expected the overlapping scratch path to be rejected.'
}
if (Test-Path -LiteralPath $overlappingCatalogProbe) { throw 'The overlap check unexpectedly wrote scratch files.' }
Write-Output "Rejected before any write: '$overlappingCatalogProbe' overlaps '$applicationInventory'; the path remains absent."
```

### Catalog setup or refresh

After the overlap and reparse-point checks pass, set up the catalog once or refresh it when needed. Normal operations reuse this shared catalog for the same Designer installation and application inventory. Repeat the reparse-point check immediately before writing the catalog.

```powershell
$catalogContext = Join-Path $catalog 'context.json'
$catalogDescription = Join-Path $catalog 'catalog.json'
Assert-NoReparsePointInPath $catalogContext
Assert-NoReparsePointInPath $catalogDescription
dotnet $cli catalog --pixel-home $pixelHome --applications $applicationInventory --out $catalog
```

The shared discovery cache uses `<PixelHome>\agent-temp\catalog\catalog-cache.json` as its inventory/format manifest and stores parsed metadata in separate files under `catalog-cache-apps\<native-app-guid>.json`. Paths are PixelHome-relative. A scoped refresh reads and updates only selected apps' metadata and capture trees. The default command scans the full inventory. For normal authoring, reuse this catalog and run `catalog` only when discovery is needed. Prefer a scoped lookup using all native application GUIDs registered in the selected project; this avoids scanning capture trees for unrelated installed apps. If a request uses several apps, pass all of their IDs together. Exact syntax:

```powershell
# Scope context assembly to the selected project's registered native app IDs.
$registeredAppIds = @('<native-application-id-1>', '<native-application-id-2>')
Assert-NoReparsePointInPath $catalogContext
Assert-NoReparsePointInPath $catalogDescription
dotnet $cli catalog --pixel-home $pixelHome --applications $applicationInventory --out $catalog --application-ids ($registeredAppIds -join ',')

# Force selected app and capture metadata to be reparsed even when size/time match.
Assert-NoReparsePointInPath $catalogContext
Assert-NoReparsePointInPath $catalogDescription
dotnet $cli catalog --pixel-home $pixelHome --applications $applicationInventory --out $catalog --application-ids ($registeredAppIds -join ',') --force-refresh true
```

When no project exists yet, or no registered app set can narrow the lookup, omit `--application-ids` for the full inventory. A scoped refresh retains cache files for unselected apps and writes a context containing every app in that scope. Keep the discovery cache shared. Snapshot its `context.json` into each operation folder and use that operation-local context for both plan and apply, so a later refresh cannot change the approved operation's context. Force refresh is for suspected same-size/same-timestamp edits. Refresh after application/capture changes or runtime settings that affect inventory discovery. `context.json` contains absolute paths, so rebuild once after moving the Designer installation. Reference-default changes are read during new project creation and do not need catalog refresh. Reuse the current context for operations that do not need discovery instead of invoking `catalog` before each plan.

### Control version selection and approval

Resolve control identity from the native application ID and control ID first, then select a capture. The selected project's `References.ref` pin selects that exact version. If it is missing or deleted, report the app, control, and pinned version and stop; never fall forward or replace the pin automatically. For an unpinned control, select the highest available non-deleted capture by numeric version comparison (`1.10.0.0` is newer than `1.2.0.0`); similarity score and string order do not choose versions. A versioned binding `<app-id>/<control-id>@<version>` names an explicit capture and must agree with the project pin or unpinned latest policy. Use the identity-only form `<app-id>/<control-id>` to follow the selected project's pin/latest policy. Reject disagreement between the binding's version and `controlVersion` or nested `ControlPath[].Version`; ask for a corrected workflow. Ask the user when identity is ambiguous.

Markdown fixture/case create and attach, scoped case edit, case regeneration, and fixture lifecycle plans record each selected app ID, control ID, version, existing-pin or proposed-pin status, screen, and capture SHA-256. Apply rechecks just those selected bindings against the live inventory, even with a saved operation context. Require a fresh plan if a selected capture disappears or becomes deleted, its content or screen association changes, or a newer version becomes the selected version for an unpinned control. Unrelated app/control changes alone do not invalidate approval. If an approval lacks capture evidence, create a new plan.

### One operation: plan, review, apply, read back

Only after the overlap checks pass, create the unique operation folder. Keep the Markdown draft, workflow JSON, saved approval, apply report, and readback together. Use new output filenames required by the CLI.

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

Place both inputs at their operation paths before planning. Copy them without changing the supplied originals:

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
if (-not (Test-Path -LiteralPath $draft -PathType Leaf) -or -not (Test-Path -LiteralPath $workflow -PathType Leaf)) {
    throw 'Do not plan until both operation inputs exist.'
}

Assert-NoReparsePointInPath $catalog
Assert-NoReparsePointInPath $operation
dotnet $cli case-attach-plan --project $nativeProject --version $version --fixture-id $fixtureId --case-id $caseId --markdown $draft --spec $workflow --context $operationContext --out $approval
```

**Stop after planning.** Inspect the saved plan, proposed writes, selected source, resolved pins, and diagnostics with the user. Wait for explicit user approval before running apply. If an input or project revision changes, create a new operation and plan.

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

For this example, all working files are under:

```text
<PixelHome>\agent-temp\operations\aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa\1.0.0.0\bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb\cccccccc-cccc-4ccc-8ccc-cccccccccccc\attach-stock-search-2026-11-19-01\
```

The corresponding shared catalog is `<PixelHome>\agent-temp\catalog\`. Omit fixture/case segments before those IDs exist, and omit the project segment before project creation. Keep each operation's draft, workflow JSON, approved plan, apply report, and readback together. Copy supplied QA inputs into the operation folder when needed without replacing the user's originals. Use the CLI's existing `--out` options for the catalog directory and new output files, for example `case-attach-plan --out $approval`, `case-attach-apply --plan $approval --out $applyReport`, and `spec-read --out $readback`. Reports and plans must remain outside the native project and outside the configured application and automation inventories.

Reuse the shared catalog for the same installation and application inventory. Refresh it by rerunning `catalog` when the inventory, captures, or settings that affect catalog discovery change. Its `context.json` contains absolute inventory paths and no project reference defaults, so rebuild the catalog once after moving the Designer installation. A change to `defaultEditorReferences`, `defaultCodeReferences`, `defaultScriptReferences`, `defaultScriptImports`, or `whiteListedReferences` takes effect on the next new scaffold/export using the existing catalog; no refresh is needed. Scaffold reuse uses that same current reference calculation. Existing projects retain their saved `References.ref`; verification checks those saved paths against the selected runtime.

After apply succeeds and `spec-read` confirms the result, offer scratch cleanup and wait for the user's confirmation. Resolve and verify that the target is exactly the operation folder built for the selected project, version, fixture, case, and operation beneath `agent-temp\operations`; do not target the operations parent. Run `Assert-NoReparsePointInPath` on the resolved target immediately before cleanup and stop if any component is a junction or symlink. Preserve a QA draft that has no other copy by leaving that file in place and removing only the other generated files. Never remove the shared catalog or native project.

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

For a new local app, call `application-ensure` with `--pixel-home`, its configured `--applications` inventory, logical `--alias`, plugin, name, URL, browser, screen names, and a JSON `--out`. Read the returned application ID and screen ID map. Bind a newly created screen with the ID returned by that command. Do not infer a screen ID from its display name or capture one before the screen exists.

If `resolve-controls` returns `CONTROL_CAPTURE_REQUIRED`, send QA the named app, screen, blocked step key, and target description. After capture, refresh with `catalog` and resubmit the **same request file**. Treat ambiguous matches as a QA choice; do not guess.

## Build, run, and update

The supported optional component plugins are `Pixel.Automation.Window.Management.Components`, `Pixel.Automation.Windows.Shell`, `Pixel.Automation.CloudFile`, and `Pixel.Automation.Assertions.Components`. Select the intended `pixel-design.exe` and derive PixelHome from its parent; the CLI reads plugin availability and component schemas from that installation's `Plugins.json` and `Plugins` directory. Use `--pixel-home` for `catalog` and `compile-plan`, or a context created from the same installation for commands that accept `--context`. Refresh the shared catalog after changing installations, plugin builds, or the app/capture inventory; otherwise reuse it. Window Management, Windows Shell, and CloudFile actions can be placed directly in native `AutomationSpec` step lists without an application sequence. Assertions can use an existing captured control inside its application sequence, or an explicit `TargetControl` argument for a control already found by the workflow. Run these actions with a Pixel runtime that has the corresponding plugins enabled. Keep the existing project-reference rule: plugin types used in data models and scripts need their assembly in the project's relevant saved references. New projects read configured references from the selected installation; configure references for existing projects through Designer before applying.

For a project that should appear in Designer, read the selected runtime's `automationDirectory` setting and resolve relative values against `PixelHome`; preserve absolute values. Put the `scaffold --out` or `export --out` staging directory in the current operation folder, outside the resolved automation inventory. These commands produce a package containing `Automations/<project-id>`. Verify the generated project, then, if the user requested installation in Designer, place the inner `<project-id>` directory directly under the resolved automation directory. Check that the destination does not already exist and stop if it does. Use the installed native directory for subsequent commands and return that path to the user. For example, with the default setting, **Bing Demo** belongs at `<PixelHome>/Automations/<project-id>`; the display name belongs in project metadata.

Project creation builds `References.ref` from the selected PixelHome's current reference settings and only the application types named by the project. Reference-default changes need no catalog refresh; the next new project reads them. Verification and existing-project operations use the project's saved references.

Compile the plan with `compile-plan`, inspect the result with `validate`, write the native project with `export`, then check it with `verify`. Select the project version, fixture, and case explicitly in `run-local`. If captures are in a separate staged inventory, pass `--applications DIR`; the command still uses the selected runner's normal executable and copies only referenced apps into its isolated workspace.

Read both the CLI exit code and JSON outcome/rows. The negative quickstart run uses the same compiled project and three valid input rows as the pass run. The loopback fixture changes only the observed input value to `wrong@example.invalid`; the assertion remains `@pixel[.]invalid` for the declared `contains "@pixel.invalid"` check. Expect `assertionFailure`, three failed rows mapped to `enter-email` / `email-domain`, and three per-row teardown records.

For a scenario update, provide the full replacement case under its existing case key and include the same structured `scenarioChecks`. Use `project-update-plan`, review the changed native files and scenario edits, then apply that plan with `project-update-apply`. The quickstart updates one case in a fresh export that also has a sibling case; it checks that the native case ID stays stable and that the sibling `.proc` and `References.ref` hashes do not change.

## Temporary authoring metadata

Use the `agent-temp\catalog` directory explicitly with `verify --context` when checking runtime references. Keep each plan, apply report, and readback under its operation directory. The CLI caches application aliases under the system temporary directory in `PixelAutomation/Authoring`. If the cache is cleared, use a unique application name or the native application ID. Custom aliases may need to be supplied again.

Case bindings, assertion baselines, and provenance live in the native version’s `Temp` directory. Designer may clear it during compilation. Legacy metadata at the project or version root remains readable until a successful authoring update migrates it into `Temp`; that update removes the superseded legacy files in the same recoverable write transaction. If the transaction fails, the prior metadata is restored. Once migrated, clearing `Temp` cannot resurrect an older mapping or baseline. Native failures remain in `run-local` reports even when scenario mapping is unresolved.

After `Temp` is cleared, supply native fixture and test IDs and plan a fresh update. The plan explicitly reports `scenarioBaselineUnavailable: true` when no previous assertion definitions are stored. Supply a **nonempty, valid** `previousScenarioChecks` list when QA has the prior definitions. Those definitions support comparison only when the proposed list is also present and shares at least one check key. If the proposed list is omitted, empty, or disjoint, the plan still requires `acknowledgeMissingScenarioBaseline: true`; the acknowledgment means QA accepts that the prior assertions cannot be compared. When both lists are present, inspect `removedScenarioCheckKeys` and `addedScenarioCheckKeys` in the plan so removals and additions are explicit. Shared keys are compared for changes to `expected` and `comparison`. An empty prior list is not evidence, and malformed prior checks are rejected with a field-specific diagnostic. Plan with the same request that will be applied, review `scenarioEdits`, `scenarioReviewRequired`, `scenarioBaselineUnavailable`, `scenarioBaselineEvidenceSupplied`, `scenarioBaselineAcknowledged`, and the added/removed key lists, then apply that exact request and plan. A generic review flag does not replace the acknowledgment or prior definitions. The acknowledgment and supplied definitions are included in the request hash and approved plan; changing or removing them after review is rejected without project writes.

There are two valid zero-write apply flows. Reapplying the **exact original request and approved plan** is an idempotent replay validated against the receipt written by the successful apply, including its recorded file path/operation digest and reviewed check-key changes. Alternatively, create a **fresh plan after the update** at the current project revision; it should have an empty `changes` list and can be applied successfully with zero writes. A stale plan or altered reviewed paths, operations, check-key lists, or scenario approval still fails with a structured diagnostic and leaves project files unchanged.

## Generated C# and data models

Write readable C# in both model files and scripts. Use normal line breaks and four-space indentation, put each property and statement on its own line, and put each top-level model class in a file named for the class. The JSON input should preserve those line breaks with `\n` escapes.

Generated component scripts and scripted arguments live next to the process that owns them. Case scripts go under `TestCases/<fixture-id>/<case-id>/`, and fixture setup and teardown scripts go under `TestCases/<fixture-id>/`. Use `Scripts/` for reusable scripts and project environment scripts. Native script references are relative to the project version directory.

Keep the default `ProcessDataModel.cs` for environment state. For test input rows, reuse an existing row model only if its properties and types match the scenario. Otherwise generate a named model such as `BingSearchRow.cs` with a `SearchFor` property, and select that type in the data source. When creating a scaffold ahead of its tests, include known row models in the initial scaffold. The current CLI cannot add model files through project append or case update. If a later scenario needs a new model, tell the user that it must be added separately before continuing.

## Call Playwright directly from a script step

Use **Script File (async)** in Designer for an async Playwright call that the available Pixel components do not cover. Put the action inside a sequence bound to the intended Playwright application. Run it after Pixel launches the application and before teardown. The async actor passes the live application and the current component to the script. Designer generates this delegate template when you open the script for editing:

```csharp
async Task ExecuteAsync(IApplication application, IComponent current)
{
    if (application is WebApplication pwApp)
    {
        IPlaywright pw = pwApp.Playwright;
        IBrowserContext context = pwApp.ActiveContext;
        IPage page = pwApp.ActivePage;
        IBrowser browser = pwApp.Browser;
    }

    await Task.CompletedTask;
}
return ((Func<IApplication, IComponent, Task>)ExecuteAsync);
```

This example retrieves the four interfaces. `References.ref` supplies the Playwright assembly references and namespace imports for a configured Playwright project, so the Designer script needs no extra `#r` or `using` directives. The objects are populated by launch and cleared by close.

For CLI authoring, add an action like this to the application sequence's `actions` in the `WorkflowPlan`. Use `scriptBody` for the C# statements. `compile-plan` generates the wrapper, exposes the cast application as `web`, and writes the full delegate to `scripts.ScriptFile` in the compiled spec.

```json
{
  "key": "save-with-playwright",
  "component": "Pixel.Automation.Scripting.Components.ExecuteAsyncScriptActorComponent",
  "scriptBody": "var page = web.ActivePage ?? throw new InvalidOperationException(\"Launch the Playwright application before this step.\");\nawait page.GetByRole(AriaRole.Button, new() { Name = \"Save\" }).ClickAsync();"
}
```

Use the observed role and accessible name from the target app in place of the example's `Save` button. The next normal Pixel action can use the same page and session. If the script switches to another page in the current context and later Pixel actions should use it, assign that page to `web.ActivePage`. Leave the lifetime of the browser and context opened by Pixel to Pixel's teardown.

Use the Playwright **.NET** API documentation for the version installed with the target runtime. This checkout pins `Microsoft.Playwright` to `1.64.1`. Check each API's availability, and use the app's observed UI to choose locators. See the [Playwright entry point](https://playwright.dev/dotnet/docs/api/class-playwright), [Browser](https://playwright.dev/dotnet/docs/api/class-browser), [BrowserContext](https://playwright.dev/dotnet/docs/api/class-browsercontext), and [Page](https://playwright.dev/dotnet/docs/api/class-page) references.

With a prepared catalog context, compile, validate, and export the complete workflow. Point `$nativeProject` at the exported `Automations/<project-id>` directory. Keep the application registered in the project and use its native launch and teardown actions in the workflow.

```powershell
dotnet $cli compile-plan --plan $workflowPlan --out $spec
dotnet $cli validate --spec $spec --context $context --out $validationOutput
dotnet $cli export --spec $spec --context $context --out $exportDirectory
dotnet $cli run-local --project $nativeProject --version $version --fixture $fixtureId --case $caseId --runner $runner --applications $applicationInventory --workspace $workspace --out (Join-Path $workspace 'result.json')
```

## Lifecycle scope

Map profile `perDataRow` setup/teardown to Pixel fixture `Setup`/`TearDown`. Pixel fixture `OneTimeSetUp`/`OneTimeTearDown` run once for a fixture; environment setup/teardown wrap the selected run. Keep the scenario's lifecycle wording aligned with the profile and generated plan.

Prefabs remain deferred for this release exercise. Keep credentials out of scenario and profile documents.
