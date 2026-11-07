# T02 verification handoff

## Changes completed

- `ProjectExporter` keeps UIA components in the reflected catalog but rejects a UIA component when its enclosing application sequence uses a non-UIA application. The diagnostic code is `UIA_APPLICATION_REQUIRED` and carries the blocked step key.
- The authoring test suite covers that rejection. The catalog test still resolves a UIA action.
- The saved smoke example now uses the Pixel Identity Email capture that exists in the source inventory: `d550e9a2-8d5c-400b-bcc5-4ddd16d070d2@1.0`.
- The example README now uses the .NET 10 Designer installation and documents migrating the Pixel Identity application/captures into a disposable .NET 10 inventory when that inventory does not already contain them.

## Verification completed

Test command:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj -v:q
```

Result: 29 passed, 0 failed.

The smoke run used disposable local files under:

```text
C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a
```

The .NET 10 runner installation was copied to `worker`; the Pixel Identity application metadata and captures were copied into `worker\Applications`, and the app URL/button selector were adjusted in that disposable copy for a local two-page web fixture. Runner settings in the worker were changed to offline mode with an empty persistence endpoint. A local static server served the fixture pages.

Commands run from the repository root for discovery, validation, export and native verification:

```powershell
dotnet run --project src/Pixel.Automation.Authoring.Cli -- catalog --pixel-home C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\worker --applications C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\worker\Applications --out C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\context-runner
dotnet run --project src/Pixel.Automation.Authoring.Cli -- validate --spec examples/authoring/pixel-identity-smoke.json --context C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\context-runner --out C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\validate-runner
dotnet run --project src/Pixel.Automation.Authoring.Cli -- export --spec examples/authoring/pixel-identity-smoke.json --context C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\context-runner --out C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\export-runner
dotnet run --project src/Pixel.Automation.Authoring.Cli -- verify --project C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\export-runner\Automations\769d4948-81b7-f467-e092-926269188a9e --out C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\verify
```

All four operations returned success. The catalog discovered 1 application and 21 control versions. The normal Pixel runner was invoked from the disposable `worker` directory:

```powershell
.\pixel-run.exe run with-import C:\Users\Nish26\AppData\Local\Temp\pixel-agent-t02-be365907685b4a3ca64a88491f10cb4a\suite-runner.zip 'true' 'InitializeDefault()'
```

Process exit code was 0. The runner summary reported 2 passed, 0 failed, total session time 5.093 seconds. The worker log `worker\logs\Pixel-Automation-20261107.txt` provides row-level evidence:

| Data row | Evidence | Result |
| --- | --- | --- |
| `alpha@pixel.invalid` | Filled and read back the same value; conditional branch evaluated true; test case completed with `Success` in 2.747 s. | Passed |
| `beta@pixel.invalid` | Filled and read back the same value; conditional branch evaluated false; test case completed with `Success` in 2.346 s. | Passed |

The native runner returned zero, so the displayed counts and per-row logs—not exit code alone—were used to determine the result.

The generated native tree was compared with the Designer-authored Pixel Identity project at `.builds/Debug/Designer/net8.0-windows/Automations/4fb10aa0-c445-4080-90a6-bee3ca16128d/1.0.0.0`. Both use the expected `Automation.proc`, `References.ref`, `DataModel`, `Scripts`, `TestCases`, and `TestData` layout. In both trees, each fixture has its own metadata and `.proc`, and each test is nested under its fixture with its own `.test`, `.proc`, and script. The generated project additionally has its generated model and per-test scripts; the Designer-authored reference has a compiled temporary model assembly. This is a filesystem compatibility comparison; opening the generated project in Designer is still outstanding.

## Designer result

After the user allowed the Python network prompt, Pixel Designer .NET 10 was restarted from `.builds/Debug/Designer/net10.0-windows`. Its Projects list showed **Generated Pixel Identity Smoke**. Opening it displayed a `Generated Pixel Identity Smoke` document with its `Automation Process` root in the workflow editor. The referenced Pixel Identity application also appeared in Application Explorer. This completes T02's manual Designer-open check.

The Designer copy is staged under `.builds/Debug/Designer/net10.0-windows/Automations/769d4948-81b7-f467-e092-926269188a9e`; its disposable app/capture metadata is under `.builds/Debug/Designer/net10.0-windows/Applications/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b`. The independent runner result is recorded above. These checks validate Pixel compatibility; they do not measure how well a model can infer configurations from the authoring docs/catalog. T03 remains the next task after review.

## R01 follow-up · T02 fixes

### Changes

- `src/Pixel.Automation.Authoring/AuthoringContext.cs` now validates that the application inventory is inside the selected `PixelHome`, and every application and capture resource path is inside that inventory. The CLI catalog command and exporter use the same boundary check. Diagnostics are `INVENTORY_OUTSIDE_WORKSPACE`, `RESOURCE_OUTSIDE_INVENTORY`, or `WORKSPACE_ROOT_REQUIRED`, with the relevant path and remediation.
- `src/Pixel.Automation.Authoring/ProjectExporter.cs` keeps an existing nested diagnostic step key and uses its enclosing step key only when the nested diagnostic has no key.
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/SequenceScopeTests.cs` checks separate roots are rejected, application and capture paths outside inventory are rejected, a generated application reference is `Applications/<app-id>/...`, and a nested UIA incompatibility identifies `invoke`. UIA catalog coverage remains in `AuthoringTests.CatalogueIncludesWindowsUiaAndCoreWorkflowComponents`.
- `examples/authoring/pixel-identity-smoke-plan.json` provides a `WorkflowPlan` for the same named smoke case. `examples/authoring/pixel-identity-fixture/serve.ps1` serves the matching Register link and Email input on loopback port 45432. The README now documents a disposable .NET 10 authoring workspace, compile-plan → validate → export → verify, runner package layout, and normal runner invocation. Stale POC verification notes were removed and the prior T02 Designer/runner evidence is linked here.

### Verification commands and results

Authoring test suite:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj -v:q
```

Result: 30 passed, 0 failed.

The final CLI and runtime check used disposable data at:

```text
C:\Users\Nish26\AppData\Local\Temp\pixel-t02-followup-dadd1781743f488db80a8e5fad9777ca
```

The authoring workspace was a copy of `.builds/Debug/Designer/net10.0-windows` under `worker`; the normal runtime was a copy of `.builds/Debug/Runner/net10.0-windows` under `runner-worker`. Pixel Identity app metadata and controls were staged in the authoring inventory, with its target URL changed only in the disposable copy to `http://localhost:45432/pauth`. The loopback fixture was served by `examples/authoring/pixel-identity-fixture/serve.ps1` on port 45432. The runner package zip contained `Applications/<app-id>` and the exported `Automations/<project-id>`.

Commands executed:

```powershell
$base = 'C:\Users\Nish26\AppData\Local\Temp\pixel-t02-followup-dadd1781743f488db80a8e5fad9777ca'
$appFile = Get-ChildItem "$base\worker\Applications\6f039b87-ec93-44c6-bfdf-78c0e7a1b20b" -Filter '*.app' -Recurse | Select-Object -First 1
$metadata = Get-Content $appFile.FullName -Raw | ConvertFrom-Json
$metadata.ApplicationDetails.TargetUri = 'http://localhost:45432/pauth'
$metadata | ConvertTo-Json -Depth 100 | Set-Content -Encoding utf8 $appFile.FullName
dotnet run --project src/Pixel.Automation.Authoring.Cli -- catalog --pixel-home "$base\worker" --applications "$base\worker\Applications" --out "$base\context-45432"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- compile-plan --plan examples/authoring/pixel-identity-smoke-plan.json --out "$base\pixel-identity-smoke-45432.json"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- validate --spec "$base\pixel-identity-smoke-45432.json" --context "$base\context-45432" --out "$base\validate-45432"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- export --spec "$base\pixel-identity-smoke-45432.json" --context "$base\context-45432" --out "$base\export-45432"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- verify --project "$base\export-45432\Automations\769d4948-81b7-f467-e092-926269188a9e" --out "$base\verify-45432"
pwsh -NoProfile -File examples/authoring/pixel-identity-fixture/serve.ps1
# The fixture command ran in a second shell while the runner was active.
Copy-Item (Resolve-Path '.builds/Debug/Runner/net10.0-windows').Path "$base\runner-worker" -Recurse
New-Item -ItemType Directory -Path "$base\runner-worker\Applications" -Force | Out-Null
Copy-Item "$base\worker\Applications\6f039b87-ec93-44c6-bfdf-78c0e7a1b20b" "$base\runner-worker\Applications" -Recurse -Force
$packageRoot = "$base\package-45432"
New-Item -ItemType Directory -Path "$packageRoot\Applications" -Force | Out-Null
New-Item -ItemType Directory -Path "$packageRoot\Automations" -Force | Out-Null
Copy-Item "$base\runner-worker\Applications\6f039b87-ec93-44c6-bfdf-78c0e7a1b20b" "$packageRoot\Applications" -Recurse -Force
Copy-Item "$base\export-45432\Automations\769d4948-81b7-f467-e092-926269188a9e" "$packageRoot\Automations" -Recurse
Compress-Archive -Path "$packageRoot\*" -DestinationPath "$base\suite-45432.zip"
Push-Location "$base\runner-worker"
.\pixel-run.exe run with-import "$base\suite-45432.zip" 'true' 'InitializeDefault()'
Pop-Location
```

`catalog` discovered 2 applications and 23 control versions. `compile-plan` produced one fixture. `validate`, `export`, and `verify` each succeeded with no diagnostics. The generated `Automation.proc` contains the portable reference `Applications/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b.app`. The normal runner exited 0 and reported 2 passed, 0 failed, total session time 5.069 seconds.

| Data row | Runner log evidence | Result |
| --- | --- | --- |
| `alpha@pixel.invalid` | Value filled and read back; case completed `Success` in 2.735 s; conditional delete branch executed. | Passed |
| `beta@pixel.invalid` | Value filled and read back; case completed `Success` in 2.334 s; conditional keep-file branch executed, then cleanup script removed it. | Passed |

The authoritative log is `<workspace>\runner-worker\logs\Pixel-Automation-20261107.txt`; the fixture startup log confirms port 45432. Runner exit code alone was not treated as the result.

### Remaining blocker and boundary

No implementation blocker remains for this follow-up. The Designer check already passed in the original T02 handoff; no new UI check was needed. This is ready for R01 re-review. Stop here before T03.

## R01 final verification rerun

The runtime inventory check reads `applicationDirectory` from the selected runtime's `appsettings.json` and requires the catalog directory to resolve to that location. Path containment rejects reparse points on the inventory and app/capture resource paths. New regression cases cover a nested inventory with a diagnostic naming the expected path and a Windows junction escaping the workspace. The package command above now has a standalone `Push-Location` line.

Authoring tests:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj -v:q
```

Result: 32 passed, 0 failed.

Fresh disposable workspace: `C:\Users\Nish26\AppData\Local\Temp\pixel-t02-final-793c010787aa41d994dc330d8b016f22`.

```powershell
$base = 'C:\Users\Nish26\AppData\Local\Temp\pixel-t02-final-793c010787aa41d994dc330d8b016f22'
$worker = "$base\worker"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- catalog --pixel-home $worker --applications "$worker\Applications" --out "$base\context"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- compile-plan --plan examples/authoring/pixel-identity-smoke-plan.json --out "$base\spec.json"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- validate --spec "$base\spec.json" --context "$base\context" --out "$base\validate"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- export --spec "$base\spec.json" --context "$base\context" --out "$base\export"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- verify --project "$base\export\Automations\769d4948-81b7-f467-e092-926269188a9e" --out "$base\verify"
```

All commands succeeded. Catalog found 2 applications and 23 controls. Verify returned success with no diagnostics. The exported `Automation.proc` reference is `Applications/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b.app`.

The project and application inventory were zipped and run from a copied `.builds/Debug/Runner/net10.0-windows` directory using:

```powershell
Push-Location "$base\runner-worker"
.\pixel-run.exe run with-import "$base\suite.zip" 'true' 'InitializeDefault()'
Pop-Location
```

Runner exit code: 0. Log: `$base\runner-worker\logs\Pixel-Automation-20261107.txt`.

| Data row | Run log evidence | Result |
| --- | --- | --- |
| `alpha@pixel.invalid` | Filled and read back; case completed `Success` in 2.758 s. | Passed |
| `beta@pixel.invalid` | Filled and read back; case completed `Success` in 2.350 s. | Passed |

The Designer open was confirmed manually during the original T02 check. No new UI validation was needed. R01 is ready for review, and work stops before T03.

## R01 final follow-up verification

Capture validation now requires each context capture path to match the native `ControlLoader` path `<applicationDirectory>/<app-id>/Controls/<control-id>/<version>/<control-id>.dat`. A misplaced capture fails with `CAPTURE_PATH_MISMATCH` and includes the expected full path. Catalog walks directories top-down and does not enter reparse-point directories, including child junctions. Regression tests cover a capture placed in an extra subfolder and a junction under `Applications` pointing outside the workspace.

Authoring test command and result:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj -v:q
```

33 passed, 0 failed.

Fresh disposable workspace: `C:\Users\Nish26\AppData\Local\Temp\pixel-t02-handoff-d1ed025f87d54d8698d08aba53be2318`.

```powershell
$base = 'C:\Users\Nish26\AppData\Local\Temp\pixel-t02-handoff-d1ed025f87d54d8698d08aba53be2318'
$worker = "$base\worker"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- catalog --pixel-home $worker --applications "$worker\Applications" --out "$base\context"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- compile-plan --plan examples/authoring/pixel-identity-smoke-plan.json --out "$base\spec.json"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- validate --spec "$base\spec.json" --context "$base\context" --out "$base\validate"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- export --spec "$base\spec.json" --context "$base\context" --out "$base\export"
dotnet run --project src/Pixel.Automation.Authoring.Cli -- verify --project "$base\export\Automations\769d4948-81b7-f467-e092-926269188a9e" --out "$base\verify"
```

All commands succeeded. Catalog found 2 applications and 23 controls. Verify succeeded with no diagnostics. The exported application reference remains portable as `Applications/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b.app`.

The smoke project and application inventory were packaged under `Applications/<app-id>` and `Automations/<project-id>`, then run from a copy of `.builds/Debug/Runner/net10.0-windows` with:

```powershell
Push-Location "$base\runner"
.\pixel-run.exe run with-import "$base\suite.zip" 'true' 'InitializeDefault()'
Pop-Location
```

The runner exited 0. Log file: `$base\runner\logs\Pixel-Automation-20261107.txt`.

| Data row | Actual runner evidence | Result |
| --- | --- | --- |
| `alpha@pixel.invalid` | Filled, read back, case completed `Success` in 2.745 s. | Passed |
| `beta@pixel.invalid` | Filled, read back, case completed `Success` in 2.342 s. | Passed |

The Designer check was completed manually during T02. This follow-up is ready for R01 re-review. T03 has not started.

## R01 final follow-up re-review handoff

### Fixes and regressions

- `AuthoringContext.Discover` now applies the same native capture path validator used for saved contexts as it discovers each `.dat` file. A misplaced capture throws `CAPTURE_PATH_MISMATCH` before the CLI writes `context.json` or `catalog.json`.
- Link-safe traversal checks the inventory/traversal root, each directory before descending, and each `.app` or `.dat` candidate before opening it. Reparse-point directories, including an app's `Controls` junction, and reparse-point files are skipped. Runtime reference discovery uses the same no-follow file enumerator.
- `ContextDiscoveryTests.CatalogDiscoveryRejectsCaptureInExtraSubfolderWithExpectedRuntimePath` covers the misplaced capture. `ContextDiscoveryTests.CatalogDiscoverySkipsControlsDirectoryJunctionBeforeReadingCaptures` covers a `Controls` junction. Both execute the same discovery path used by `catalog`; CLI probes below verify command exit and publication behavior.

### Verification

Authoring suite command and result:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj -v:q
```

35 passed, 0 failed, 0 skipped.

The CLI negative probe moved capture `036d00d9-74a2-4a9c-8a56-4ebc1c000a05.dat` below an extra `extra` directory under its version folder, then ran:

```powershell
dotnet run --no-build --project src/Pixel.Automation.Authoring.Cli -- catalog --pixel-home $probe --applications "$probe\Applications" --out $catalogOut
```

Actual result: exit 2 with `CAPTURE_PATH_MISMATCH`; the diagnostic named the expected native path `Applications/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b/Controls/036d00d9-74a2-4a9c-8a56-4ebc1c000a05/1.0/036d00d9-74a2-4a9c-8a56-4ebc1c000a05.dat`. `$catalogOut/catalog.json` did not exist.

The junction probe moved `Applications/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b/Controls` outside the inventory and recreated it as a junction, then ran:

```powershell
dotnet run --no-build --project src/Pixel.Automation.Authoring.Cli -- catalog --pixel-home $probe --applications "$probe\Applications" --out $catalogOut
```

Actual result: exit 0; the outside target contained 21 `.dat` captures and zero of those captures appeared in `context.json`. Catalog reported 2 applications and 2 remaining control versions.

Fresh successful workflow and runner data are in `C:\Users\Nish26\AppData\Local\Temp\pixel-r01-final-rerun-c2cef045acc5468bba6445f705d37604`. The worker was copied from `.builds/Debug/Designer/net10.0-windows`; the Pixel Identity app metadata was changed only in that disposable copy to use `http://localhost:45432/pauth`. The fixture was started with `pwsh -NoProfile -File examples/authoring/pixel-identity-fixture/serve.ps1`. Commands run from the repository root:

```powershell
$base = 'C:\Users\Nish26\AppData\Local\Temp\pixel-r01-final-rerun-c2cef045acc5468bba6445f705d37604'
$worker = Join-Path $base 'worker'
dotnet run --project src/Pixel.Automation.Authoring.Cli -- catalog --pixel-home $worker --applications (Join-Path $worker 'Applications') --out (Join-Path $base 'context')
dotnet run --project src/Pixel.Automation.Authoring.Cli -- compile-plan --plan examples/authoring/pixel-identity-smoke-plan.json --out (Join-Path $base 'spec.json')
dotnet run --project src/Pixel.Automation.Authoring.Cli -- validate --spec (Join-Path $base 'spec.json') --context (Join-Path $base 'context') --out (Join-Path $base 'validate')
dotnet run --project src/Pixel.Automation.Authoring.Cli -- export --spec (Join-Path $base 'spec.json') --context (Join-Path $base 'context') --out (Join-Path $base 'export')
dotnet run --project src/Pixel.Automation.Authoring.Cli -- verify --project (Join-Path $base 'export/Automations/769d4948-81b7-f467-e092-926269188a9e') --out (Join-Path $base 'verify')
```

Actual results: all five commands exited 0; catalog found 2 applications and 23 control versions; validate/export/verify succeeded without diagnostics. The generated `Automation.proc` uses the portable application reference `Applications/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b/6f039b87-ec93-44c6-bfdf-78c0e7a1b20b.app`.

The project and application folder were packaged at `$base/suite.zip` with `Applications/<app-id>` and `Automations/<project-id>` at the zip root, and run from the copied normal `.builds/Debug/Runner/net10.0-windows` runtime:

```powershell
Push-Location "$base\runner"
try { .\pixel-run.exe run with-import "$base\suite.zip" 'true' 'InitializeDefault()' }
finally { Pop-Location }
```

Actual runner exit code: 0; summary: 2 passed, 0 failed. Log: `$base\runner\logs\Pixel-Automation-20261107.txt`.

| Data row | Actual runner log evidence | Result |
| --- | --- | --- |
| `alpha@pixel.invalid` | Filled and read back; `Email input and conditional file operation` completed `Success` in 2.753 s. | Passed |
| `beta@pixel.invalid` | Filled and read back; `Email input and conditional file operation` completed `Success` in 2.363 s. | Passed |

The Designer open was confirmed manually during the original T02 check. No new UI check was needed. This handoff is ready for R01 re-review; stop before T03.
