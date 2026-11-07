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

## Files

- `pixel-identity-smoke-plan.json` is the planning-oriented workflow input.
- `pixel-identity-smoke.json` is the existing native `AutomationSpec` reference and retained compatibility artifact.
- `pixel-identity-fixture/serve.ps1` serves the deterministic local pages.
- `playwright-fixture/` and `fresh-workflows/` are separate authoring examples.

T02 Designer and normal-runner evidence, including the actual per-row result, is recorded in [the T02 verification handoff](../../docs/t02-verification-handoff.md). The Designer check already passed; no new UI check is required for this follow-up.
