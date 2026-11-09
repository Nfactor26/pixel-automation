# Pixel Identity authoring smoke

This is a small, reproducible local proof of the `WorkflowPlan` → native project path. It uses the saved Pixel Identity application and capture IDs, with a local fixture that provides matching Register and Email controls. It does not contact external services.

## Prepare a disposable .NET 10 workspace

Run from the repository root in PowerShell. The commands copy the built .NET 10 Designer runtime and captured app inventory into a disposable authoring workspace. The normal runner has its own disposable runtime directory because it uses its current directory for native paths. If the .NET 10 installation has no Pixel Identity app, the commands stage its saved app folder from the .NET 8 inventory inside the disposable workspace.

```powershell
$sourceRuntime = (Resolve-Path '.builds/Debug/Designer/net10.0-windows').Path
$workspace = Join-Path $env:TEMP 'pixel-identity-authoring-smoke'
if (Test-Path $workspace) { Remove-Item $workspace -Recurse -Force }
New-Item -ItemType Directory -Path $workspace | Out-Null
Copy-Item $sourceRuntime (Join-Path $workspace 'worker') -Recurse
$worker = Join-Path $workspace 'worker'
$appId = '6f039b87-ec93-44c6-bfdf-78c0e7a1b20b'
if (-not (Test-Path (Join-Path $worker "Applications/$appId"))) {
    $sourceApp = Join-Path (Resolve-Path '.builds/Debug/Designer/net8.0-windows/Applications').Path $appId
    if (-not (Test-Path $sourceApp)) { throw "Pixel Identity capture inventory is missing: $sourceApp" }
    Copy-Item $sourceApp (Join-Path $worker 'Applications') -Recurse
}
$appFile = Get-ChildItem (Join-Path $worker "Applications/$appId") -Filter '*.app' -Recurse | Select-Object -First 1
$appMetadata = Get-Content $appFile.FullName -Raw | ConvertFrom-Json
$appMetadata.ApplicationDetails.TargetUri = 'http://localhost:45432/pauth'
$appMetadata | ConvertTo-Json -Depth 100 | Set-Content -Encoding utf8 $appFile.FullName
```

The selected `--pixel-home` and `--applications` paths must share the authoring workspace root. The CLI rejects an application inventory outside `--pixel-home`, and export rejects app or capture files outside that inventory. This ensures generated native references use portable paths such as `Applications/<app-id>/...`.

## Start the local fixture

In a second PowerShell window, run:

```powershell
pwsh -NoProfile -File examples/authoring/pixel-identity-fixture/serve.ps1
```

Leave it running while using the normal runner. The disposable app metadata points to `http://localhost:45432/pauth`; the fixture serves `/pauth` with a Register link and `/register` with an input named `Input.Email`, matching the saved capture selectors. Stop it with Ctrl+C.

## Compile, validate, export, and verify

Back in the repository-root PowerShell window:

```powershell
$context = Join-Path $workspace 'context'
$compiled = Join-Path $workspace 'pixel-identity-smoke.json'
$validation = Join-Path $workspace 'validation'
$export = Join-Path $workspace 'export'
$verification = Join-Path $workspace 'verification'
dotnet run --project src/Pixel.Automation.Authoring.Cli -- catalog --pixel-home $worker --applications (Join-Path $worker 'Applications') --out $context
dotnet run --project src/Pixel.Automation.Authoring.Cli -- compile-plan --plan examples/authoring/pixel-identity-smoke-plan.json --out $compiled
dotnet run --project src/Pixel.Automation.Authoring.Cli -- validate --spec $compiled --context $context --out $validation
dotnet run --project src/Pixel.Automation.Authoring.Cli -- export --spec $compiled --context $context --out $export
$project = Get-ChildItem (Join-Path $export 'Automations') -Directory | Select-Object -First 1
dotnet run --project src/Pixel.Automation.Authoring.Cli -- verify --project $project.FullName --out $verification
```

Each command should exit 0. `catalog` should discover the Pixel Identity app and its controls. `validate` and `export` should report success, and `verify` should accept the native project. The exported native application reference is relative to the workspace. `compile-plan` output is the `AutomationSpec` consumed by the existing validate/export commands.

Keep each top-level model class in its own `dataModels` source entry. The smoke spec uses `ProcessDataModel.cs` and `RegistrationRow.cs`; test data code can still refer to `RegistrationRow` by its namespace-qualified type name.

## Package for the disposable normal runner

The normal runner imports a zip whose root has `Applications` and `Automations` directories. Package the exported project with its application capture inventory:

```powershell
$runnerSource = (Resolve-Path '.builds/Debug/Runner/net10.0-windows').Path
$runnerWorker = Join-Path $workspace 'runner-worker'
Copy-Item $runnerSource $runnerWorker -Recurse
New-Item -ItemType Directory -Path (Join-Path $runnerWorker 'Applications') -Force | Out-Null
Copy-Item (Join-Path $worker "Applications/$appId") (Join-Path $runnerWorker 'Applications') -Recurse
$packageRoot = Join-Path $workspace 'package'
New-Item -ItemType Directory -Path (Join-Path $packageRoot 'Applications') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $packageRoot 'Automations') -Force | Out-Null
Copy-Item (Join-Path $runnerWorker "Applications/$appId") (Join-Path $packageRoot 'Applications') -Recurse
Copy-Item $project.FullName (Join-Path $packageRoot 'Automations') -Recurse
$package = Join-Path $workspace 'suite.zip'
Compress-Archive -Path (Join-Path $packageRoot '*') -DestinationPath $package
```

Run only from the disposable worker directory because `run with-import` replaces runtime application and automation directories:

```powershell
Push-Location $runnerWorker
try { .\pixel-run.exe run with-import $package 'true' 'InitializeDefault()' }
finally { Pop-Location }
```

Inspect the normal runner summary and per-row log. Its process exit code alone is insufficient to determine test success. The named case is `Email input and conditional file operation`; both `alpha@pixel.invalid` and `beta@pixel.invalid` rows should pass, exercising both branches.

## Append a fixture or test to a native project

Use an active local project version. Save the following as `append.json` next to your catalog output. The `empty` source supplies one row. For data-driven cases, provide `dataSources` and set each test's `dataSource` to a source key. Row types must already exist in the target version's data model.

```json
{
  "schemaVersion": 1,
  "fixtures": [{
    "key": "smoke-fixture",
    "name": "Smoke fixture",
    "tests": [{
      "key": "smoke-case",
      "name": "Smoke case",
      "dataSource": "empty",
      "steps": [{
        "key": "smoke-log",
        "component": "Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent",
        "scripts": { "ScriptFile": "System.Console.WriteLine(\"Smoke case ran\");" }
      }]
    }]
  }]
}
```

```powershell
$project = 'C:\disposable\Automations\<project-id>'
$context = 'C:\disposable\catalog'
$request = 'C:\disposable\append.json'
$plan = 'C:\disposable\append-plan.json'
$applied = 'C:\disposable\append-applied.json'
$target = @('--project', $project, '--version', '1.0.0.0', '--spec', $request, '--context', $context)
dotnet run --project src/Pixel.Automation.Authoring.Cli -- project-plan @target --out $plan
Get-Content $plan
dotnet run --project src/Pixel.Automation.Authoring.Cli -- project-apply @target --plan $plan --out $applied
```

Without `--fixture`, the fixture and its tests are added together. To add tests to an existing fixture, give the new cases and steps fresh keys, omit fixture lifecycle edits, and add `--fixture <native-fixture-id>` to both commands. Fixture IDs are registered in the version's `References.ref`. An application used in the request must already be in the project's application pool and be listed in the request's `applications`.

Plan and apply verify a staged copy. Plan lists project-relative paths to add or update. Apply checks that the request and native version still match the reviewed plan. Use a new report path outside the project for each command.

## Update one test case

Supply exactly one fixture block with one test. Keep the test's logical `key` across edits and provide the complete replacement test steps and initializer. Leave `dataSource` blank to reuse its native source. To change the rows, supply one matching `dataSources` entry and name its key in `dataSource`. The previous source stays available to other cases.

On the first update, select the native fixture and test IDs. The successful apply saves the mapping in the selected version's `.pixel-authoring-cases.json`. Subsequent updates with the same case key can omit both IDs.

```powershell
$request = 'C:\disposable\update.json'
$plan = 'C:\disposable\update-plan.json'
$applied = 'C:\disposable\update-applied.json'
$target = @('--project', $project, '--version', '1.0.0.0', '--spec', $request, '--context', $context)
$adopt = @('--fixture', '<native-fixture-id>', '--test', '<native-test-id>')
dotnet run --project src/Pixel.Automation.Authoring.Cli -- project-update-plan @target @adopt --out $plan
Get-Content $plan
dotnet run --project src/Pixel.Automation.Authoring.Cli -- project-update-apply @target @adopt --plan $plan --out $applied
```

An identical replay against the same native state reports zero changes. If Designer edits the project between planning and applying, create a new plan after reviewing the live changes. The authoring lock serializes CLI writers. When applying, close Designer or leave the project idle until the write completes.

If an interrupted write leaves a journal, run `project-recover --project DIR` before continuing. Recovery restores the recorded bytes and preserves files that have a conflicting edit by returning `RECOVERY_CONFLICT` for inspection.

## Files

- `pixel-identity-smoke-plan.json` is the planning-oriented workflow input.
- `pixel-identity-smoke.json` is the existing native `AutomationSpec` reference and retained compatibility artifact.
- `pixel-identity-fixture/serve.ps1` serves the deterministic local pages.
- `playwright-fixture/` and `fresh-workflows/` are separate authoring examples.

T02 Designer and normal-runner evidence, including the actual per-row result, is recorded in [the T02 verification handoff](../../docs/t02-verification-handoff.md). The Designer check already passed; no new UI check is required for this follow-up.
