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

## T03 implementation handoff for R02

### Contract decisions

- Added strict schema version 1 JSON records for `QaScenario` and `TargetProfile` in `src/Pixel.Automation.Authoring/ScenarioContracts.cs`. Scenario fields hold business intent, ordered instructions, named data inputs, preconditions, cleanup, and explicit expected outcomes. Profile fields hold environment, application alias/plugin bindings, launch settings, screen identities, and requested lifecycle scope. Neither contract contains native component definitions or locators.
- Agents normalize prose into the record. The library parses JSON with unknown-property rejection, validates required fields, duplicate keys, expected checks, application references and ambiguous multi-application step scope. Diagnostics carry JSON paths such as `steps[1].application`.
- The case key maps to the generated logical test key. Step keys map to `WorkflowPlan` instruction provenance and check keys map to generated assertions. Native component IDs remain generated implementation details. Profile changes preserve scenario keys and expected outcomes.
- Pixel fixture `Setup`/`TearDown` runs around each data row; fixture `OneTimeSetUp`/`OneTimeTearDown` runs once per fixture. The scenario/profile guide documents how those lifecycle requests lower to native fields.
- `examples/authoring/scenarios/billing-approve.json` is shared by two profiles, one Playwright staging profile and one Windows UIA QA profile. They bind `billing-portal` differently while preserving the same case, step, check, and expected value.

### Changed files

- `src/Pixel.Automation.Authoring/ScenarioContracts.cs`
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/ScenarioContractTests.cs`
- `examples/authoring/scenarios/billing-approve.json`
- `examples/authoring/profiles/billing-playwright.json`
- `examples/authoring/profiles/billing-uia.json`
- `examples/authoring/scenarios/README.md`
- `docs/t02-verification-handoff.md`

### Verification

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj -v:q
```

Result: 40 passed, 0 failed, 0 skipped. Tests cover parsing and binding the same scenario to both profiles, missing checks, duplicate keys, unknown fields, and ambiguous application scope. T03 stops here for R02 review. T04 has not started.

## T03 R02 follow-up

The follow-up rejects duplicate JSON properties before deserialization and reports explicit nulls with their JSON paths. V1 comparisons are `equals` and `contains` with string, number, or boolean expectations; `visible` and `present` with boolean expectations; and `count` with a nonnegative integer. Profiles now map a logical scenario application alias to a workspace alias or native application ID. Launch settings must be an object when present, and screen names are required. Pixel assigns screen IDs at screen creation, before controls are captured.

Added regressions for duplicate properties in both document kinds, `steps: [null]`, invalid operators and expected value types, malformed launch settings, blank screen names, and checked-in scenario/profile compatibility. The positive test reads the example files and confirms both bindings preserve case, step, and check keys and the expected outcome.

Verification command:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj -v:q
```

Result at the initial follow-up: 47 passed, 0 failed, 0 skipped. That run reported three nullable-analysis warnings; the warnings are resolved in the current follow-up run below. Changed files included `ScenarioContracts.cs`, `ScenarioContractTests.cs`, both example profiles, the scenario guide, and this handoff. Stop at R02 before T04.

### T03 R02 follow-up verification

Closed the malformed typed-input gaps in `Validate` and `ValidateBinding`. A null entry in `profile.Applications` reports `applications[0]`; a null `scenario.Applications` list reports `applications`. Duplicate-alias checks skip invalid profile entries, and binding returns the structural diagnostics without enumerating null lists or entries.

Comparison validation now reports unknown operators at `steps[1].checks[0].comparison`; missing and incompatible expected values report at `steps[1].checks[0].expected`. The checked-in example regression confirms both profiles successfully bind the same `billing-portal` logical alias to different workspace targets and preserve case key `billing.approve-pending-invoice`, step keys `open-invoice` and `approve`, check key `approved-status`, and expected value `Approved`.

Documented the T04 resolution rule: if both `workspaceAlias` and `nativeApplicationId` are supplied, they must resolve to the same application; a mismatch must produce a conflict diagnostic at the binding rather than silently preferring either identifier.

Verification command:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
```

Actual result: 50 passed, 0 failed, 0 skipped. The build emitted no warnings. An earlier run of the strengthened suite exposed an NUnit assertion issue in the target uniqueness check; the assertion was corrected and the full suite was rerun successfully.

Follow-up changes: `src/Pixel.Automation.Authoring/ScenarioContracts.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/ScenarioContractTests.cs`, `examples/authoring/scenarios/README.md`, and this handoff. The scenario and profile example files were read by the regression test and remain unchanged. Ready for R02 re-review; stop before T04.

### T03 R02 scenario-alias follow-up

Scenario validation now rejects null, empty, and whitespace application aliases at the indexed path `applications[i]`. Regression coverage verifies a typed `[null]` alias reports that path through both `Validate` and `ValidateBinding`, and that a whitespace alias is rejected by `ParseScenario` with the same path.

Verification command:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
```

Actual result: 52 passed, 0 failed, 0 skipped. The build emitted no warnings. Ready for R02 re-review; stop before T04.

## T04 implementation handoff

Added `application-ensure` to create a local Playwright application using Pixel's native `ApplicationDescription`, `WebApplication`, `ApplicationScreen`, and runtime JSON serializer. Application aliases are stored in `Applications/.authoring-aliases.json`; project application-pool registration remains separate. The command accepts explicit URL, browser, and screen names, returns native application and screen IDs, reuses IDs for repeated requests, and rejects plugin or launch conflicts. When both workspace alias and native ID are supplied, it checks that both resolve to the same application.

Regression tests verify native serialization/deserialization, screen persistence, stable ID reuse, new screen creation without changing prior screen IDs, and plugin/launch conflict diagnostics.

Verification commands:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
$w = 'C:\Users\Nish26\AppData\Local\Temp\pixel-t04-c5ff9b2afd194fbe888411a0290ea433'
$apps = Join-Path $w 'Applications'
dotnet run --project src/Pixel.Automation.Authoring.Cli -- application-ensure --applications $apps --alias portal --plugin playwright --name 'Billing Portal' --url https://billing.test --browser Chrome --screens Home,Invoices --out (Join-Path $w 'one.json')
dotnet run --project src/Pixel.Automation.Authoring.Cli -- application-ensure --applications $apps --alias portal --plugin playwright --name 'Billing Portal' --url https://billing.test --browser Chrome --screens Home,Invoices --out (Join-Path $w 'two.json')
```

Actual result: authoring suite 55 passed, 0 failed, 0 skipped. No warnings were emitted. Both CLI calls exited 0 and returned application ID `b1609d78-5429-42a8-be68-f161a1bc8576`; the second reported `created=false`. Screen IDs remained stable (`Home`: `ecbbad70-f005-4057-81a9-fb2236bf2ada`, `Invoices`: `64fd701a-c546-416f-a7b5-b17d6f827bfa`). A third call with `https://other.test` returned `APPLICATION_CONFLICT` naming changed launch settings. The test suite covers an incompatible plugin request. The workspace is disposable at the path above.

Manual Designer confirmation: user opened the disposable workspace and confirmed Designer lists the `Billing Portal` application with `Home` and `Invoices` screens. No control was present; this is expected because controls are captured manually after application and screen creation. T04 is complete; stop before T05.

### T04 review follow-up

Validated supplied `workspaceAlias` and `nativeApplicationId` bindings before invoking `Ensure`, so rejected requests do not mutate application files. `application-ensure` now requires `--pixel-home`, enforces the runtime's `Applications` inventory location, and checks application directory, file, and alias registry paths for links before reading or writing. Browser validation rejects undefined enum values, and launch URL comparisons include fragments. CLI help documents the actual command and both binding options.

Verification:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
```

Actual results: authoring suite 55 passed, 0 failed, 0 skipped. CLI build succeeded with 0 warnings and 0 errors. In disposable workspace `C:\Users\Nish26\AppData\Local\Temp\pixel-t04-final-cb549254359445e9a6935b363ce4fdf0`, repeated ensure calls returned the same application ID and the second reported `created=false`. An unsupported browser and mismatched alias/native ID each exited 2 and inventory hashes were unchanged. A separate junctioned inventory probe exited 2 with `WORKSPACE_LINK_NOT_ALLOWED`; the external target remained empty. CLI help displays `application-ensure`, `--workspace-alias`, and `--native-application-id`. Unit regressions cover stable app/screen IDs, adding screens, launch URL fragment conflicts, plugin conflicts, and unsupported browser values. The earlier manual Designer confirmation remains valid. Stop before T05.

### T04 four finding follow-up

`application-ensure` now calls `AuthoringContext.ResolveApplicationInventory`, the same T02 runtime inventory resolver used by authoring contexts. This resolver accepts runtime JSON comments and trailing commas. The CLI still validates workspace containment and rejects a selected inventory that differs from the configured runtime path. The rooted registry regression now stores an absolute external path stem without `.app`, with a valid native application at `<stem>.app`; it expects `APPLICATION_REGISTRY_INVALID` and checks the workspace inventory and external application bytes remain unchanged. Case-only URL regressions cover path, query, and fragment independently; each expects `APPLICATION_CONFLICT` and verifies the native `.app` bytes remain unchanged.

Verification commands and actual results:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
```

Full authoring-suite result: 61 passed, 0 failed, 0 skipped. CLI build result: succeeded with 0 warnings and 0 errors. The suite includes an actual CLI-process regression using `dotnet run --project src/Pixel.Automation.Authoring.Cli -- application-ensure ...`; its `appsettings.json` contains a line comment and trailing commas. Configured `RuntimeApps` succeeds and creates one `.app`; selecting default `Applications` exits 2 with `RUNTIME_INVENTORY_PATH` and leaves that directory uncreated.

Disposable CLI verification used `C:\Users\Nish26\AppData\Local\Temp\pixel-t04-r02-e979e451c4d847b591eb9bd5405dc633` (fresh workspace; runtime settings configured `RuntimeApps`). Reproduction setup was:

```powershell
$work = 'C:\Users\Nish26\AppData\Local\Temp\pixel-t04-r02-e979e451c4d847b591eb9bd5405dc633'
$pixelHomeDir = Join-Path $work 'PixelHome'
$apps = Join-Path $pixelHomeDir 'RuntimeApps'
$cli = 'src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll'
# appsettings.json used a // comment and trailing commas, with applicationSettings.applicationDirectory = RuntimeApps.
```

Commands and actual results:

```powershell
dotnet src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll application-ensure --pixel-home $pixelHomeDir --applications $apps --alias portal --plugin playwright --name 'Billing Portal' --url 'https://billing.test/Invoices#One' --browser Chrome --screens Home --out (Join-Path $work 'result.json')
# exit 0; created one application under RuntimeApps

dotnet src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll application-ensure --pixel-home $pixelHomeDir --applications (Join-Path $pixelHomeDir 'Applications') --alias portal --plugin playwright --name 'Billing Portal' --url 'https://billing.test/Invoices#One' --browser Chrome --screens Home --out (Join-Path $work 'wrong.json')
# exit 2; diagnostic RUNTIME_INVENTORY_PATH; Applications was not created

dotnet src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll application-ensure --pixel-home $pixelHomeDir --applications $apps --alias portal --plugin playwright --name 'Billing Portal' --url 'https://billing.test/Invoices#one' --browser Chrome --screens Home --out (Join-Path $work 'case.json')
# exit 2; diagnostic APPLICATION_CONFLICT; native application file hash unchanged

# Setup: copy the valid portal .app to `$outsideStem.app` and write `.authoring-aliases.json` as `{ portal = $outsideStem }`, where `$outsideStem` is absolute and excludes `.app`.
dotnet src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll application-ensure --pixel-home $pixelHomeDir --applications $apps --alias portal --plugin playwright --name 'Billing Portal' --url 'https://billing.test/Invoices#One' --browser Chrome --screens Other --out (Join-Path $work 'registry.json')
# exit 2; diagnostic APPLICATION_REGISTRY_INVALID; inventory snapshot and external .app hash unchanged
```

Observed diagnostics included the configured RuntimeApps path in `RUNTIME_INVENTORY_PATH`, and `APPLICATION_CONFLICT` for the fragment case change. The registry diagnostic named the absolute stem and returned `APPLICATION_REGISTRY_INVALID`. All expected exit codes and no-write assertions passed. The prior manual Designer confirmation remains sufficient. Ready for Sol's T04 re-review; stop before T05.

### T04 application binding follow-up

The authoring service now owns selector resolution, request validation, and persistence. It validates the plugin, launch settings, screen names, and any existing logical binding before writing the application or alias registry. The service resolves a workspace alias and native ID independently. A stale workspace alias returns `APPLICATION_BINDING` with the alias, native ID, and expected file path. A lookup reuses existing application and screen IDs and only rewrites the native file when it adds screens.

The scenario guide documents the difference between `--alias` and `--workspace-alias`. The CLI regression tests launch the executable built by the test project's reference. They assert both application and screen IDs on success, parse the exact diagnostic code on rejection, and compare file paths and hashes across the entire inventory before and after each rejection.

The full authoring suite passed 62 tests with 0 failures and 0 skips. The CLI build completed with 0 warnings and 0 errors.

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
```

The built CLI was also run directly in a fresh temporary workspace. These commands reproduce the checks from the repository root.

```powershell
$probeRoot = Join-Path $env:TEMP ('pixel-t04-binding-verify-' + [guid]::NewGuid().ToString('N'))
$probeApps = Join-Path $probeRoot 'Applications'
$registry = Join-Path $probeApps '.authoring-aliases.json'
$cli = (Resolve-Path 'src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll').Path
New-Item -ItemType Directory -Path $probeRoot | Out-Null
'{}' | Set-Content -LiteralPath (Join-Path $probeRoot 'appsettings.json')

function Get-InventorySnapshot {
    @(Get-ChildItem -LiteralPath $probeApps -Recurse -File -Force |
        Sort-Object FullName | Get-FileHash |
        ForEach-Object { $_.Path + ':' + $_.Hash }) -join [Environment]::NewLine
}
function Invoke-Ensure($alias, $name, $url, $plugin, $screens, [string[]]$selectors = @()) {
    $outputFile = Join-Path $probeRoot "$alias.json"
    $lines = & dotnet $cli application-ensure --pixel-home $probeRoot --applications $probeApps --alias $alias --plugin $plugin --name $name --url $url --browser Chrome --screens $screens --out $outputFile @selectors 2>&1
    $exitCode = $LASTEXITCODE
    if ($exitCode -eq 0) {
        Get-Content -Raw -LiteralPath $outputFile | ConvertFrom-Json
    } else {
        $diagnostic = $lines | Out-String | ConvertFrom-Json
        [pscustomobject]@{ ExitCode = $exitCode; Code = $diagnostic.code; Message = $diagnostic.message }
    }
}
function Test-Rejection($alias, $url, $plugin, $screens, [string[]]$selectors) {
    $before = Get-InventorySnapshot
    Invoke-Ensure $alias 'Billing Staging' $url $plugin $screens $selectors | Format-List
    "Inventory unchanged: $($before -ceq (Get-InventorySnapshot))"
}

$staging = Invoke-Ensure 'staging' 'Billing Staging' 'https://staging.test' 'playwright' 'Home'
$qa = Invoke-Ensure 'qa' 'Billing QA' 'https://qa.test' 'playwright' 'Home'
$nativeSelector = @('--native-application-id', $staging.applicationId)
$logical = Invoke-Ensure 'logical' 'Billing Staging' 'https://staging.test' 'playwright' 'Home' @('--workspace-alias', 'staging', '--native-application-id', $staging.applicationId)
Test-Rejection 'different-apps' 'https://staging.test' 'playwright' 'Home' @('--workspace-alias', 'staging', '--native-application-id', $qa.applicationId)
Test-Rejection 'alias-as-id' 'https://staging.test' 'playwright' 'Home' @('--native-application-id', 'staging')
Test-Rejection 'bad-launch' 'https://other.test' 'playwright' 'Home' $nativeSelector
Test-Rejection 'bad-plugin' 'https://staging.test' 'uia' 'Home' $nativeSelector
Test-Rejection 'bad-screens' 'https://staging.test' 'playwright' 'Home,Home' $nativeSelector
@{ stale = [guid]::NewGuid().ToString() } | ConvertTo-Json | Set-Content -LiteralPath $registry
Test-Rejection 'stale-lookup' 'https://staging.test' 'playwright' 'Home' @('--workspace-alias', 'stale')
Remove-Item -LiteralPath $registry
$nativeOnly = Invoke-Ensure 'native-only' 'Billing Staging' 'https://staging.test' 'playwright' 'Home' $nativeSelector
$staging, $logical, $nativeOnly | Select-Object alias, applicationId, created, @{ Name = 'HomeScreenId'; Expression = { $_.screens.Home } }
```

| Direct CLI case | Exit | Observed result |
| --- | --- | --- |
| Seed `staging` and `qa` | 0 each | Created two applications with distinct IDs. |
| Resolve distinct logical alias through matching selectors | 0 | Reused the staging application and `Home` screen IDs with `created=false`. |
| Resolve by native ID after removing the registry | 0 | Reused the same application and screen IDs with `created=false`. |
| Select two valid applications | 2 | `APPLICATION_BINDING_CONFLICT`, inventory unchanged. |
| Supply workspace alias as native ID | 2 | `APPLICATION_BINDING`, inventory unchanged. |
| Supply conflicting launch URL | 2 | `APPLICATION_CONFLICT`, inventory unchanged. |
| Supply unsupported plugin | 2 | `APPLICATION_PLUGIN`, inventory unchanged. |
| Supply duplicate screen names | 2 | `APPLICATION_SCREENS`, inventory unchanged. |
| Select stale registry alias | 2 | `APPLICATION_BINDING` named the alias and missing `.app` path, inventory unchanged. |

The prior manual Designer confirmation covers T04. This handoff is ready for T04 re-review.

### T04 report destination follow-up

`application-ensure` now validates the report destination before invoking application authoring. It rejects an output that resolves inside the application inventory, targets the runtime `appsettings.json`, reaches a protected location through a symbolic link or junction, names an existing directory, has a file anywhere in its parent chain, or is an existing hard-linked file (which could alias protected data). On Windows it also rejects device path prefixes (`\\?\` and `\\.\`) and alternate data stream syntax before path resolution. Rejections use `REPORT_DESTINATION_INVALID` and exit code 2. Hard-link metadata checks fail closed. Normal JSON reports remain supported at a separate file path, including under a new directory.

The CLI regressions point `--out` at a native `.app`, `.authoring-aliases.json`, an existing directory, a hard link to the native `.app`, and paths nested beneath a file. The three Windows spelling regressions use a `\\?\` path to the native `.app`, a `\\?\` path to `appsettings.json`, and `appsettings.json::$DATA`. Each of the three requests an additional screen, asserts the exact `REPORT_DESTINATION_INVALID` code and exit 2, and verifies both inventory hashes and the settings-file hash are unchanged. The hard-link and parent-chain cases also verify rejection occurs before the service mutates the application. The parent-file sentinel hash is checked. A valid report written under a new directory is verified to exist.

Verification commands and results:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
```

The full authoring suite passed 62 tests, with 0 failures and 0 skipped. This suite invokes the built CLI for the three Windows path-spelling probes and checks exit code 2, `REPORT_DESTINATION_INVALID`, and unchanged inventory/settings hashes for each. The CLI build succeeded with 0 warnings and 0 errors. `git diff --check` passed.

Direct CLI probes used a fresh disposable workspace at `C:\Users\Nish26\AppData\Local\Temp\pixel-t04-output-verify-b5c80b30c52043ba9a2289048d9a9b9e`. A valid report to a separate JSON file exited 0. Each rejected probe asked to add `Invoices`, then compared the entire inventory snapshot:

| Output destination | Exit | Diagnostic | Inventory and screens |
| --- | --- | --- | --- |
| Native `.app` file | 2 | `REPORT_DESTINATION_INVALID` | Hashes unchanged, screen count stayed 1 |
| `.authoring-aliases.json` | 2 | `REPORT_DESTINATION_INVALID` | Hashes unchanged, screen count stayed 1 |
| Existing directory | 2 | `REPORT_DESTINATION_INVALID` | Hashes unchanged, screen count stayed 1 |
| Child under a parent file | 2 | `REPORT_DESTINATION_INVALID` | Hashes unchanged |
| Nested path beneath a parent file (requests new screen) | 2 | `REPORT_DESTINATION_INVALID` | Inventory hashes and parent-file hash unchanged; screen was not added |
| Hard link to native `.app` (requests new screen) | 2 | `REPORT_DESTINATION_INVALID` | Inventory hashes unchanged; screen was not added |
| `\\?\` path to native `.app` (requests new screen) | 2 | `REPORT_DESTINATION_INVALID` | Inventory and settings hashes unchanged; screen was not added |
| `\\?\` path to `appsettings.json` (requests new screen) | 2 | `REPORT_DESTINATION_INVALID` | Inventory and settings hashes unchanged; screen was not added |
| `appsettings.json::$DATA` (requests new screen) | 2 | `REPORT_DESTINATION_INVALID` | Inventory and settings hashes unchanged; screen was not added |
| Separate JSON under a new directory | 0 | Success | Report JSON created successfully |

The prior Designer confirmation remains sufficient. Ready for T04 re-review. Stop before T05.

#### T04 Windows path re-review follow-up

`application-ensure` now applies the same device-prefix and alternate-stream spelling check to `--pixel-home`, `--applications`, and `--out` before opening workspace files or calling the service. The extended native `.app` regression runs before the hard link fixture is created, so it exercises the spelling guard independently. A new CLI regression uses extended workspace and inventory paths with an ordinary `--out` at `appsettings.json`.

The full authoring suite command above passed 62 tests, with 0 failures and 0 skipped. Direct built-CLI probes used disposable workspace `C:\Users\Nish26\AppData\Local\Temp\pixel-t04-final-240b28b2695e4d398879c3771c28a26e`. Each rejected command requested `--screens Home,Invoices`. The command form was:

```powershell
dotnet src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll application-ensure --pixel-home $root --applications $apps --alias review --plugin playwright --name Review --url https://review.test --browser Chrome --screens Home,Invoices --out $destination
```

| `$root`, `$apps`, and `$destination` variation | Exit | Diagnostic | Native `.app` and settings hashes |
| --- | --- | --- | --- |
| Ordinary roots, `\\?\` native `.app` output | 2 | `REPORT_DESTINATION_INVALID` | Both unchanged |
| Ordinary roots, `\\?\` settings output | 2 | `REPORT_DESTINATION_INVALID` | Both unchanged |
| Ordinary roots, `appsettings.json::$DATA` output | 2 | `REPORT_DESTINATION_INVALID` | Both unchanged |
| `\\?\` workspace and inventory, ordinary settings output | 2 | `REPORT_DESTINATION_INVALID` | Both unchanged |
| Ordinary roots, report output under new directory, `--screens Home` | 0 | Success | Report JSON exists |

The hard link and nested parent file regressions continue to pass in the suite. The prior manual Designer confirmation remains sufficient. Stop before T05.

## T05 implementation progress

Workspace discovery derives screen membership from native `.app` `Screens[].AvailableControls` and capture type from `.dat` `ControlDetails.$type`. Resolution candidates expose the control type and screen identity. Required unmatched controls return a `CONTROL_CAPTURE_REQUIRED` step result with application, screen, target description, and blocked step key. `resolve-controls` writes this result to `resolution.json` and exits 2 while capture is required, allowing a fresh `catalog` followed by a retry using the same request file. Resolution also reports `CONTROL_WRONG_APPLICATION` when a matching captured control belongs to another application and blocks `prepare-chat-turn`. Candidate ambiguity is determined before `--top-k` limits the returned candidates. `--project` loads native `References.ref` control pins keyed by application and control ID, and reports `CONTROL_VERSION_CONFLICT` when the capture version differs. `StepRequest.ScreenHint` accepts a screen name or ID, scopes resolution to that screen, and missing screen selection remains a clarification when an application has multiple screens.

Added focused resolver tests for missing capture then adding a capture and retrying the same request, metadata exposure, ambiguity with `topK=1`, wrong-application blocking, and version conflict.

Verification command:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
```

Actual result before these T05 review changes: 65 passed, 0 failed, 0 skipped. The review follow-up suite rerun is recorded below.

Disposable CLI refresh flow used `C:\Users\Nish26\AppData\Local\Temp\pixel-t05-cli-85f79412d4154d0cb7c62992110ba010`. The workspace had a local runtime settings file, `Applications`, and plugin reference files. The same `same-request.json` was used for both attempts:

```powershell
dotnet Pixel.Automation.Authoring.Cli.dll application-ensure --pixel-home $root --applications $apps --alias billing --plugin playwright --name Billing --url https://billing.test --browser Chrome --screens Invoices --out $ensureOut
dotnet Pixel.Automation.Authoring.Cli.dll catalog --pixel-home $root --applications $apps --out $catalog
dotnet Pixel.Automation.Authoring.Cli.dll resolve-controls --request $request --context $catalog --out $blocked
# QA capture was saved to Applications/<applicationId>/Controls/<controlId>/1.0/<controlId>.dat
dotnet Pixel.Automation.Authoring.Cli.dll catalog --pixel-home $root --applications $apps --out $catalog
dotnet Pixel.Automation.Authoring.Cli.dll resolve-controls --request $request --context $catalog --out $resolved
```

`application-ensure` exited 0 and created application `b88c46df-1ff3-4456-8710-0726bcba0c13` with screen `Invoices` ID `8918c7f7-ff78-417b-99d9-f06ea149600d`. The first catalog found 1 application and 0 controls. First resolve exited 2 and wrote `CONTROL_CAPTURE_REQUIRED`, with application ID, screen `Invoices`, target `click Approve button`, and blocked key `approve-button`. After capture ID `dd2c5f95-0c19-4fc8-a903-b28fed37e755` version `1.0` was saved and catalog refreshed, retrying the same request exited 0 and matched that control. The candidate reported type `Button`, screen `Invoices`, matching screen ID and version `1.0`.

The native Designer inventory cataloged 3 applications and 23 control versions. `Forgot Password` now identifies native screen `Login Screen` and type `Pixel.Automation.Web.Playwright.Components.WebControlIdentity` from its capture. Disposable refresh flow and IDs above are unchanged. The T05 review follow-up suite passed 65 tests before adding the `topK=1` ambiguity and blocking wrong-application assertions. Current T05 changes include `AuthoringContext.cs`, `ControlCandidateResolver.cs`, `Program.cs`, `ControlCandidateResolverTests.cs`, and this handoff. See the final verification below. Stop before T06.

Final T05 follow-up verification command:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
```

Actual results: 66 passed, 0 failed, 0 skipped. The CLI build succeeded with 0 warnings and 0 errors. `git diff --check` passed. Native catalog check found 3 applications and 23 capture versions. `Forgot Password` metadata matched native app screen `Login Screen` and type `Pixel.Automation.Web.Playwright.Components.WebControlIdentity`. Resolver regressions confirm ambiguity stays blocked at `topK=1`, wrong-application results set `ClarificationRequired=true`, and screen selection works by name and ID while multiple screens without a hint require clarification. The wrong-application coordinator regression also confirms `prepare-chat-turn` status `clarify`, `ClarificationRequired=true`, the `CONTROL_WRONG_APPLICATION` diagnostic, and `ModelInput=null`.

Direct project-pin CLI verification used the disposable T05 workspace above. Created `pin-project/References.ref` with `ControlReferences` pinning application `b88c46df-1ff3-4456-8710-0726bcba0c13`, control `dd2c5f95-0c19-4fc8-a903-b28fed37e755` to version `2.0` while the capture is version `1.0`. Ran:

```powershell
dotnet Pixel.Automation.Authoring.Cli.dll resolve-controls --request $request --context $catalog --project $project --out $out
```

Actual result: exit 2, diagnostic `CONTROL_VERSION_CONFLICT`, message named pinned `2.0`, captured `1.0`, and step `approve-button`. The result includes the resolved application/control IDs and capture version. `prepare-chat-turn` uses the same `--project` option and the resolver's clarification gate, so a conflict does not create model input.

Built CLI wrong-application check used a separate disposable workspace `C:\Users\Nish26\AppData\Local\Temp\pixel-t05-chat-aeb25d88d90b4f34a789c6a948a901e7` with two applications, where the matching `Save button` capture belongs to `app-two` and the request selects `app-one`. Ran:

```powershell
dotnet src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll prepare-chat-turn --request $request --context $context --aliases $aliases --out $out
```

Actual result: exit 0; CLI reported `clarify`, clarification required `true`, and 0 controls for model. `chat-turn.json` contained `CONTROL_WRONG_APPLICATION`, `modelInput` was null, and the returned resolution identified the wrong-application condition. The disposable input context and request were created solely for this CLI probe.

#### T05 review follow-up

Resolver changes retain native project pins separately from request pins, rank control identities across all versions by the strongest matching capture evidence, and select the pinned version when present. They check every request pin for the step, application/control identity, control ID, or any version alias. Conflicting applicable pins produce `CONTROL_VERSION_CONFLICT`. Identity ambiguity is decided before pin validation, even with `--top-k 1`. Weak matches below `0.80` do not become an automatic ambiguous candidate. Screen resolution retains the owning application, prefers an exact ID or name, supports case-insensitive ID fallback, reports `SCREEN_AMBIGUOUS` when case-insensitive fallback matches multiple screens, and scopes both candidates and wrong-application checks to the resolved app/screen pair.

Added CLI regression `CliHonorsPinsCaptureThresholdAndResolvedScreens` covering the native `References.ref` pin selecting version `2.0`, request pins by an older version alias and multiple simultaneous pin keys, both versions present and pinned version absent, no `modelInput` from either conflict, weak same-screen match capture request, wrong-application clarification when the app is inferred from the screen, ambiguity with the pinned version unavailable at `--top-k 1`, screen to app inference, and uppercase screen ID lookup. The resolver test also covers ambiguity when case-insensitive screen-name fallback matches both `Invoices` and `invoices`.

Verification commands and actual results:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
```

The suite passed 69 tests, with 0 failures and 0 skipped. The CLI build succeeded with 0 warnings and 0 errors. `git diff --check` passed. The CLI regression uses a fresh temporary workspace per run and asserts these results:

| Probe | Exit | Actual result |
| --- | --- | --- |
| Native project pin `2.0`, inventory has `1.0` and `2.0` | 0 | `matched`, selected capture version `2.0`, screen `Invoices` |
| Request pin `1.0` conflicts with native project pin `2.0` using `prepare-chat-turn` | 0 | `CONTROL_VERSION_CONFLICT`, `modelInput` is null |
| Older capture alias is pinned to `1.0` while native pin selects `2.0` | 0 | `CONTROL_VERSION_CONFLICT`, `modelInput` is null |
| Agreeing step pin and conflicting application/control pin | 0 | `CONTROL_VERSION_CONFLICT`, `modelInput` is null |
| Native pin `2.0` and request pin `1.0`, inventory lacks `2.0` | 2 for `resolve-controls`, 0 for `prepare-chat-turn` | Both report `CONTROL_VERSION_CONFLICT`; chat turn has null `modelInput` |
| Two distinct matching controls, pinned version unavailable, `--top-k 1` | 0 | `ambiguous` |
| Weak same-app `Invoice number` capture for `click Approve invoice button`, requested screen `invoices` | 2 | `CONTROL_CAPTURE_REQUIRED`, capture request preserves screen `invoices` |
| Exact control exists only in another app, screen hint uniquely selects Billing with no app hint | 0 | `CONTROL_WRONG_APPLICATION`, `modelInput` is null |
| Uppercase screen ID, with selected-screen weak control | 2 | `CONTROL_CAPTURE_REQUIRED`, capture request identifies the resolved screen |
| Case-insensitive screen-name fallback matches both `Invoices` and `invoices` | 2 | `SCREEN_AMBIGUOUS`; covered by resolver regression |
| No application hint, unique screen name in one of two apps | 2 | `CONTROL_CAPTURE_REQUIRED`; capture request names the owning app and `Invoices` screen |

T05 review follow-up is ready for review. Stop before T06.

#### T05 final regression corrections

The focused T05 CLI regression now exercises the intended request-pin cases precisely:

- The matching evidence comes only from capture alias `invoice-v2`; request pin `invoice-v1 = 1.0` conflicts with native project pin `2.0`. `prepare-chat-turn` reports `CONTROL_VERSION_CONFLICT` and emits `modelInput: null`.
- The simultaneous agreeing step pin uses `request.Steps[0].InstructionId` from the actual request. It agrees with the native `2.0` pin while `app-one/invoice = 1.0` conflicts; the turn remains blocked with `CONTROL_VERSION_CONFLICT` and no model input.
- With no request pin and alias evidence only from `invoice-v1`, `resolve-controls` selects the native project pin `2.0` and reports `matched`.

These cases were rerun with the T06 suite below. The final full-suite result is 70 passed, 0 failed, 0 skipped.

## T06 · Native project scaffold

Added `ProjectExporter.Scaffold` and the `scaffold --spec FILE --context DIR --out NEW_DIR` CLI command. It uses Pixel's native `ProjectFileSystem` and exporter construction to write the native `.atm` root, version directory, application pool, environment one-time setup/teardown entities, data model, initialization script, and `References.ref`. A scaffold request must include a data model, complete runtime/editor references, and registered application aliases and must contain no fixtures. It deliberately does not register the exporter's default empty data source; the result has no fixtures, test data source entries, or test data files. Normal export continues to require a fixture and retains its default empty source behavior.

An identical request at an existing scaffold destination verifies and reuses the existing project; it does not rewrite the native files. It checks the normalized spec and the bound native application IDs, and confirms the native application files still exist and match their IDs. `verify` returns `projectState: "scaffold"` with the message that no fixtures are registered, or `projectState: "runnable"` when fixtures exist. Regression coverage verifies both states and that duplicate scaffold calls preserve project ID `304a4633-e40c-7901-4385-1d3dcb2cded3` and version `1.0.0.0`.

The first disposable Designer-check context was assembled by hand with empty `EditorReferences`; its `.ref` consequently lacked the common and code references needed to compile the data model and omitted the Playwright assemblies. This was an invalid input context, not a native serializer format difference. Scaffolding now rejects a context missing common, code, script-editor, or script-engine references with `EDITOR_REFERENCES_REQUIRED`, and duplicate reuse checks the stored references against the current context and refuses mismatches without rewriting the project (`SCAFFOLD_REFERENCES_MISMATCH`). The regression asserts both rejections. The manual-check project below was regenerated using complete runtime/editor references plus the Playwright references and imports already present in the Designer-authored smoke project. Its output follows the same native serializer collection shape as the existing authoring export.

### Verification

Commands run:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
```

Actual results: full authoring suite passed 70 tests, 0 failed, 0 skipped. CLI build succeeded with 0 warnings and 0 errors. `git diff --check` passed; Git printed only the existing LF-to-CRLF working-copy notices.

The CLI regression creates a fresh disposable workspace, registers one application, scaffolds a project, verifies scaffold status, verifies a fixture-bearing exported project reports runnable status, and repeats the same scaffold request. The repeat exits 0 and preserves the project ID and version list; only one native `.atm` remains. It also verifies an incomplete reference set is rejected before output, and that a scaffold with damaged persisted references is rejected without rewriting those files. All generated test data is removed by test cleanup.

A separate direct CLI smoke workspace was created at `C:\Users\Nish26\AppData\Local\Temp\PixelT06DesignerCheck-e8478166dd4f4a369859180130b89df1`:

```powershell
$cli = 'E:\dev\pixel-automation-1\src\Pixel.Automation.Authoring.Cli\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll'
$root = 'C:\Users\Nish26\AppData\Local\Temp\PixelT06DesignerCheck-e8478166dd4f4a369859180130b89df1'
$apps = Join-Path $root 'Applications'
$ensureOut = Join-Path $root 'ensure.json'
$contextDir = Join-Path $root 'context'
$specFile = Join-Path $root 'scaffold.json'
$destination = Join-Path $root 'BillingPortalProject'
$projectDir = Join-Path $destination 'Automations\304a4633-e40c-7901-4385-1d3dcb2cded3'
$verifyOut = Join-Path $root 'verify'
dotnet $cli application-ensure --pixel-home $root --applications $apps --alias billing --plugin playwright --name 'T06 Billing Portal' --url https://billing.test --browser Chrome --screens Home --out $ensureOut
dotnet $cli scaffold --spec $specFile --context $contextDir --out $destination
dotnet $cli verify --project $projectDir --out $verifyOut
dotnet $cli scaffold --spec $specFile --context $contextDir --out $destination
```

`application-ensure` exited 0 and created app ID `765352ae-e76d-40ec-b614-30a22b4a0d23` with `Home` screen. `scaffold` exited 0 and wrote project `304a4633-e40c-7901-4385-1d3dcb2cded3`, version `1.0.0.0`, at `C:\Users\Nish26\AppData\Local\Temp\PixelT06DesignerCheck-e8478166dd4f4a369859180130b89df1\BillingPortalProject\Automations\304a4633-e40c-7901-4385-1d3dcb2cded3\304a4633-e40c-7901-4385-1d3dcb2cded3.atm`. It contains only `DataModel/ProcessDataModel.cs`, with no `Models.cs`, no test data source entries, and no `.dat` source files. The regenerated `References.ref` has 21 common references and 8 code, script-editor, and script-engine references, including `Pixel.Automation.Core.dll`, IO and scripting components, `Pixel.Automation.Web.Playwright.Components.dll`, and `Microsoft.Playwright.dll`. Script imports include the Playwright namespaces and this project's model namespace. `verify` exited 0 with `projectState: scaffold` and explicitly stated this is not a runnable suite. Repeating `scaffold` exited 0, preserved the same project ID and version `1.0.0.0`, and left the `.atm` hash unchanged.

### Designer check pending

Please open this project manually in Pixel Designer (no controls are expected yet):

`C:\Users\Nish26\AppData\Local\Temp\PixelT06DesignerCheck-e8478166dd4f4a369859180130b89df1\BillingPortalProject\Automations\304a4633-e40c-7901-4385-1d3dcb2cded3\304a4633-e40c-7901-4385-1d3dcb2cded3.atm`

In Designer, use its normal **Open Project** flow and select the `.atm` file above. Confirm the project opens and the Automation Process tree shows its application pool and environment lifecycle entries with no fixture or test. The corresponding application definition is in the same workspace under `Applications\765352ae-e76d-40ec-b614-30a22b4a0d23`. Leave this manual result pending; automated scaffold verification is complete. T07 has not started.

#### Designer log and per-class source follow-up

Inspected `.builds/Debug/Designer/net10.0-windows/logs/Pixel-Automation-20261108.txt`. The two logged errors were: initialization importing `Pixel.Generated.T06BillingScaffold` while the opened project model namespace is `Pixel.Automation.Generated.IdentitySmoke`, and Test Data Explorer looking for a nonexistent `89d5c476-c2f5-d309-baf0-1bb5fcd844a6.dat`. The opened `769d4948-81b7-f467-e092-926269188a9e` project had a stale `References.ref` that did not match its root, fixture, or model files. Restored its project namespace import, fixture and control references, and actual test-data IDs (`db516686-bd62-d8c5-dfd3-84fb3e6a03f4` and `45a107eb-ecaf-4f1b-7c8e-1ac7a97c426f`). `verify` now exits 0 and reports `projectState: runnable` for that project.

The checked-in smoke spec and plan now put `ProcessDataModel` and `RegistrationRow` in separate source files. The generated Designer copy at `Automations/769d4948-81b7-f467-e092-926269188a9e/1.0.0.0/DataModel` was split into `ProcessDataModel.cs` and `RegistrationRow.cs`; native verification passed after the change. The authoring suite passed 70 tests, 0 failed, 0 skipped, including the class-per-file assertion and T06 no-test-data assertions. These filesystem and native verification results do not replace reopening the corrected empty T06 scaffold in Designer. **Manual Designer confirmation remains pending; stop before T07.**

#### T06 review follow-up

Addressed the seven T06 review findings. This section supersedes the earlier T06 CLI-flow and Designer-check paths above.

Files changed for this follow-up: `src/Pixel.Automation.Authoring.Cli/Program.cs`, `src/Pixel.Automation.Authoring/ProjectExporter.cs`, `src/Pixel.Automation.Authoring/NativeProjectVerifier.cs`, `src/Pixel.Automation.Authoring/AutomationSpecDefaults.cs`, `src/Pixel.Automation.Authoring/WorkflowPlan.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/ProjectScaffoldTests.cs`, and this handoff.

- `scaffold` validates its sibling `<out>.report.json` destination before reading the spec or calling `ProjectExporter`. The guard rejects directories, hard links, linked path segments, unsafe Windows path spellings, and file-containing parent chains with structured `REPORT_DESTINATION_INVALID` (exit 2). A normal report remains a JSON file beside the output directory.
- Native verification accepts the selected catalog context through `verify --context DIR` and checks every persisted common, code, script-editor, and script-engine assembly path against that runtime's `PixelHome`. `verify` can also discover `authoring-context.json` saved with generated projects. Missing paths produce `DESIGNER_REFERENCE_MISSING` with the path and runtime named. Playwright references still come from Pixel's `WebApplicationEntity` native reference provider during `catalog`.
- Scaffold reuse checks the requested deterministic project ID against the `.atm` ID, native directory and filename, and requires the single saved version to match the request. Rejection occurs before any file rewrite. A repeat with an unchanged spec preserves all project file hashes, project ID, and version.
- The application-ensure → catalog → scaffold flow uses the actual catalog context; its application alias is the native application ID returned by `catalog`. The regression checks the native application ID in the generated application pool.
- Scaffolds reject every explicit data source except the exact compiler-generated canonical `empty` source. `WorkflowPlanCompiler` places its generated `ProcessDataModel` in `ProcessDataModel.cs`; scaffold omits the default source from native test data. The invalid source using key `empty` is rejected as `SCAFFOLD_TEST_DATA` before output creation.
- Export and verify share native runner eligibility classification: `scaffold` means no fixture registrations, `not-runnable` means fixtures exist but no unmuted test has a registered data source, and `runnable` means at least one eligible test exists.
- Scaffold model layout requires `DataModel/ProcessDataModel.cs` with exactly one top-level `ProcessDataModel` class and one top-level model type per source file. Multiple types in `Models.cs` yield `SCAFFOLD_MODEL_LAYOUT` naming `DataModel/Models.cs`.

Regression coverage exercises the real CLI for the hard-link sentinel, invalid explicit test data, nonexistent Designer reference during scaffold and verify, mismatched `.atm` identity, requested-version mismatch, compiler-generated default source, `Models.cs` containing `ProcessDataModel` and `ExampleRow`, project-state classification for an empty scaffold / fixture without tests / eligible suite, and catalog-derived application binding. The hard-link case asserts exit 2, code `REPORT_DESTINATION_INVALID`, unchanged sentinel SHA-256, and no output project. The nonexistent reference names `refs/Nonexistent-Designer-Dependency.dll` and creates no scaffold. An unchanged retry preserves the IDs and hashes of every project file.

The CLI regressions below run as part of `CliCreatesAndReusesValidNonRunnableScaffold` using its fresh temporary workspace and the built CLI executable. All listed assertions passed:

| CLI probe | Exit | Diagnostic / hash result |
| --- | ---: | --- |
| `scaffold --spec <invalid-spec-with-fixture> --context <catalog> --out <HardLinkRejected>` with `<HardLinkRejected>.report.json` hard-linked to the sentinel | 2 | `REPORT_DESTINATION_INVALID`; sentinel SHA-256 before and after `3C3EA980A31D4FEF863169B315CED32EB8DD9A48C9380D5385F73BEB6E3C2A43`; no project directory created. |
| `scaffold --spec <spec-with-explicit-invalid-empty-source> --context <catalog> --out <RejectData>` | 2 | `SCAFFOLD_TEST_DATA`, property `dataSources`; no output directory. |
| `scaffold --spec <valid-spec> --context <context-with-refs/Nonexistent-Designer-Dependency.dll> --out <MissingReference>` | 2 | `DESIGNER_REFERENCE_MISSING`; names `refs/Nonexistent-Designer-Dependency.dll`; no scaffold published. |
| `verify --project <valid-scaffold> --context <catalog> --out <verify-missing-ref>` after adding that missing reference to `References.ref` | 2 | `DESIGNER_REFERENCE_MISSING`; names the missing reference path. Original `References.ref` restored after the probe. |
| `scaffold --spec <version-2-request> --context <catalog> --out <existing-version-1-scaffold>` | 2 | `SCAFFOLD_VERSION_MISMATCH`; no rewrite. |
| `scaffold --spec <spec-with-Models.cs-defining-ProcessDataModel-and-ExampleRow> --context <catalog> --out <MixedModel>` | 2 | `SCAFFOLD_MODEL_LAYOUT`; diagnostic identifies `DataModel/Models.cs`. |
| `scaffold --spec <WorkflowPlanCompiler-generated-spec-with-canonical-empty-source> --context <catalog> --out <PlanScaffold>` | 0 | `scaffold`; canonical empty source accepted but no test-data references registered. |
| `export`/`verify` for an empty scaffold, fixture without tests, and eligible test suite | 0 for valid native projects | Both classify states consistently as `scaffold`, `not-runnable`, and `runnable`, respectively. |
| Retry `scaffold` after changing only the saved `.atm` `ProjectId` to `11111111-1111-1111-1111-111111111111` | 2 | `SCAFFOLD_IDENTITY_MISMATCH`; hash of the tampered `.atm` unchanged by rejection. |
| Retry the unchanged scaffold request | 0 | Same project ID/version and identical SHA-256 map for every project file; normal sibling `<out>.report.json` remains valid JSON. |

Verification commands and actual results:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
```

The authoring suite passed **70 tests, 0 failed, 0 skipped**. CLI build succeeded with 0 warnings and 0 errors. `git diff --check` passed; Git printed only the repository's LF-to-CRLF working-copy notices.

Direct CLI smoke used disposable Designer runtime `C:\Users\Nish26\AppData\Local\Temp\PixelT06ReviewDesigner-3e139394048b4a9bb64f07c40b69b807`. It was copied from `.builds\Debug\Designer\net10.0-windows` without its previous `Applications`, `Automations`, logs, or Playwright browser cache. Runtime settings, plugin/reference assemblies, and `pixel-design.exe` are present. Built CLI: `E:\dev\pixel-automation-1\src\Pixel.Automation.Authoring.Cli\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll`.

| Command / probe | Exit | Actual result |
| --- | ---: | --- |
| `application-ensure --pixel-home <workspace> --applications <workspace>\Applications --alias billing-review --plugin playwright --name "T06 Review Billing Portal" --url https://billing-review.test --browser Chrome --screens Home,Invoices --out <workspace>\application-ensure.json` | 0 | Created app `070bc88b-a4fe-4697-8fad-9af3a4c9e86f` with Home and Invoices screens. |
| Repeat the same `application-ensure` command | 0 | `created=False`; reused app `070bc88b-a4fe-4697-8fad-9af3a4c9e86f`, Home screen `09d19695-0c7f-4d0a-b53b-9c29d73f2652`, and Invoices screen `ea40f02d-4bd8-4b3c-8435-240fc4296b92`. |
| `catalog --pixel-home <workspace> --applications <workspace>\Applications --out <workspace>\catalog` | 0 | Discovered 1 app and 0 control versions; catalog alias and native ID are both `070bc88b-a4fe-4697-8fad-9af3a4c9e86f`. |
| `scaffold --spec <workspace>\scaffold.json --context <workspace>\catalog --out <workspace>\ScaffoldOutput` | 0 | Created `af848e8f-cf36-c3b1-c58f-3cd7ecc8d477`, version `1.0.0.0`, state `scaffold`; app pool contains the catalog app ID. |
| `verify --project <workspace>\ScaffoldOutput\Automations\af848e8f-cf36-c3b1-c58f-3cd7ecc8d477 --context <workspace>\catalog --out <workspace>\verify` | 0 | Valid scaffold, explicitly not a runnable suite. |
| Repeat the same `scaffold` command | 0 | Reused project and version; `.atm` SHA-256 remained `765EE8D196BC0906DA8FE94DF1174482B0193B2DEF36771B53BCEC8E5B613526`. The regression additionally compares hashes for every project file. |
| Copy project to `<workspace>\Automations\af848e8f-cf36-c3b1-c58f-3cd7ecc8d477`, then `verify --project <workspace>\Automations\af848e8f-cf36-c3b1-c58f-3cd7ecc8d477 --context <workspace>\catalog --out <workspace>\verify-staged` | 0 | Verified successfully under the disposable runtime's configured `Automations` directory. |

The staged project is `C:\Users\Nish26\AppData\Local\Temp\PixelT06ReviewDesigner-3e139394048b4a9bb64f07c40b69b807\Automations\af848e8f-cf36-c3b1-c58f-3cd7ecc8d477\af848e8f-cf36-c3b1-c58f-3cd7ecc8d477.atm`.

### Manual Designer check — pending

Designer was not launched or controlled. To check the disposable project manually:

1. In PowerShell, run `Set-Location 'C:\Users\Nish26\AppData\Local\Temp\PixelT06ReviewDesigner-3e139394048b4a9bb64f07c40b69b807'`.
2. Run `.\pixel-design.exe` (or launch that executable with the same working directory). This makes the configured `Applications` and `Automations` resolve inside the disposable workspace.
3. On Designer's home screen, select **T06 Review Billing Scaffold** from the existing automation projects list and open version `1.0.0.0`.
4. Confirm the project opens, the application pool contains **T06 Review Billing Portal**, and the process shows application pool and one-time setup/teardown entries with no fixture or test. No controls are expected.

Manual Designer confirmation remains pending. Automated work is complete; return for Sol's T06 re-review and stop before T07.

#### Designer TestDataExplorer correction

The reported exception was caused by the empty `TestDataSources` group collection in the generated `References.ref`, not shell activation. `ReferenceManager.CreateDefault` seeds a `KeyCollectionPair<string>("Group-1")`, and `TestDataExplorerViewModel` uses the first group when initializing a project without data sources. Scaffold output now matches that native default with one `Group-1` and an empty collection. It does not register a source or create a test-data file. Native verification rejects a references manifest with no groups as `TEST_DATA_GROUP_REQUIRED`.

The earlier proposed shell activation deferral was reverted and is not part of this fix. The T06 manual Designer check remains pending; the corrected workspace and unmodified Designer build are recorded in the section below.

#### T06 TestDataExplorer correction — disposable Designer workspace ready

This update supersedes the earlier disposable Designer check paths in the T06 notes. The native scaffold now writes exactly one test-data group, `Group-1`, with an empty `Collection`. No data source is registered in the generated scaffold and no test-data files are emitted. Pixel's `TestDataExplorerViewModel` may create its built-in `Empty Data Source` in this group when Designer loads the project; the project still has no fixtures or tests and remains a scaffold.

`NativeProjectVerifier` now returns `TEST_DATA_GROUP_REQUIRED` if `References.ref` has no groups. A CLI regression removes all groups from a disposable scaffold and verifies exit 2 with that diagnostic, then restores the file. Positive regressions assert that both direct scaffold input and compiler-generated plan input preserve exactly `Group-1` with no registered source entries.

The full authoring suite passed **70 tests, 0 failures, 0 skipped**; CLI build succeeded with 0 warnings and 0 errors; `git diff --check` passed. Commands:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
```

A new disposable Designer runtime was copied from `.builds\Debug\Designer\net10.0-windows`, excluding existing `Applications`, `Automations`, logs, and Playwright browser cache. Direct built-CLI results:

| Command | Exit | Result |
| --- | ---: | --- |
| `application-ensure --pixel-home <workspace> --applications <workspace>\Applications --alias billing-scaffold --plugin playwright --name "T06 Billing Scaffold" --url https://billing-scaffold.test --browser Chrome --screens Home,Invoices --out <workspace>\application-ensure.json` | 0 | Created app `de04beda-abf4-46ac-8385-ce1775b8cc54`; Home screen `c5a6ee47-5680-4d08-b5fd-3f3c7f46c14d`; Invoices screen `cd583912-d877-4660-8427-517fea2f0d1b`. |
| `catalog --pixel-home <workspace> --applications <workspace>\Applications --out <workspace>\catalog` | 0 | 1 application, 0 control versions; alias resolved to native app ID `de04beda-abf4-46ac-8385-ce1775b8cc54`. |
| `scaffold --spec <workspace>\scaffold.json --context <workspace>\catalog --out <workspace>\ScaffoldOutput` | 0 | Project `2395d191-fe9f-3982-8115-cd69671c85aa`, version `1.0.0.0`, state `scaffold`; app pool references the catalog application. `References.ref` has exactly one group (`Group-1`), with 0 sources. |
| `verify --project <workspace>\ScaffoldOutput\Automations\2395d191-fe9f-3982-8115-cd69671c85aa --context <workspace>\catalog --out <workspace>\verify` | 0 | Valid scaffold, not a runnable suite. |
| Copy project to `<workspace>\Automations\2395d191-fe9f-3982-8115-cd69671c85aa`, then `verify --project <workspace>\Automations\2395d191-fe9f-3982-8115-cd69671c85aa --context <workspace>\catalog --out <workspace>\verify-staged` | 0 | Valid scaffold under configured native Automations directory. |

The new staged project is `C:\Users\Nish26\AppData\Local\Temp\PixelT06GroupDefault-ef666ad346c1424bb996a67042dcd1d4\Automations\2395d191-fe9f-3982-8115-cd69671c85aa\2395d191-fe9f-3982-8115-cd69671c85aa.atm`.

### Manual Designer confirmation — confirmed by user

The earlier collection-change diagnosis and proposed `DesignerWindowViewModel` deferral were incorrect; the deferral was reverted. The user opened the project in this unmodified Designer build and confirmed it loaded successfully. The corrected `Group-1` manifest resolves the TestDataExplorer issue. The manual confirmation applies to the disposable workspace below:

```powershell
Set-Location 'C:\Users\Nish26\AppData\Local\Temp\PixelT06GroupDefault-ef666ad346c1424bb996a67042dcd1d4'
.\pixel-design.exe
```

Project **T06 Billing Scaffold**, version `1.0.0.0`, loaded successfully. No fixtures, tests, or captured controls were expected. T06 is ready for Sol's re-review; T07 remains unstarted.

#### T06 report, verification, retry, and path review follow-up

Fixed the five findings from the latest T06 review. This follow-up supersedes any earlier T06 status statements above. The already user-confirmed Designer load of **T06 Billing Scaffold** in `C:\Users\Nish26\AppData\Local\Temp\PixelT06GroupDefault-ef666ad346c1424bb996a67042dcd1d4` remains the manual Designer result; Designer was not launched or controlled during this follow-up.

Changed for this follow-up:

- `src/Pixel.Automation.Authoring.Cli/Program.cs`
- `src/Pixel.Automation.Authoring/ProjectExporter.cs`
- `src/Pixel.Automation.Authoring/NativeProjectVerifier.cs`
- `src/Unit.Tests/Pixel.Automation.Authoring.Tests/ProjectScaffoldTests.cs`
- `docs/t02-verification-handoff.md`

Implementation and regression results (each CLI invocation below is executed by the regression via the built `Pixel.Automation.Authoring.Cli.dll` in a newly generated disposable temp workspace):

| Probe / CLI invocation | Exit | Actual result |
| --- | ---: | --- |
| `scaffold --spec <destination>.report.json --context <context> --out <destination>` where the input spec is a valid copy and the sidecar would overwrite it | 2 | Structured `REPORT_DESTINATION_INVALID`; input spec SHA-256 unchanged and no destination project published. Existing hard-link sentinel case remains covered (`REPORT_DESTINATION_INVALID`, exit 2, sentinel hash unchanged, no project). A normal `<destination>.report.json` remains valid JSON. |
| Add `refs/Nonexistent-Designer-Dependency.dll` to native `References.ref`, then `verify --project <project> --context <missing-directory> --out <report>` | 2 | `VERIFY_CONTEXT_INVALID` names the unusable explicit context; verification no longer silently omits runtime reference checks. With the valid selected context, the same missing reference returns `DESIGNER_REFERENCE_MISSING` naming the DLL. Omitted `--context` continues to discover the saved context. |
| Add an existing text file `refs/NotAnAssembly.dll` to the runtime references, then use it in scaffold input; repeat by adding it to native `References.ref` and running `verify --project <project> --context <valid-context> --out <report>` | 2 for each | Both return structured `DESIGNER_REFERENCE_INVALID` naming `NotAnAssembly.dll`. Scaffold output is not published. Normal .NET reference assemblies and Pixel/Playwright managed assemblies pass the same metadata check. |
| `scaffold --spec <same-spec> --context <same-context> --out <destination>` after adding Pixel Designer's native default data source to `Group-1` (native `.dat` serialization, `Empty Data Source` metadata, `TestData/<id>.csx`, and the generated `EmptyModel` script); snapshot all files **before** the call | 0 | Reuses project ID and version and preserves the pre-call hash map for all files. Appending a user comment to that script makes retry return `OUTPUT_EXISTS` (exit 2); the post-rejection hash map is unchanged. |
| `scaffold --spec <valid-spec> --context <context> --out <new-destination>\`, then retry with the same path without the trailing separator | 0, 0 | First call creates the project and sibling report/staging paths. Retry reuses the same project ID/version and preserves all project-file hashes. A rejected explicit-data request with a trailing separator returns `SCAFFOLD_TEST_DATA` (exit 2), leaves no partial destination, and leaves no `.report.json` inside that destination. |

The test reproducing Designer's source uses the native `TestDataSource` serializer and the exact fields/script emitted by `TestDataExplorerViewModel.CreateEmptyDataSourceAsync`; the hash snapshot is captured before the retry call. Reuse accepts exactly the single built-in source in `Group-1` with the expected ID-bound `.dat`/`.csx` files and canonical metadata/script. User-added, modified, extra, unregistered, or malformed sources remain rejected.

The CLI now normalizes `--out` with `Path.GetFullPath` and `Path.TrimEndingDirectorySeparator` before deriving report, staging, and destination paths. The exporter applies the same normalization. Scaffold checks the normalized report sidecar against the normalized input spec before reading/exporting, so the report writer cannot replace its input.

Verification commands and actual results:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
```

The full authoring suite passed **70 tests, 0 failed, 0 skipped**. `ProjectScaffoldTests.CliCreatesAndReusesValidNonRunnableScaffold` invokes the built CLI for the report collision, invalid explicit context with a missing native DLL reference, missing and invalid assembly references, Designer-default retry and modified-source rejection, trailing-separator creation/retry, rejected-request no-partial-output checks, the existing hard-link guard, and normal report output. The CLI build succeeded with **0 warnings and 0 errors**. `git diff --check` passed; Git emitted only the repository's LF-to-CRLF working-copy notices.

The previous manual Designer confirmation still applies to the unchanged, corrected disposable scaffold and Designer runtime recorded above. No additional manual UI step is pending for these report/verification follow-up fixes. Automated T06 work is complete and ready for Sol's T06 re-review; T07 has not started.

#### T06 final re-review fixes

Resolved the three findings from Sol's latest T06 re-review. Changed files for this pass were `src/Pixel.Automation.Authoring.Cli/Program.cs`, `src/Pixel.Automation.Authoring/ProjectExporter.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/ProjectScaffoldTests.cs`, and this handoff.

| Probe through built CLI | Exit | Actual result |
| --- | ---: | --- |
| `scaffold --spec \\?\<workspace>\Collision.report.json --context <context> --out <workspace>\Collision` | 2 | `REPORT_DESTINATION_INVALID`; spec SHA-256 unchanged and no project directory. Regression retains ordinary exact-path overlap, hard-link sentinel hash, and normal sibling JSON report coverage. |
| Verify a scaffold with both saved `authoring-context.json` and adjacent `context.json` containing `{}`, omitting `--context` | 0 | Uses the exact discovered `authoring-context.json`; report says `scaffold`. Explicit `--context` still selects the requested context and missing explicit context returns `VERIFY_CONTEXT_INVALID`. |
| Register a Designer-shaped `Empty Data Source`, change its metadata type to `CsvDataSourceConfiguration` with `TargetTypeName=EmptyModel` and existing `extra.csv`, then retry scaffold | 2 | `OUTPUT_EXISTS`; the pre-call SHA-256 map of all project files is unchanged. The actual native default source retry still exits 0 and preserves project ID, version, and the pre-call hash map. |

Scaffold rejects extended device paths for the input spec before reading or exporting it. Saved context discovery now returns the specific discovered file, avoiding a later lookup that could select a different sibling file. Reuse requires the default source metadata to be exactly `DataSourceConfiguration`, in addition to the expected `EmptyModel` value, source ID, script and native default fields.

Verification commands and results:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
```

The full suite passed **70 tests, 0 failed, 0 skipped**. CLI build succeeded with **0 warnings and 0 errors**. `git diff --check` passed with only the existing LF-to-CRLF notices. The existing user-confirmed successful Designer load remains recorded above. T06 is ready for Sol's re-review; T07 has not started.

#### T06 final re-review follow-up

Closed the two remaining T06 findings. This pass changes `src/Pixel.Automation.Authoring.Cli/Program.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/ProjectScaffoldTests.cs`, and this handoff.

The scaffold report guard now opens existing spec and report paths and compares Windows volume serial and file index before export. It therefore catches the same physical file reached through a junction as well as ordinary path equality. It fails closed if Windows cannot supply identity metadata. The regression creates a disposable directory junction, points `--spec` through the alias to the physical sibling report file, and confirms exit `2`, `REPORT_DESTINATION_INVALID`, unchanged SHA-256, and no project output. The extended path, ordinary exact-path overlap, hard-link sentinel, and normal sibling report tests remain covered.

Implicit `verify` discovery now searches ancestors only for `authoring-context.json` and passes that exact file through. It does not treat an arbitrary `context.json` as a saved context. The CLI regression verifies successfully with `{}` files at both the scaffold root and native project directory while a valid saved `authoring-context.json` exists. Explicit `--context` still checks `context.json` and `authoring-context.json` in the selected directory and retains its structured invalid-context diagnostic.

The two direct CLI probes ran in disposable temp workspaces through the CLI regression. The junction alias probe returned exit `2` with `REPORT_DESTINATION_INVALID`, unchanged input hash, and no project. The nearest native-directory `{}` context probe returned exit `0` and `projectState: scaffold`, using the valid saved `authoring-context.json` in the ancestor. The sibling `{}` context probe also returned exit `0`. Existing native Designer source retry and metadata rejection assertions remain in the same CLI test.

Verification commands and actual results:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
```

Full suite passed **70 tests, 0 failed, 0 skipped**. CLI build succeeded with **0 warnings and 0 errors**. `git diff --check` passed with the repository's LF-to-CRLF notices. The previously user-confirmed Designer load remains as recorded in the earlier T06 handoff. T06 is ready for Sol's re-review and T07 remains unstarted.

## T07 implementation handoff

T07 adds native fixture and test append through project-plan and project-apply. The request uses the existing AutomationSpec fixture, test, data source, and step types. The selected project must have an active local version. With no --fixture, the request adds one fixture and its tests. With --fixture, it adds tests under that native fixture ID and uses its live initializer, metadata and process scope. The existing data model and application pool supply the types and applications. For T07, use fresh fixture, test, source and step keys for each append.

The plan lists the files to add or update and records the request hash and the selected project's base revision. Apply stages and verifies the live version again and checks that the approved plan still matches. It publishes only the affected artifacts. New files are published before fixture membership and project references. A publish exception rolls back completed file operations. T08 covers competing applies and crash recovery, along with edits to existing cases.

### Files changed

- src/Pixel.Automation.Authoring/ProjectAppendService.cs
- src/Pixel.Automation.Authoring/ProjectExporter.cs
- src/Pixel.Automation.Authoring/NativeProjectVerifier.cs
- src/Pixel.Automation.Authoring.Cli/Program.cs
- src/Unit.Tests/Pixel.Automation.Authoring.Tests/ProjectScaffoldTests.cs
- examples/authoring/README.md
- docs/agent-authoring-tasks.md and this handoff

### Verification

Commands ran from the repository root.

~~~powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
pwsh -NoProfile -File (Join-Path $env:TEMP 'pixel-t07-probe.ps1')
~~~

The full suite passed **71 tests, 0 failed, 0 skipped**. The CLI built with **0 warnings and 0 errors**. The new CLI regression stages an initial fixture, adds a test using a live native fixture initializer, and appends a second fixture after a native order edit. It checks parent IDs, root tags, membership, maximum native order, and unaffected file hashes. An invalid script failed planning with SCRIPT_COMPILATION. A valid approved plan failed during apply staging after a runtime reference was removed, with DESIGNER_REFERENCE_MISSING. Both exited 2, left the entire native file hash map unchanged, and left no result file or staging directory.

The direct CLI and normal runner proof used disposable workspace C:\Users\Nish26\AppData\Local\Temp\pixel-t07-review-e1eec456876c45d18eb74da686b47a7d. It reused the catalog from the disposable T06 runtime and saved the scaffold and append input JSON, plans, apply results, native verify report and runner package in this workspace. The two append operations used these command forms:

~~~powershell
dotnet $cli scaffold --spec "$workspace\scaffold.json" --context $context --out "$workspace\scaffold"
dotnet $cli project-plan --project $project --version 1.0.0.0 --spec "$workspace\new-fixture.json" --context $context --out "$workspace\new-fixture-plan.json"
dotnet $cli project-apply --project $project --version 1.0.0.0 --spec "$workspace\new-fixture.json" --context $context --plan "$workspace\new-fixture-plan.json" --out "$workspace\new-fixture-apply.json"
# The probe added liveValue to the existing fixture initializer and edited its native description.
dotnet $cli project-plan --project $project --version 1.0.0.0 --fixture $fixtureId --spec "$workspace\append-test.json" --context $context --out "$workspace\append-test-plan.json"
dotnet $cli project-apply --project $project --version 1.0.0.0 --fixture $fixtureId --spec "$workspace\append-test.json" --context $context --plan "$workspace\append-test-plan.json" --out "$workspace\append-test-apply.json"
dotnet $cli verify --project $project --context $context --out "$workspace\verify"
Push-Location "$workspace\runner"
try { .\pixel-run.exe run with-import "$workspace\suite.zip" 'true' 'InitializeDefault()' }
finally { Pop-Location }
~~~

Both plans and applies exited 0. The first append published ten file changes. The second published eight and updated only the parent fixture metadata and project reference manifest among the existing files. The full SHA-256 comparisons preserved the existing project file, fixture process, live initializer, initial test and unrelated files. Native verify exited 0 and reported runnable. Project ID a97e9d52-1324-a5eb-2ec1-5aa6a6282c74 and version 1.0.0.0 stayed the same. Fixture 2725ff5d-2217-20bd-d0b4-5ee49870a71b kept initial test 236fd713-ca5d-df30-b7c4-932cb6c07a56 and registered appended test 630d1ffa-e28c-ea94-a35f-f04ff4ee5b01.

The normal .NET 10 Pixel runner reported **4 passed, 0 failed**, exit 0. Row assertions wrote the following evidence to runner\t07-rows.txt:

| Case | Alpha row | Beta row |
| --- | --- | --- |
| T07 Initial | initial:alpha:11 | initial:beta:12 |
| T07 Appended | appended:alpha:42 | appended:beta:42 |

The normal runner log is `runner\logs\Pixel-Automation-20261109.txt` in the proof workspace.

## T08 implementation handoff

Luna built the native test update and the end-to-end CLI regression. The staged service adds case mapping, revision checks, and a recoverable writer. The authoring CLI exposes `project-update-plan`, `project-update-apply`, and `project-recover`. The append commands use the same project lock and journal.

The first update binds a logical case key to explicit native fixture and test GUIDs. Later requests resolve the same case key from the selected version's `.pixel-authoring-cases.json`. Applying keeps the test ID, order, fixture membership, and other native metadata. It verifies the staged version before publishing. A blank `dataSource` keeps the current source. An explicit new source gets its own case and content based identity. Old sources and shared scripts stay in place. New step and script identities are scoped by test, so two appended cases can use the same local step key.

An identical replay against the resulting native revision reports zero changes. If an intervening change invalidates the revision, apply returns `STALE_REVISION`. The lock serializes authoring commands for the native project. Keep Designer idle during the write. An in-process publication failure rolls back automatically. An interrupted write leaves the backed-up bytes and journal available to `project-recover`. Recovery checks recorded hashes before writing and reports `RECOVERY_CONFLICT` if a file has a later external edit.

### Verification

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
git diff --check
pwsh -NoProfile -File (Join-Path $env:TEMP 'pixel-t08-probe.ps1')
```

The full suite passed **76 tests, 0 failed, 0 skipped**. The CLI built with **0 warnings and 0 errors**. The CLI regression created two cases using the same local step key, updated one, kept its ID and sibling hashes, rejected rebinding, replayed with an empty write set, replaced a data source while preserving its predecessor, and rejected a Designer-style post-plan edit.

The write transaction tests injected a failure after both an addition and a replacement were published. They verified immediate rollback on an I/O exception and recovery by a fresh writer after a simulated interruption. They also verified that recovery preserves an external edit and leaves the journal for inspection. A separate disposable CLI probe held the project lock from another process and received `PROJECT_BUSY` with exit 2. After release, `project-recover` exited 0, restored the prior native file hash, removed the added script, and cleared the journal. The recovery copy is `C:\Users\Nish26\AppData\Local\Temp\pixel-t08-recover-1b4da34714594675a13f7e85159a6271`.

### Normal runner proof

The direct probe used a disposable copy of the T07 project in `C:\Users\Nish26\AppData\Local\Temp\pixel-t08-proof-aa3741db1dfc4b928ff88271d6e8ad50`. Plan and apply each reported three affected files. Edited test `630d1ffa-e28c-ea94-a35f-f04ff4ee5b01` kept its native ID, order and source `45a2136f-b41b-aa5c-84c0-31585143a6f8`. Test `236fd713-ca5d-df30-b7c4-932cb6c07a56` and every other existing file stayed byte-identical. The original approved plan replayed with zero changes and the entire hash map matched. After the fixture initializer received a live edit, the next approved plan exited 2 with `STALE_REVISION` and no further hash changes.

The native verifier reported `runnable`. The probe packaged the updated native project and ran the normal .NET 10 runner in offline mode with `pixel-run.exe run with-import suite.zip true InitializeDefault()`. It exited 0 and reported **4 passed, 0 failed**. The edited case produced `edited:alpha:84` and `edited:beta:84`. The sibling still produced `initial:alpha:11` and `initial:beta:12`. The runner log and row marker files are in the proof workspace's `runner` directory.

R03 is the next review gate.

## R03 persistence review

Reviewed the create, append and update path with Luna, including the native artifact write set, case IDs, data source associations, reference pins, revision checks, writer lock, rollback and recovery. The six focused authoring tests passed. The normal runner proof in T08 recorded four passing rows across the edited case and its untouched sibling.

### Manifest finding and fix

- **P2. A case edit republishes `References.ref` when its references have not changed.** The disposable pin probe updated the T02 Playwright case while keeping its two control pins at `1.0` and its existing data source. Apply exited 0 and preserved the pin values, but its plan included `References.ref`. The native serializer rewrote the editor reference and import collections from their `$type`/`$values` representation to plain arrays. Update should leave the manifest byte-identical when its references are unchanged. A reference delta should update only the affected collections, preserving unrelated native metadata. The unconditional serialization is in `ProjectExporter.BuildUpdateArtifacts`.

The pin probe is in `C:\Users\Nish26\AppData\Local\Temp\pixel-r03-pin-47c81b07b9134dc4bc0369ec6e92091d`. In the second probe, a conflicting `9.0` pin rejected a request for capture `1.0` with `CONTROL_VERSION_CONFLICT`, exit 2, and an unchanged manifest hash.

### Designer cross-check

The disposable Designer runtime is `C:\Users\Nish26\AppData\Local\Temp\Pixel-R03-Designer-32a762000dc947558c34c81e669049ea`. Its staged project matched all 23 files from the T08 runner proof by SHA-256. Catalog and native verify exited 0 against the copied runtime. The user opened **T07 Native Append Proof**, version `1.0.0.0`, in Designer and confirmed that **T07 Fixture** showed **T07 Initial** followed by **T07 Appended**. Native metadata records `source-a` and `source-b` for those cases, respectively.

The Designer cross-check passed.

Append and update now use `NativeReferenceManifest` to write only new fixture registrations, control pins, and data-source memberships. With no additions, the manifest is left byte-identical. With additions, the writer inserts entries in the affected arrays and preserves the existing JSON, including typed collection wrappers and extension fields.

- The focused CLI regression passed. A case-only plan omitted `References.ref` and apply preserved its hash. Adding a replacement data source preserved the typed editor references, root and group extension fields, and prior source registration.
- The original Playwright pin probe passed on a fresh disposable copy at `C:\Users\Nish26\AppData\Local\Temp\pixel-r03-manifest-fix-7acbea1c6add49dfbb55ff98364b6224`. Plan and apply exited 0 with no manifest change. The mismatched pin still returned `CONTROL_VERSION_CONFLICT` with the manifest hash intact.
- A separate scaffold and append probe at `C:\Users\Nish26\AppData\Local\Temp\pixel-r03-add-references-b6e9cda984924a76af76a91a0da973ff` added a fixture, data source group, and two control pins. It preserved the existing editor references and exact extension text. Native verify exited 0 and reported `runnable`.
- The full authoring suite passed **76 tests, 0 failed, 0 skipped** with `dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"`.

R03 passed. Prefab tasks T09, T10 and R04 are deferred. T11 is the next run milestone.

## Notepad UIA trial and recovery evidence

The user provided a Notepad scenario and three saved UIA captures from the .NET 8 Designer inventory. A disposable .NET 10 workspace copied those captures and used the authoring CLI to discover the app, scaffold **NotePad Demo** version `1.0.0.0`, and append **Edit Fixture → Verify Can Edit**. Setup launches Notepad and teardown closes it. The case sets the editor value from the script variable `noteText`, waits two seconds, invokes File, waits one second, and invokes Exit. The CLI verified the native project as runnable and the authoring suite passed 76 tests.

The user ran the case in Designer and confirmed it worked after two lookup corrections.

- **Process handoff after launch.** The PID returned by launch differed from the PID that owned the Notepad window. Lookup failed with process matching enabled, even when the root name was already empty. The user turned off `MatchProcessId` for this disposable app locator, and the saved `Automation.proc` records `false`.
- **Root name changes after typing.** The root window's UIA name changes when the editor content changes. Removing the exact root `NameProperty` constraint lets the File and Exit lookups continue to use the other captured identity fields.

The successful Designer log records the editor value, both waits, both invocations, case completion, and fixture teardown. The evidence is in `C:\Users\Nish26\AppData\Local\Temp\Pixel-Notepad-Demo-ef8b74ad8a784cb981edc2fd11b8bcd5\logs\Pixel-Automation-20261109.txt`. The earlier failure at lines 478–484 records a window lookup failure with an empty root name. Lines 515–539 record the successful run.

For T11, preserve the lifecycle phase, native step and control IDs, and original exception or diagnostic in the run report. For T12, distinguish a process handoff from selector drift. Prefer rebinding to a uniquely verified window owner when the launcher PID is stale. If the evidence supports relaxing a volatile title, propose a change to that root predicate while retaining the remaining identity constraints. If more than one window matches, return candidates for review. The demo's local process filter change does not change the runtime default.

## T11 · Structured isolated run

Implemented `run-local`, a narrow CLI operation that takes a native project directory, exact version, fixture and/or case selector, normal Pixel runner runtime, and a new or empty disposable workspace. The command stages the selected native version and referenced application resources into a runner package, copies the normal runner runtime into the workspace, forces the copied runtime into offline mode, and invokes `pixel-run.exe run with-import`. The source project is only read; pre/post file SHA-256 snapshots are compared and returned. A populated workspace, linked path, invalid project/version/selection, or invalid report destination is rejected. The report and runner evidence remain in the disposable workspace for review.

The version 1 JSON report contains project/version and fixture/case IDs, ordered row records with each runner result and original exception details, skipped case IDs, lifecycle phase and completed/failed phases, native process component IDs and project control references, bounded `lookupEvidence` lines for locator, window, process-ID and control matching, runner exit code, evidence paths, source-preservation result, and workspace cleanup status. The full runner log is preserved even when no targeted lookup lines are found. Outcome values include `passed`, `assertionFailure`, `testFailure`, `setupFailure`, `runnerFailure`, and `zeroExecuted`. CLI exit codes are 0 for pass, 1 for assertion/test/setup/process failure, and 2 for a zero-row selection or invalid request. In these probes Pixel's normal runner exited 0 for both passing and failing tests; the returned native session results distinguished them.

Runner results are captured by an opt-in `PIXEL_LOCAL_RUN_RESULTS` file written by the ordinary runner's `TestSessionManager`. The writer only accepts a new path inside the runner's working directory and uses create-new semantics. The CLI supplies a path under its disposable runtime's `local-results` folder. This preserves Pixel's actual row results and exception stack traces rather than inferring outcome from process exit status or console text. The runner workspace is kept after execution, so log, stdout, stderr, package, and native session result paths stay available. No manual desktop run was needed.

### Verification commands

```powershell
dotnet build src/Pixel.Automation.Test.Runner/Pixel.Automation.Test.Runner.csproj -f net10.0-windows --no-restore -v:q
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj -f net10.0-windows --no-restore -v:q
```

The runner build succeeded with 3 existing warnings (`NU1510` and nullable annotations in `TypeResolver.cs`), 0 errors. The authoring CLI build succeeded with 0 warnings and 0 errors. The final authoring suite passed **76 tests, 0 failed, 0 skipped** in 55 seconds.

All probes used script-only native project **T07 Native Append Proof**, project `a97e9d52-1324-a5eb-2ec1-5aa6a6282c74`, version `1.0.0.0`, fixture **T07 Fixture** (`2725ff5d-2217-20bd-d0b4-5ee49870a71b`), and case **T07 Initial** (`236fd713-ca5d-df30-b7c4-932cb6c07a56`). Each variant was copied to its own source directory; the command then copied it again into its run workspace and ran the selected native case. The common invocation was:

```powershell
dotnet $cli run-local --project "$source" --version 1.0.0.0 --fixture 2725ff5d-2217-20bd-d0b4-5ee49870a71b --case 236fd713-ca5d-df30-b7c4-932cb6c07a56 --runner "$runner" --workspace "$workspace" --out "$workspace\result.json"
```

`$cli` resolved to `E:\dev\pixel-automation-1\src\Pixel.Automation.Authoring.Cli\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll`; `$runner` resolved to `E:\dev\pixel-automation-1\.builds\Debug\Runner\net10.0-windows`. The final disposable proof root is `C:\Users\Nish26\AppData\Local\Temp\pixel-t11-final-confirm-1bfd09574ae44c71934be138dd4e8b54`.

| Probe | Source adjustment | CLI exit / runner exit | Actual report and preservation |
| --- | --- | --- | --- |
| Pass | Unmodified script-only project copy | 0 / 0 | `passed`; 2 rows, both `passed`; lifecycle `complete`; fixture teardown observed; source flag `true` and all source hashes unchanged. Report: `workspace-pass\result.json`. |
| Assertion failure | Replaced selected test's inline script with `if (Amount != 999) throw new System.Exception("Assertion failed: expected Amount 999.");` | 1 / 0 | `assertionFailure`; 2 rows, both `failed`; original `Exception` message and stack trace retained; lifecycle `testExecution`; fixture teardown observed; source flag `true` and hashes unchanged. Report: `workspace-assertion\result.json`. |
| Zero rows | Cleared `TestDataId` on the selected native `.test` file in its disposable source copy | 2 / 0 | `zeroExecuted`; 0 rows; lifecycle `selection`; selected case and the other case listed as skipped; fixture teardown observed; source flag `true` and hashes unchanged. Report: `workspace-zero\result.json`. |
| Setup failure | Replaced the selected test script with `throw new System.Exception("setup failure: deliberate T11 probe");` | 1 / 0 | `setupFailure`; 0 result rows; failed lifecycle phase `testSetup`; original runner error lines retained; fixture teardown was not observed because Pixel failed to open the test case; source flag `true` and hashes unchanged. Report: `workspace-setup\result.json`. |

For each row above, the report's evidence paths point to the selected-project ZIP, copied runner workspace, runner console/stderr, normal runner log, and `runtime\local-results\pixel-runner-results.json`. The script-only run had no selector failure, so it returned no targeted lookup lines; its full runner log remains available. The passing report's native component IDs were `09e9b5ce-e90f-6263-4b2c-d3d3f0f81e2c`, `548c7df2-823a-44f9-bf81-98328f57c966`, `39328e9a-7b08-4dc5-a046-ca497392b158`, `f9eae052-009d-4f13-8f24-57ba73eff4ae`, `6910a3f7-0dbd-4678-a510-8890e177b8a8`, `21eadf9d-e68d-4a30-9f3d-3666eb111cc0`, `e9578dec-2d62-4891-aacd-33a09f45f2bf`, `ea31d2ac-a8ab-42fa-acf7-c7428ffccd64`, `890b1114-d757-4445-be29-a5db9c5a24b2`, `b799ec55-36a9-4c0c-a439-0d1b088eed25`, and `f7d109f0-4807-28db-859b-ed821be87af6`. This script-only project has no native control references, so `nativeControlIds` was empty. The setup probe retained the original failure text `setup failure: deliberate T11 probe. Failed to open test case 236fd713-ca5d-df30-b7c4-932cb6c07a56` in diagnostics. T11 returns row indices and outcomes, but the native runner currently serializes each data row using its model type name (`Pixel.Generated.T07Proof.Row`) rather than its field values; row-value capture is not claimed. T12 provenance and repair behavior remain unimplemented.

**T11 automated verification is complete. T12 is next.**

### T11 final follow-up — completed for re-review

This verification supersedes the earlier T11 follow-up results. T12 has not started.

The runner now catches a case execution exception, records it against the active case, completes the fixture teardown and close path, and then continues to environment teardown. The original exception remains in the structured session result. When a native structured result is available, `LocalRunService` uses it for outcome and failure classification. Log parsing still records completed lifecycle phases and is used for failure inference only when no native result exists.

The tracked harness uses `t11-two-case-spec.json` with `ProjectExporter.Export`. It copies the selected runner to a disposable seed runtime, empties that runtime's `Applications` inventory, and discovers native project, fixture, and case IDs from its own export. It does not read or require the Designer build.

Commands run:

```powershell
dotnet build src/Pixel.Automation.Test.Runner/Pixel.Automation.Test.Runner.csproj --no-restore -v:q
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
git -c core.whitespace=cr-at-eol diff --check
```

Runner and CLI builds succeeded. The runner build reported 5 existing warnings and no errors. The CLI build reported one existing `NU1510` warning and no errors. The authoring suite passed **79 tests, 0 failed, 0 skipped**. The harness passed. Artifacts are retained at `C:\Users\Nish26\AppData\Local\Temp\pixel-t11-cli-regression-d99dee42db5940b39ff6472b3a8b48ce`.

The generated project ID was `98ff1fed-3ed9-3c2c-5436-8db384353e92`, fixture ID `84f413d3-fe53-339b-4834-f24e0703bfdb`, case one `2c13c095-6f14-e9c7-1567-a79737c2b5c8`, and case two `a77f915b-ee15-97fd-308d-77416e9e9f69`.

| Probe | CLI exit | Report and native result |
| --- | --- | --- |
| Real seed pass | 0 | `passed`, two passing rows in report and native JSON. |
| Seeded stale passing runner, followed by two assertion failures | 1 | `assertionFailure`, two failed rows in the report and fresh native JSON. Seeded runner and source runner tree snapshots remained unchanged. |
| Passing case named `Confirm Failed to open test case error` | 0 | `passed`, two passing rows, zero native lifecycle failures. |
| Extended project path overlap | 2 | `RUN_WORKSPACE_INVALID`; source tree entries and file hashes unchanged. |
| Extended runner path overlap | 2 | `RUN_WORKSPACE_INVALID`; source tree entries and file hashes unchanged. |
| Non-aborting per-row setup error | 1 | `setupFailure`; first row passed and second failed; native `testSetup` failure has `abortsRun: false`. |
| Malformed fixture `.proc`, Fatal logging | 1 | `runnerFailure`; zero rows; native result retains the original parse exception. |
| Malformed second-case `.proc`, Fatal logging | 1 | `runnerFailure`; two completed passing rows; one native parse failure with case two ID. |
| Malformed second-case `.proc`, normal logging | 1 | `runnerFailure`; two completed passing rows; report contains the parse diagnostic once and native JSON records it once with case two ID. Fixture teardown and environment teardown both completed. |
| First case initialization failure, normal logging | 1 | `runnerFailure`; zero rows; first case aborted. Fixture close and environment teardown completed and appear in the retained log. |
| First case initialization failure, Fatal logging | 1 | `runnerFailure`; zero rows; original exception, stack, and case ID in native JSON. |
| Second case initialization failure, Fatal logging | 1 | `runnerFailure`; two earlier passing rows retained; second case abort and original exception, stack, and case ID in native JSON. |

`git status --short --untracked-files=all` includes the harness project, PowerShell harness, and JSON seed input under `src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/`. The generated source project remained unchanged. No manual desktop run was needed. **T11 is ready for re-review. Stop before T12.**
### T11 re-review follow-up — lifecycle cleanup and literal runner markup

This section records the additional T11 fixes and supersedes the earlier cleanup observations where they differ. T12 has not started.

`ProjectManager.RunAllAsync` now tears down the environment in an outer `finally` after environment setup starts. Each fixture whose open is attempted has teardown and close in a fixture `finally`; close is attempted even if teardown throws or records its own failure. Cleanup exceptions and failed close results are recorded separately, leaving the original execution exception, case ID, and completed rows intact. Project, fixture, and case display names are escaped before entering Spectre markup in both the run output and list tree.

Verification commands:

```powershell
dotnet build src/Pixel.Automation.Test.Runner/Pixel.Automation.Test.Runner.csproj --no-restore -v:q
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
git -c core.whitespace=cr-at-eol diff --check
```

The runner build succeeded with 5 existing warnings (NU1510 and nullable annotation warnings) and 0 errors. The CLI build succeeded with 0 warnings and 0 errors. The full authoring suite passed **79 tests, 0 failed, 0 skipped**. The Git-visible CLI harness exited 0. The final harness artifacts are under `C:\Users\Nish26\AppData\Local\Temp\pixel-t11-cli-regression-f39cbca900f74dc8ad5fb93c71718aef`.

| Harness probe | CLI exit | Report and evidence |
| --- | ---: | --- |
| Malformed fixture `.proc`, normal logging | 1 | `runnerFailure`, 0 rows, one runner diagnostic. Report lists `environmentSetup` and `environmentTeardown` completed. The retained log confirms `Environment setup completed` precedes `Environment teardown completed`. Report: `normal-fixture-proc\result.json`; native result: `normal-fixture-proc\runtime\local-results\pixel-runner-results.json`; log: `normal-fixture-proc\runtime\logs\Pixel-Automation-20261110.txt`. |
| Malformed fixture `.proc`, Fatal logging (preserved probe) | 1 | `runnerFailure`, 0 rows; native JSON retains the original JSON parse failure. Report: `fatal-fixture-proc\result.json`; native result: `fatal-fixture-proc\runtime\local-results\pixel-runner-results.json`. Fatal logging suppresses lifecycle log evidence; the normal logging probe above verifies environment cleanup. |
| Malformed second-case `.proc`, normal logging | 1 | `runnerFailure`, both earlier rows passed; report has the parse diagnostic once; native JSON has one parse failure with case two ID `a77f915b-ee15-97fd-308d-77416e9e9f69`. `fixtureTeardown` and `environmentTeardown` are completed. Log order confirms fixture closure before environment teardown. Report: `normal-case-proc\result.json`; native result: `normal-case-proc\runtime\local-results\pixel-runner-results.json`; log: `normal-case-proc\runtime\logs\Pixel-Automation-20261110.txt`. |
| Malformed second-case `.proc`, Fatal logging (preserved probe) | 1 | `runnerFailure`, both earlier rows passed; report has one diagnostic and native JSON records one parse failure with case two ID. Report: `fatal-case-proc\result.json`; native result: `fatal-case-proc\runtime\local-results\pixel-runner-results.json`. |
| Unselected case display name `Case two [not-a-color]` | 0 | `passed`, two passing rows in report and native JSON, with fixture teardown and environment teardown completed. The harness confirms the fixture-close log precedes the environment-teardown log. Report: `literal-markup-display-name\result.json`; native result: `literal-markup-display-name\runtime\local-results\pixel-runner-results.json`; log: `literal-markup-display-name\runtime\logs\Pixel-Automation-20261110.txt`. |

The harness still runs the earlier T11 pass, assertion failure with a seeded stale result, display-name false-classification, project and runner extended-path overlap, per-row setup failure, first/second case initialization abort, and Fatal malformed fixture/case probes. It generates its own two-case project from checked-in `t11-two-case-spec.json` through the exporter, with an empty disposable application inventory. The generated source project snapshot remained unchanged. No manual desktop run was required.

Changed in this follow-up: `src/Pixel.Automation.Test.Runner/ProjectManager.cs`, `src/Pixel.Automation.RunTime/TestRunner.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1`, and this handoff. `git -c core.whitespace=cr-at-eol diff --check` passed. **T11 is ready for re-review. Stop before T12.**

### T11 final re-review follow-up — fixture open failures and structured lifecycle records

The final follow-up fixes failed fixture opening and carries native lifecycle failures into the CLI report. `TryOpenTestFixture` now records the original exception and stack under `fixtureSetup` with the fixture's abort status. `ProjectManager` skips that fixture's cases when opening returns false, then still attempts fixture teardown, fixture close, and environment teardown. The CLI classifies an aborted `fixtureSetup` as `setupFailure`. Existing case initialization aborts retain their previous `runnerFailure` classification. The report's additive `lifecycleFailures` array exposes phase, exception type, message, stack trace, case ID, and abort status while preserving `diagnostics` and `abortedCaseIds`.

The harness now injects the parse and cleanup failures independently. The fixture script counts its normal open and per row invocations, then throws during one time teardown. Both earlier rows passed. The malformed second case produced exactly one parse failure associated with case `a77f915b-ee15-97fd-308d-77416e9e9f69`. The separate `fixtureTeardown` failure remains a second record in the report and native session JSON.

The fixture initialization regression throws on the first fixture script invocation and succeeds when cleanup invokes it again. Both normal and Fatal logging runs exited 1 with `setupFailure`, zero rows, and the original exception and stack in both JSON files. The normal log confirms fixture closure before environment teardown.

Verification commands and results:

```powershell
dotnet build src/Pixel.Automation.Test.Runner/Pixel.Automation.Test.Runner.csproj --no-restore -v:q
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
git -c core.whitespace=cr-at-eol diff --check
```

Both builds exited 0. The runner build reported one existing `NU1510` warning. The CLI build reported 0 warnings. The authoring suite passed **79 tests, 0 failed, 0 skipped**. The T11 harness exited 0 and retained all prior probes.

| Probe | CLI exit | Result |
| --- | ---: | --- |
| Malformed second case `.proc` plus separate fixture teardown failure | 1 | `runnerFailure`, two passing rows. The report and native JSON each contain one parse failure with case two ID and one distinct `fixtureTeardown` failure. |
| Fixture initializer throws once, normal logging | 1 | `setupFailure`, zero rows. The report and native JSON contain the original exception and stack. Fixture close appears before environment teardown in the log. |
| Fixture initializer throws once, Fatal logging | 1 | `setupFailure`, zero rows. The report and native JSON contain the original exception and stack despite Fatal log filtering. |

The run's transient report and native-result paths were under `C:\Users\Nish26\AppData\Local\Temp\pixel-t11-cli-regression-cb8e416e2364496ba301f8521ac1c090` in `parse-and-teardown-failure`, `normal-fixture-initializer-failure`, and `fatal-fixture-initializer-failure`. The script removed the entire generated root in its `finally` block after the run. A cleanup-only mode removed the older T11 harness roots created in prior iterations. A post-run check found zero `pixel-t11-cli-regression-*` directories in temp.

T11 is ready for re-review. T12 has not started.

### T11 remaining review findings and verification workspace

The latest re-review found three items to close before T12.

1. Classify an abort as `setupFailure` only when the same native lifecycle record has `phase == "fixtureSetup"` and `abortsRun == true`. A non-aborting fixture setup error followed by a case abort should retain `runnerFailure`. Add a regression for that combination.
2. Scope harness cleanup to the scratch directory owned by the current run. Remove the wildcard cleanup mode, which can remove another active run's directory, and surface cleanup failures with the affected path.
3. Restore the earlier first-case initializer abort probe alongside the new fixture initializer probes. Verify that the first case is recorded as aborted and no later case executes. The preceding handoff's claim that all prior probes were retained needs this correction.

Build and test in the existing checkout on `E:`. Use its built CLI and runner for routine verification. The existing runner build is the source for `run-local`, which stages a writable runtime and project data to verify its isolation contract. Direct `run with-import` can replace the runtime's configured application and automation directories, so give import checks their own scratch area.

Keep harness scratch under an ignored directory on `E:`, such as `.builds/t11-verification`. Reuse the source build for seed generation and ordinary probes wherever supported. Create a separate runtime variant only when a probe must change settings or seed runner state. Read each probe's JSON and required log evidence, retain a compact summary, and delete that probe's scratch data before the next probe. Apply the same cleanup on failure. Record the commands, outcomes, and cleanup check in this handoff.

### T11 remaining findings — completed for re-review

The CLI now classifies an aborted run as `setupFailure` only if the same structured lifecycle failure has `phase == "fixtureSetup"` and `abortsRun == true`. A non-aborting one-time fixture setup failure followed by an abort while opening the first case remains `runnerFailure`.

The harness again covers a first-case initializer abort separately from the fixture initializer failures. It asserts that the first case ID is in `abortedCaseIds` and that the report contains no rows, so the later case does not run. The combined classification regression records a non-aborting `fixtureSetup` failure and an aborting `testSetup` failure on the first case; it requires exit 1 and `runnerFailure`.

Harness scratch is created under `.builds/t11-verification` on `E:`. Each `run-local` report, native result JSON and required log are loaded before that probe's workspace is deleted in `finally`. Cleanup failures identify the path and fail the harness. The harness has no wildcard cleanup mode; its final cleanup removes only the unique `run-<guid>` root created by that invocation, then removes the empty parent. Fatal logging and the stale-result regression use isolated runtime variants. The existing checkout's runner build is reused for ordinary runs and as the source for `run-local`.

Verification commands and actual results:

```powershell
dotnet build src/Pixel.Automation.Test.Runner/Pixel.Automation.Test.Runner.csproj --no-restore -v:q
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
git -c core.whitespace=cr-at-eol diff --check
```

The runner build exited 0 with one existing `NU1510` warning. The CLI build exited 0 with 0 warnings. The authoring suite exited 0: **79 passed, 0 failed, 0 skipped**. The Git-visible T11 harness exited 0. PowerShell parsing reported 0 errors, and `git -c core.whitespace=cr-at-eol diff --check` passed. The generated source project and source runner snapshots were unchanged. The harness's final cleanup check confirmed that the unique run root and the now-empty `.builds/t11-verification` directory were removed; every per-probe workspace reported `perProbeScratchCleaned: true`.

The generated native IDs were project `98ff1fed-3ed9-3c2c-5436-8db384353e92`, fixture `84f413d3-fe53-339b-4834-f24e0703bfdb`, first case `2c13c095-6f14-e9c7-1567-a79737c2b5c8`, and second case `a77f915b-ee15-97fd-308d-77416e9e9f69`. The successful harness run ID was `5615fc534c7040879e10999a6bb451cb`. JSON and log paths below were captured and checked before workspace cleanup; those scratch artifacts were intentionally removed rather than retained on disk.

| Probe | CLI exit | Outcome and checked evidence |
| --- | ---: | --- |
| Seed pass | 0 | `passed`; 2 passing report rows and 2 passing native rows. |
| Stale native result followed by two assertion failures | 1 | `assertionFailure`; 2 failed report rows and 2 fresh failed native rows. The source runner and seeded runtime tree snapshots remained unchanged. |
| Passing case with display name `Confirm Failed to open test case error` | 0 | `passed`; 2 passing rows and no native lifecycle failures. |
| Unselected markup-like display name `Case two [not-a-color]` | 0 | `passed`; 2 passing rows; fixture close preceded environment teardown. |
| Extended project path overlap | 2 | `RUN_WORKSPACE_INVALID`; source tree entries and hashes unchanged. |
| Extended runner path overlap | 2 | `RUN_WORKSPACE_INVALID`; source tree entries and hashes unchanged. |
| Non-aborting per-row setup failure | 1 | `setupFailure`; first row passed, second failed; `testSetup.abortsRun == false`. |
| Malformed fixture `.proc`, Fatal logging | 1 | `runnerFailure`; 0 rows; original parse failure in native JSON. |
| Malformed fixture `.proc`, normal logging | 1 | `runnerFailure`; 0 rows; environment setup and teardown completed in that order. |
| Malformed second-case `.proc`, Fatal logging | 1 | `runnerFailure`; 2 earlier rows passed; one parse failure with second case ID. |
| Malformed second-case `.proc`, normal logging | 1 | `runnerFailure`; 2 earlier rows passed; parse diagnostic appears once in report and once in native JSON; fixture and environment teardown completed, with fixture close first. |
| Malformed second-case `.proc` plus separate fixture teardown failure | 1 | `runnerFailure`; 2 earlier rows passed; report and native JSON each have two distinct lifecycle records: the parse failure tied to case two and the teardown failure. |
| Fixture initializer throws once, normal logging | 1 | `setupFailure`; 0 rows; original exception/stack in both JSON records; fixture close precedes environment teardown. |
| Fixture initializer throws once, Fatal logging | 1 | `setupFailure`; 0 rows; original exception/stack in report and native JSON despite filtered logs. |
| Second-case initializer abort | 1 | `runnerFailure`; first case's 2 rows passed; second case ID recorded as aborted with original exception/stack. |
| First-case initializer abort | 1 | `runnerFailure`; first case ID recorded as aborted; 0 rows, so the later case produced none. |
| Non-aborting fixture setup error followed by first-case abort | 1 | `runnerFailure`; structured JSON has the non-aborting `fixtureSetup` record and separate aborting first-case setup record. This guards against classifying by phase name alone. |

The report, native JSON and log locations for each run followed `.builds/t11-verification/run-5615fc534c7040879e10999a6bb451cb/<probe>/result.json`, `<probe>/runtime/local-results/pixel-runner-results.json`, and `<probe>/runtime/logs/Pixel-Automation-20261110.txt` (Fatal log probes wrote the configured audit log). Every one of those per-probe directories was removed after the checks. This supersedes the prior T11 notes that retained repeated copies under `C:\Users\...\AppData\Local\Temp`.

Changed for this follow-up: `src/Pixel.Automation.Authoring/LocalRunService.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1`, and this handoff. **T11 is ready for re-review. Stop before T12.**

### T11 harness scratch-size and reference-layout follow-up

The T11 harness now stages only `appsettings.json`, its configured editor/code/script assemblies at their configured relative paths, the shared IO assembly and plugin assemblies under their `Plugins/<plugin-name>/` paths, plus an empty `Applications` directory. The first attempt also staged the scripting plugin DLL at the runtime root. That caused discovery to select the shorter root path and write the incorrect root-relative reference. Removing that staging entry made the exporter retain `Plugins/Pixel.Automation.Scripting.Components/Pixel.Automation.Scripting.Components.dll`, matching Pixel's plugin layout. The full harness then passed with the normal built runner and CLI.

The harness removes the seed staging directory in `finally` immediately after export and asserts it is gone before the first run. Each modified project copy is removed after its final probe. The stale-result runner is removed directly after its probe and source hash comparison. The Fatal runner is removed after its last probe. Cleanup is restricted to the current unique harness root and reports the failing path. Final cleanup removed the run root and empty parent. No data was written under `%TEMP%`.

Command and actual result:

```powershell
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
```

The T11 harness exited 0. The seed and all probe outcomes matched the table above, including two passing seed rows, two assertion-failure rows, and each lifecycle regression. The script verified `seedRuntime` was absent before the first probe, `runner-with-stale-results` was absent before the next probe, each probe workspace had been cleaned after its JSON and log were read, and `.builds/t11-verification` was absent after exit. Source project, source runner and seeded runner hashes remained unchanged. The run ID was `3e3e2340f65e4d50b6f553f900a9f983`; JSON and logs were captured from `.builds/t11-verification/run-<run-id>/<probe>/` and deleted as part of the checks.

For the user's inspection, a generated project is retained at `.builds/t11-inspection/generated-output/Automations/98ff1fed-3ed9-3c2c-5436-8db384353e92`. Its `References.ref` has been corrected to use the `Plugins/Pixel.Automation.Scripting.Components/` path. The small staging input remains there for inspection and is separate from the T11 verification scratch. **T11 is ready for re-review. T12 has not started.**

### T11 harness re-review follow-up — reference path validation and runner-copy lifetime

This follow-up addresses the seed staging path and runner-copy lifetime findings. It reuses the already built CLI and runner in this checkout; no runtime build or rebuild was needed.

Seed staging now resolves configured references only at their exact paths from `appsettings.json`. Missing configured files fail with a diagnostic containing the configured path. Supplemental IO and plugin assemblies are discovered by filename, but are staged at the actual runner-relative path discovered (including `Plugins/<plugin-name>/`). Before copying, both source and destination paths are canonicalized and checked for containment; reparse points are rejected. The harness exercises a missing configured reference and `../../sample.dll` against both source and destination roots before any copy. The escape checks rejected the reference and confirmed the calculated outside path was unchanged. After export, the harness checks the generated `References.ref` contains `Plugins/Pixel.Automation.Scripting.Components/Pixel.Automation.Scripting.Components.dll` and does not contain a root-level `Pixel.Automation.Scripting.Components.dll` reference.

The stale-result runner is now copied immediately before its probe and removed in `finally` after the report/native result checks and source/seeded-tree hash checks. The Fatal runner is removed in `finally` after its last Fatal probe, and the harness asserts it is gone before starting the final regular-runner probe. Cleanup remains scoped to this invocation’s unique scratch root and reports failed paths.

Command and result:

```powershell
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
```

The command exited **0**. Run ID: `5a69898711494678b3e8b1d75c10ba0d`. The existing CLI and runner builds were used. The seed staging folder was removed immediately after export and was absent before the first probe. The stale-result runner was absent before the next probe after its hash checks; the Fatal runner was absent before the final regular-runner probe. Every `run-local` workspace was removed after its JSON and log evidence was read. On exit, the invocation root and empty `.builds/t11-verification` parent were absent. The generated source project and source runner snapshots were unchanged.

| Harness probe | CLI exit | Report/native result |
| --- | ---: | --- |
| Seed pass | 0 | `passed`; 2 passing rows in report and native result. |
| Passing display name `Confirm Failed to open test case error` | 0 | `passed`; 2 passing rows, no lifecycle failures. |
| Unselected display name `Case two [not-a-color]` | 0 | `passed`; 2 passing rows; fixture close precedes environment teardown. |
| Stale passing result followed by assertion failure | 1 | `assertionFailure`; exactly 2 failed rows in fresh report/native result; source and seeded runner snapshots unchanged. |
| Per-row setup failure | 1 | `setupFailure`; first row passed, second failed; non-aborting `testSetup` retained. |
| Malformed fixture `.proc`, Fatal logging | 1 | `runnerFailure`; 0 rows; parse failure in native result. |
| Malformed fixture `.proc`, normal logging | 1 | `runnerFailure`; 0 rows; environment setup and teardown both completed. |
| Malformed second-case `.proc`, Fatal logging | 1 | `runnerFailure`; 2 earlier rows passed; one parse failure with case two ID. |
| Malformed second-case `.proc`, normal logging | 1 | `runnerFailure`; 2 earlier rows passed; one parse diagnostic; fixture and environment teardown completed. |
| Malformed second-case `.proc` plus separate fixture teardown failure | 1 | `runnerFailure`; 2 earlier rows passed; parse and teardown failures are distinct records in report and native JSON. |
| Fixture initializer fails once, normal logging | 1 | `setupFailure`; 0 rows; original diagnostic and stack in both JSON artifacts; close then environment teardown in log. |
| Fixture initializer fails once, Fatal logging | 1 | `setupFailure`; 0 rows; original diagnostic and stack retained despite filtered logs. |
| Second-case initializer abort, Fatal logging | 1 | `runnerFailure`; 2 earlier rows passed; second case ID and exception retained. |
| First-case initializer abort, Fatal logging | 1 | `runnerFailure`; 0 rows; first case ID recorded as aborted, later case not run. |
| Non-aborting fixture setup failure followed by case abort | 1 | `runnerFailure`; separate setup and case-abort records retained. |
| Extended project path overlap | 2 | `RUN_WORKSPACE_INVALID`; project tree entries and hashes unchanged. |
| Extended runner path overlap | 2 | `RUN_WORKSPACE_INVALID`; runner tree entries and hashes unchanged. |

Evidence was read from `.builds/t11-verification/run-5a69898711494678b3e8b1d75c10ba0d/<probe>/result.json`, each probe’s `runtime/local-results/pixel-runner-results.json`, and required runtime logs before cleanup. These scratch artifacts were removed by the harness. Changed files in this follow-up: `src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1` and this handoff. **T11 is ready for re-review. Stop before T12.**

### T11 harness re-review follow-up — root junctions and staging traversal

Seed staging now checks every existing path component from the volume root through the runner and scratch roots before reading runtime settings or creating the invocation directory. It repeats the checks immediately before a staged assembly copy and after creating destination parents. Individual reference source and destination paths still receive separate containment and reparse-point checks.

The junction regressions create runner-root and scratch-parent junctions under an invocation-owned directory on `E:`. Each calls the same root guard used before normal harness startup, expects a diagnostic naming the junction path, and verifies the junction target has no entries added. The fixtures are removed in `finally`.

The traversal regression now calls `Copy-ValidatedSeedReference`, the same staging function used for the runtime seed. It provides an existing `sample.dll` at the path reached by `../../sample.dll` and a separate sentinel at the escaped staging destination. The operation rejects with `Configured runner reference escapes its root: '../../sample.dll'` before creating destination directories. The sentinel SHA-256 was identical before and after. The successful exporter check still confirms the Scripting component is referenced only as `Plugins/Pixel.Automation.Scripting.Components/Pixel.Automation.Scripting.Components.dll`.

Command and actual result:

```powershell
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
```

The harness exited **0** with run ID `926aa5c76be24cc1a802ff93c4a4be22`, reusing the existing CLI and runner builds. Both junction probes returned their expected path-specific rejection and left target directory entries unchanged. The traversal probe returned the containment diagnostic above and preserved the sentinel hash. Existing T11 probes all completed with their prior outcomes. The stale-result runner was removed after its result/hash checks. The Fatal runner was removed in `finally` after its final Fatal probe and was absent before the final regular-runner probe. Seed staging and each `run-local` workspace were removed at their required points. Final cleanup removed the invocation root and empty `.builds/t11-verification` parent. The generated source project and source runner snapshots were unchanged.

Evidence paths for run-local outcomes were captured from `.builds/t11-verification/run-926aa5c76be24cc1a802ff93c4a4be22/<probe>/result.json`, each probe’s `runtime/local-results/pixel-runner-results.json`, and required logs before the harness deleted the scratch data. Changed files for this follow-up are `src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1` and this handoff. **T11 is ready for re-review. Stop before T12.**

### T11 final harness follow-up — startup junction timing and configured traversal input

Moved path checks for the repository, selected runner, and `.builds/t11-verification` scratch parent ahead of regression fixture creation. A copied harness under a disposable checkout with `.builds` junctioned to an external target runs the same startup path. It exits nonzero with a diagnostic naming the `.builds` junction. A filesystem watcher recorded no create or change events in the target, and its directory remained empty. Runner-root and scratch-parent junction probes also reject by path and leave their target entry lists unchanged.

The traversal fixture writes `../../sample.dll` into its own `appsettings.json`, reloads the configured reference list, and sends that entry through `Copy-ValidatedSeedReference`, the same copy function used for runtime seed staging. A real source file exists at the escaped source location. The operation reports `Configured runner reference escapes its root: '../../sample.dll'` before destination creation. The outside sentinel SHA-256 matched before and after. The exported `References.ref` assertion requires the Scripting plugin path and rejects a root-level duplicate.

Command and result:

```powershell
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
```

The full T11 harness exited 0 with run ID `ce824add085c42a6929417175d59361c`, using existing CLI and runner builds. The copied startup probe rejected `.builds` with the expected path diagnostic and watcher count 0. Runner and scratch junction targets remained unchanged. The traversal probe returned the expected containment diagnostic and unchanged sentinel hash. Lifecycle probes retained their expected results. Seed staging, stale-result runner, and Fatal runner cleanup checks passed. Each run-local workspace was removed after evidence capture. The run root and empty `.builds/t11-verification` parent were removed on exit. Disposable junction fixtures were removed in `finally`. T11 is ready for re-review. Stop before T12.

### T11 re-review closure — copied startup guards and real seed-staging traversal

This run replaces the earlier incomplete path-regression evidence. The copied startup fixtures now skip only their own regression bootstrap. They still enter the regular harness startup validation; the traversal fixture continues through startup into configured-reference loading and fails at the production seed-staging resolver. This prevents recursive fixture creation while testing the same paths the primary harness uses.

Command:

```powershell
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
```

Actual result: exit **0**. Run root was `.builds/t11-verification/run-fc2070af5cb04c0e8963b52f4821a7f3`; the full T11 probe sequence completed with its existing outcomes, and every `run-local` probe reported `perProbeScratchCleaned: true`. The harness printed the path-guard evidence below before running the main probes:

| Copied startup probe | Exit | Diagnostic | Watcher / sentinel result |
| --- | ---: | --- | --- |
| Runner root junction | 1 | `Runner path contains a link or junction at 'E:\dev\pixel-automation-1\t11-path-regressions\fixture-d311feaf945c4affaad3cca76f643256\Runner-path\runner'.` | 0 create/change events; target entries unchanged. |
| Scratch-parent junction | 1 | `Scratch parent contains a link or junction at 'E:\dev\pixel-automation-1\t11-path-regressions\fixture-d311feaf945c4affaad3cca76f643256\Scratch-parent\.builds\t11-verification'.` | 0 create/change events; target entries unchanged. |
| `.builds` junction | 1 | `Scratch parent contains a link or junction at 'E:\dev\pixel-automation-1\t11-path-regressions\fixture-d311feaf945c4affaad3cca76f643256\startup-repo\.builds'.` | 0 create/change events; target stayed empty. |
| Configured `../../sample.dll` through startup staging | 1 | `Configured runner reference escapes its root: '../../sample.dll'.` | Outside sentinel `E:\dev\pixel-automation-1\t11-path-regressions\fixture-d311feaf945c4affaad3cca76f643256\traversal-repo\.builds\t11-verification\sample.dll` SHA-256 before and after: `F3C891E0A128525A5944D7731FD6119329F391FD36583A7C5E59573E5440DD41`; unchanged. The copied harness removed its invocation root before returning. |

The main harness also retained the plugin-only reference assertion: `References.ref` contains `Plugins/Pixel.Automation.Scripting.Components/Pixel.Automation.Scripting.Components.dll` and no root-level duplicate. Its final cleanup removed `.builds/t11-verification/run-fc2070af5cb04c0e8963b52f4821a7f3` and the empty scratch parent. Post-run checks found neither `.builds/t11-verification` nor `t11-path-regressions` present. The stale fixture `t11-path-regressions/fixture-45fcd4e4248e45fa9f86f35300bb3f82` was confirmed as a run-owned tree and removed; failed-run fixtures created during this verification were also removed.

PowerShell parser check: 0 errors. `git -c core.whitespace=cr-at-eol diff --check`: passed (Git printed only the existing LF-to-CRLF working-copy notices). Existing CLI and runner builds were reused. Changed for this closure: `src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1` and this handoff. **T11 is ready for re-review; T12 has not started.**

### T11 harness review closure — exact startup diagnostics and failure-safe cleanup

The three copied startup probes now require both a nonzero exit and the guard-specific message (`Runner path contains a link or junction` or `Scratch parent contains a link or junction`) plus the exact junction path. A failure from later startup work can no longer pass because it happens to mention the path. Each keeps its watcher and target contents check.

The path fixture records its root as invocation-owned before creating it and initializes optional paths before any work. A single `finally` cleanup unhooks watchers, removes junction entries themselves, and walks only ordinary directories under the verified owned root. File entries are deleted as files. Cleanup errors are collected and included with the original probe error, which remains the reported primary failure. Forced failure checks were run in disposable fixture copies. Disabling the runner guard now fails the probe because the missing settings-file error lacks the required guard message. Forced diagnostic mismatch and changed-target failures report the original mismatch and leave no fixture tree. Review scratch was removed.

Command and result:

```powershell
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
```

Full harness exit **0**, run root `run-25e84a5bde3445df97bbafec3982476c`. The runner-root, scratch-parent and `.builds` copied startup probes each exited 1 with the required exact guard message and junction path. Watchers recorded 0 create/change events and the watched targets remained unchanged or empty. The configured `../../sample.dll` startup staging probe exited 1 with `Configured runner reference escapes its root: '../../sample.dll'`; its outside sentinel hash was `F3C891E0A128525A5944D7731FD6119329F391FD36583A7C5E59573E5440DD41` both before and after. The plugin-only `References.ref` assertion and existing lifecycle, source hash, stale-result, and runner cleanup checks passed. All per-probe workspaces were cleaned. Post-run checks confirmed `.builds/t11-verification` and `t11-path-regressions` were absent.

PowerShell parsing and `git -c core.whitespace=cr-at-eol diff --check` passed. **T11 is ready for re-review. T12 has not started.**

### T11 exact-path and fixture cleanup rerun

The latest full harness run exited 0 with run root `run-44a6eb8041fc4134b82df5fe9cfe9d64`. The runner-root, scratch-parent, and `.builds` probes all returned exit 1, included the guard-specific rejection and junction path, and reported zero watcher events. The `../../sample.dll` probe returned the containment diagnostic and preserved sentinel SHA-256 `F3C891E0A128525A5944D7731FD6119329F391FD36583A7C5E59573E5440DD41`.

PowerShell output is captured with a wide `Out-String` setting. The assertion requires the rejection phrase and the escaped full junction path enclosed in quotes and followed by the diagnostic terminator, so an appended `\unrelated` path does not match. Fixture creation is within the cleanup scope. Cleanup removes only paths under the GUID-owned root, deletes reparse points as link entries without traversing them, and collects cleanup failures while retaining the original probe failure. The existing lifecycle probes all completed with expected results and per-probe cleanup passed.

Command:

```powershell
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
```

Post-run checks confirmed the per-run scratch root, `.builds/t11-verification`, and `t11-path-regressions` were absent. PowerShell parsing passed. `git -c core.whitespace=cr-at-eol diff --check` passed. Existing CLI and runner builds were reused. T11 remains ready for re-review. T12 has not started.

### T11 pending mutation checks completed

Disposable copies of the harness were used for the requested fault injections. Each probe returned exit 1 and removed its fixture scratch:

| Mutation | Result |
| --- | --- |
| Runner guard disabled | Failed with `startup did not return the expected junction rejection`; no fixture scratch remained. |
| Reported junction path suffixed with `\unrelated` | Failed the full quoted-path assertion; no fixture scratch remained. |
| Forced error immediately before first junction creation | Reported `Forced fixture setup failure`; partial fixture removed. |
| Diagnostic mismatch alone | Reported `Forced diagnostic mismatch`; fixture removed. |
| Changed target alone | Reported `Path regression cleanup failed` with the target path; fixture removed. |
| Diagnostic mismatch and changed target together | Preserved `Forced diagnostic mismatch` as primary and included the changed-target check as cleanup detail; fixture removed. |

The combined-case output retained the original mismatch text before the secondary `junction target changed after rejection` detail. All disposable mutation roots were removed. These checks used the existing builds and did not modify project or runner inputs.

The complete harness rerun exited 0 with run root `run-44a6eb8041fc4134b82df5fe9cfe9d64`. It passed the three junction startup probes with zero watcher events, the configured traversal probe with unchanged sentinel SHA-256 `F3C891E0A128525A5944D7731FD6119329F391FD36583A7C5E59573E5440DD41`, plugin reference check, lifecycle probes, source hashes, and cleanup assertions. PowerShell parsing passed and `git -c core.whitespace=cr-at-eol diff --check` passed. T11 is ready for re-review. T12 has not started.

### T11 review closure — exact child diagnostics and separated cleanup checks

The copied-harness startup probes capture the child exception message from a small wrapper and compare the complete diagnostic using case-sensitive equality, including the full quoted junction path. The probe result must also have a nonzero exit. Target snapshots now run after the cleanup `finally`; initial probe failure remains primary, while snapshot, target-change, and cleanup errors are reported in separate sections. The path fixture is marked owned before creation and cleanup removes only its GUID-specific root. A pre-existing empty `t11-path-regressions` parent is left intact.

Targeted disposable mutations used the existing CLI/runner builds and exited **1** as expected:

| Mutation | Result |
| --- | --- |
| Child output contained a wrong junction path plus a separate message containing the expected quoted path | Rejected by the exact diagnostic assertion; fixture removed; pre-existing empty parent preserved. |
| Forced diagnostic mismatch followed by a thrown target snapshot error | Reported `Forced diagnostic mismatch.` first, then the separate `Snapshot errors:` detail; fixture removed; pre-existing empty parent preserved. |
| Forced diagnostic mismatch plus changed target entries | Reported the mismatch first and a separate `Target-change errors:` detail; fixture removed; pre-existing empty parent preserved. |

Mutation command: `pwsh -NoProfile -File .builds/t11-mutations.ps1` (exit **0**; all three expected-failure probes returned exit **1**). The mutation driver and its disposable copies were removed after verification.

Full harness command:

```powershell
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
```

The full harness exited **0**, reusing the built CLI and runner. Run ID: `628522dc7d6a4427890e2e4b332600f1`. Runner-root, scratch-parent, and `.builds` startup probes each exited **1**, returned the exact guard message and quoted junction path, and recorded **0** watcher events with unchanged targets. The `../../sample.dll` staging probe exited **1** with the containment diagnostic; sentinel SHA-256 remained `F3C891E0A128525A5944D7731FD6119329F391FD36583A7C5E59573E5440DD41`. Plugin reference, lifecycle, source-hash, and existing runner-cleanup checks passed. Run-local report, native result, and log evidence was read under `.builds/t11-verification/run-628522dc7d6a4427890e2e4b332600f1/<probe>/` before each probe directory was removed. The invocation root and `.builds/t11-verification` scratch parent were absent after exit. The main harness created and removed its own `t11-path-regressions` parent because it was absent initially.

PowerShell parser check and `git -c core.whitespace=cr-at-eol diff --check` passed. Changed for this closure: `src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1` and this handoff. **T11 is ready for re-review. T12 has not started.**

### T11 final follow-up — `.builds` failure aggregation and scratch parent ownership

The `.builds` copied-startup probe now uses the same failure aggregation as the runner-root and scratch-parent probes. It captures the child's exception message, requires a nonzero exit and exact diagnostic, stops and reads the watcher, removes the link and fixture in `finally`, then snapshots the target. A primary mismatch is reported first, followed by distinct snapshot, target-change and cleanup details.

The harness records whether `.builds/t11-verification` existed before the run. It removes the per-run directory in `finally` and removes the parent only when this invocation created it. This preserves a pre-existing empty scratch parent.

Targeted command `pwsh -NoProfile -File .builds/t11-final-targeted.ps1` exited **0**. Both contained probes returned the expected exit **1**:

| Probe | Actual result |
| --- | --- |
| `.builds` diagnostic mismatch plus target entry change | Exit 1. `Forced .builds diagnostic mismatch.` remained first and `Target-change errors:` separately reported the changed junction target. The invocation fixture was removed. |
| Pre-existing empty scratch parent with traversal runner setting | Exit 1 with `Configured runner reference escapes its root: '../../sample.dll'`. The empty `.builds/t11-verification` parent survived, its invocation directory was absent, and the fixture was removed. |

The full harness command `pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1` exited **0** on the existing builds. Run ID `4a4b32f3130340e9aa9c3f0f606116d9`. The three junction startup checks returned exit 1 with exact quoted paths and zero watcher events. The configured traversal check returned exit 1 and preserved sentinel SHA-256 `F3C891E0A128525A5944D7731FD6119329F391FD36583A7C5E59573E5440DD41`. Lifecycle probes and source-tree hash checks passed. Per-probe evidence was read from `.builds/t11-verification/run-4a4b32f3130340e9aa9c3f0f606116d9/<probe>/` and removed after checking. The invocation run directory and scratch parent were absent on exit.

The targeted driver and final harness output were removed from `.builds` after recording results. PowerShell parsing and `git -c core.whitespace=cr-at-eol diff --check` passed. **T11 is ready for re-review. T12 has not started.**

## T12 · Initial provenance work (superseded by completion below)

The authoring contract now accepts optional `scenarioStepKey` and `scenarioCheckKeys` on workflow actions. The workflow compiler carries these values into `StepSpec`, and the exporter writes them alongside each native component ID and instruction IDs in the existing `provenance.json`. Older plans omit the optional fields and keep their prior JSON shape. `run-local` reads that artifact and emits `scenarioMappings`. It returns `matched` only when the failure evidence contains exactly one mapped component ID, `ambiguous` when evidence contains several mapped IDs, and `unresolved` when it contains none. Fixture, case, and lifecycle phase are attached only to a unique match.

Focused verification commands and results:

```powershell
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --filter FullyQualifiedName~WorkflowPlanCarriesScenarioStepAndCheckKeysIntoNativeProvenance -v:q
```

The CLI build passed with 0 warnings and 0 errors. After adding the compiler regression, the full authoring suite passed **80 tests, 0 failed, 0 skipped**. The focused compiler regression passed 1 test. The exporter regression checks that scenario keys survive native provenance serialization and that the persisted component ID matches the exporter report. No live desktop run was performed.

This was an interim status. The T12 completion record below supersedes it. T13 has not started.

## T12 · Scenario repair loop — completed for review

Scenario step and check keys now travel from `WorkflowPlan` through `StepSpec` into native provenance. Append and update operations persist provenance in the selected version so new test steps retain provenance after a staged plan is applied. `run-local` joins the root and version provenance records and matches component IDs only against structured failure details and error/failure log lines. If those details identify no unique component, it returns `unresolved` or `ambiguous` with no native component ID, fixture/case attribution, or inferred lifecycle phase.

`project-update-plan` returns an optional, reviewable `scenarioEdits` list. Each edit names a stable check key, the field (`expected` or `comparison`), current and proposed JSON values, and a reason. A plan that changes only an implementation leaves that list empty. These edits are declarations in the plan; the author must still review and approve the plan before apply.

### Built CLI loop

The integration regression generated a script-only native project under `.builds/t12-verification/<guid>` using the built CLI and the existing runner inventory. It appended **Edit Fixture / Check amount** with `scenarioStepKey=verify-amount`, `scenarioCheckKeys=[amount-is-one]`, and one row where `Amount=1`. The first implementation incorrectly asserted `Amount == 2`. Captured IDs: project `c2e0a69a-ce1e-908c-b296-e4c84991d22b`, version `1.0.0.0`, fixture `37849b5e-df55-dd85-7c01-4227b6067159`, case `0dfba905-8aca-2b29-d53b-a1b9d7f57495`.

The CLI path was `E:\dev\pixel-automation-1\src\Pixel.Automation.Authoring.Cli\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll`; runner path was `E:\dev\pixel-automation-1\.builds\Debug\Runner\net10.0-windows`. The integration test launches each command with `ProcessStartInfo.ArgumentList`, passing paths as individual arguments. The command sequence inside `T12RepairLoopTests.CliRunIdentifiesScenarioKeysAndScopedUpdateReplaysFromCleanWorkspace` was:

```powershell
$cli = 'E:\dev\pixel-automation-1\src\Pixel.Automation.Authoring.Cli\bin\Debug\net10.0-windows\Pixel.Automation.Authoring.Cli.dll'
$runner = 'E:\dev\pixel-automation-1\.builds\Debug\Runner\net10.0-windows'
dotnet $cli catalog --pixel-home $runner --applications "$runner\Applications" --out "$scratch\context"
dotnet $cli scaffold --spec "$scratch\scaffold.json" --context "$scratch\context" --out "$scratch\project-output"
dotnet $cli project-plan --project $project --version 1.0.0.0 --spec "$scratch\append.json" --context "$scratch\context" --out "$scratch\append-plan.json"
dotnet $cli project-apply --project $project --version 1.0.0.0 --spec "$scratch\append.json" --context "$scratch\context" --plan "$scratch\append-plan.json" --out "$scratch\append-applied.json"
dotnet $cli run-local --project $project --version 1.0.0.0 --fixture $fixtureId --case $caseId --runner $runner --workspace "$scratch\broken-run" --out "$scratch\broken-run\result.json"
dotnet $cli project-update-plan --project $project --version 1.0.0.0 --fixture $fixtureId --test $caseId --spec "$scratch\component-evidence.json" --context "$scratch\context" --out "$scratch\component-evidence-plan.json"
dotnet $cli project-update-apply --project $project --version 1.0.0.0 --fixture $fixtureId --test $caseId --spec "$scratch\component-evidence.json" --context "$scratch\context" --plan "$scratch\component-evidence-plan.json" --out "$scratch\component-evidence-applied.json"
dotnet $cli run-local --project $project --version 1.0.0.0 --fixture $fixtureId --case $caseId --runner $runner --workspace "$scratch\component-run" --out "$scratch\component-run\result.json"
dotnet $cli project-update-plan --project $project --version 1.0.0.0 --fixture $fixtureId --test $caseId --spec "$scratch\repair.json" --context "$scratch\context" --out "$scratch\repair-plan.json"
dotnet $cli project-update-apply --project $project --version 1.0.0.0 --fixture $fixtureId --test $caseId --spec "$scratch\repair.json" --context "$scratch\context" --plan "$scratch\repair-plan.json" --out "$scratch\repair-applied.json"
dotnet $cli run-local --project $project --version 1.0.0.0 --fixture $fixtureId --case $caseId --runner $runner --workspace "$scratch\repaired-run" --out "$scratch\repaired-run\result.json"
dotnet $cli project-update-plan --project $project --version 1.0.0.0 --fixture $fixtureId --test $caseId --spec "$scratch\scenario-edit.json" --context "$scratch\context" --out "$scratch\scenario-edit-plan.json"
dotnet $cli project-update-plan --project $project --version 1.0.0.0 --fixture $fixtureId --test $caseId --spec "$scratch\wrong-outcome.json" --context "$scratch\context" --out "$scratch\wrong-outcome-plan.json"
dotnet $cli project-update-apply --project $project --version 1.0.0.0 --fixture $fixtureId --test $caseId --spec "$scratch\wrong-outcome.json" --context "$scratch\context" --plan "$scratch\wrong-outcome-plan.json" --out "$scratch\wrong-outcome-applied.json"
dotnet $cli run-local --project $project --version 1.0.0.0 --fixture $fixtureId --case $caseId --runner $runner --workspace "$scratch\wrong-outcome-run" --out "$scratch\wrong-outcome-run\result.json"
```

The captured scratch path was `E:\dev\pixel-automation-1\.builds\t12-verification\820188784fa64672925d9b17aacecca4` (removed in the test `finally`). The first broken run exited **1** with `assertionFailure`, diagnostic `Exception: Assertion failed: T12 intended outcome failed`, and report `broken-run\result.json`. It returned `scenarioStepKey=verify-amount` and `scenarioCheckKeys=[amount-is-one]`. Failure evidence did not identify one unique native component, so status was `unresolved` and component, fixture, case and lifecycle attribution were null. Native session result was at `broken-run\runtime\local-results\pixel-runner-results.json`.

A second failure included the exact component ID from persisted provenance in its diagnostic. `component-run\result.json` exited **1** with `assertionFailure`; its mapping was `matched`, native component `3a4b0d1a-aad2-18dc-bc1d-d2289c4b4c7d`, fixture `37849b5e-df55-dd85-7c01-4227b6067159`, case `0dfba905-8aca-2b29-d53b-a1b9d7f57495`, phase `testExecution`, step `verify-amount`, and check `amount-is-one`.

The implementation-only update plan/apply changed the generated script to assert `Amount == 1`, without editing the scenario check. The plan was restricted to the selected case's native files, generated script files, references, and authoring case map. Replay in a fresh workspace exited **0** with `passed` and one passing row. A separate update deliberately asserted `Amount == 999`; `wrong-outcome-run\result.json` exited **1** with `assertionFailure` and diagnostic `Exception: Assertion failed: T12 deliberately wrong expected outcome`. `fixtureTeardownObserved` was true. All run workspaces and evidence were deleted with the GUID scratch directory in `finally`.

An additional plan-only probe supplied an explicit check edit from `expected: 1` to `expected: 2`. The returned plan carried `[{"scenarioCheckKey":"amount-is-one","field":"expected","currentValue":1,"proposedValue":2,"reason":"QA confirms that the required amount changed."}]` in `scenarioEdits`; the edit was not applied. Thus a change to QA's expected result is visible as a scenario edit rather than hidden in implementation repair.

### Notepad recovery assessment

No live desktop run or capture mutation was performed. The previous user-confirmed run already established two separate recovery facts: the launcher process ID can differ from the process owning the launched Notepad window, and the root UIA `Name` changes after editing the document. The first points to relaxing the stale `MatchProcessId` predicate; it does not justify rebinding the control. The second points to removing the volatile root `Name` predicate while retaining stable locator constraints. There is no captured evidence proving a unique replacement window owner, so a rebind is not proposed. If future evidence identifies multiple candidate owners, the agent should return them for review rather than choose one.

### Verification

```powershell
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --filter FullyQualifiedName~T12RepairLoopTests --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
git -c core.whitespace=cr-at-eol diff --check
```

CLI build (`dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q`): exit **0**, 0 warnings, 0 errors. Focused CLI loop (`dotnet test ... --filter FullyQualifiedName~T12RepairLoopTests --logger "console;verbosity=normal"`): exit **0**, 1 passed; output recorded IDs, reports, outcomes, diagnostics and unresolved mapping. Full authoring suite (`dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q`): exit **0**, **81 passed**, 0 failed, 0 skipped. The append regression now expects and verifies its versioned provenance update. `git -c core.whitespace=cr-at-eol diff --check` passed. Test scratch and the empty T12 scratch parent were removed. No desktop run was performed. T12-specific files changed: `AutomationSpec.cs`, `WorkflowPlan.cs`, `ProjectExporter.cs`, `ProjectAppendService.cs`, `LocalRunService.cs`, `AuthoringTests.cs`, `ProjectScaffoldTests.cs`, `T12RepairLoopTests.cs`, `agent-authoring-tasks.md`, and this handoff. **T12 is ready for review. T13 has not started.**

## T12 · Review follow-up — completed for re-review

This section supersedes the earlier T12 completion notes where they report failure mapping as text-derived, say that direct export provenance was outside the native version, or describe implementation-only changes without a scenario review flag. T13 remains unstarted.

### Runner evidence and mapping

The runner captures the active native component ID at the execution boundary and writes it into the same structured failure record as the original exception, case ID, and lifecycle phase. `run-local` maps only that structured component ID. It no longer searches exception text for GUIDs. A diagnostic containing another component GUID therefore cannot redirect the mapping. Missing component evidence produces no mapping. When the structured component ID matches more than one provenance entry, the report returns `unresolved` entries with null fixture, case, and phase attribution.

The built CLI regression ran an ordinary component failure with the copied runner configured at Serilog `Fatal`. It exited **1** with `testFailure`; the original `ordinary component failure; unrelated ...` message remained in diagnostics while the map matched only component `e5839209-ea25-2f6f-3cf8-bad191b666dd`, fixture `37849b5e-df55-dd85-7c01-4227b6067159`, case `0dfba905-8aca-2b29-d53b-a1b9d7f57495`, and phase `testExecution`. The unrelated diagnostic GUID was `94bca6b9-549b-121e-06e7-6a59455dea48`; it produced no mapping. The source runner settings hash was unchanged.

The ambiguity probe deliberately gave that native component ID two provenance entries. It exited **1** and returned both entries with status `unresolved`; neither entry claimed fixture, case, or lifecycle phase. A fixture-wide run also exercised the second case: the first case row passed, the second failed with `InvalidOperationException: second case component failure`, and the failure mapped to component `3b4aa30a-5615-eda5-1b76-40f7ea9b7f4c`, fixture `37849b5e-df55-dd85-7c01-4227b6067159`, case `faf5ecf5-abcf-0946-6b36-eec94ed36603`, phase `testExecution`. The report outcome was `testFailure`, exit **1**, with exactly one passed row and one failed row.

### Versioned provenance and approved scenario edits

Direct `export` now writes provenance in both the export report area and the native project version. Component identities and provenance keys are scoped to their native case. The CLI regression exported project `6499fd9d-21d0-0d96-b5c9-01184ab91ef1`, confirmed `1.0.0.0/provenance.json`, and ran its selected case with `run-local` (exit **0**, `passed`). It then updated the exported case with no provenance-bearing steps and confirmed all old mappings for case `92174579-6034-a701-8dcd-007dcbd824c8` were removed. The repair-loop project separately renamed step `assertion` to `assertion-v2`; the old key was removed and the new case-scoped key remained. Updates replace only that case's mappings and preserve sibling mappings.

Update plans return structured `scenarioEdits` entries for QA-owned `expected` or `comparison` changes. The explicit probe showed `amount-is-one`, `expected`, current `1`, proposed `2`, and the reason; it did not apply that edit. For check-associated inline scripts, whose semantics cannot be inferred from C# text, plans now set `scenarioReviewRequired: true` when no structured scenario edit is supplied. The flag and edit list are both bound to the approved plan. Removing the approved edit list before apply returned exit **2**, `PROJECT_PLAN_MISMATCH`, and left the selected native case file SHA-256 unchanged.

### Scoped repair loop and teardown

The proof now uses separate implementation and assertion steps. The initial broken implementation (`Amount + 1`) exited **1** with `assertionFailure`; the failure mapped to `verify-amount` / `amount-is-one`. The update changed only the implementation to `Amount`. A new run workspace then exited **0**, `passed`, with one passing row. A later update changed the implementation to `Amount + 2` and kept the assertion source unchanged (`observed != 1`). That run exited **1** with `assertionFailure`; the actual `T12-teardown-marker.txt` existed in the run workspace, confirming fixture teardown completed.

### Commands and cleanup

```powershell
dotnet build src/Pixel.Automation.Test.Runner/Pixel.Automation.Test.Runner.csproj -f net10.0-windows --no-restore -v:q
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --filter FullyQualifiedName~T12RepairLoopTests --logger "console;verbosity=normal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
git -c core.whitespace=cr-at-eol diff --check
```

Runner build exited **0** with one existing `NU1510` warning and 0 errors. CLI build exited **0**, 0 warnings and 0 errors. The focused built-CLI integration passed **1/1**. Its final scratch root was `E:\dev\pixel-automation-1\.builds\t12-verification\b04dcd1a831045d6800ea5b92c72b555`; individual run evidence was under `direct-export-run`, `broken-run`, `ambiguous-evidence-run`, `component-run`, `repaired-run`, `fixture-second-case-run`, and `wrong-outcome-run`. The test's `finally` removed this root after capturing its JSON outcomes and hashes; `.builds/t12-verification` was absent after the full suite. The final full authoring suite exited **0** with **81 passed, 0 failed, 0 skipped**. `git -c core.whitespace=cr-at-eol diff --check` exited **0** (only line-ending notices). This follow-up changed `src/Pixel.Automation.Core/RunExecutionStatus.cs`, `src/Pixel.Automation.RunTime/TestRunner.cs`, `src/Pixel.Automation.Test.Runner/TestSessionManager.cs`, `src/Pixel.Automation.Authoring/LocalRunService.cs`, `src/Pixel.Automation.Authoring/ProjectExporter.cs`, `src/Pixel.Automation.Authoring/ProjectAppendService.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/T12RepairLoopTests.cs`, `examples/authoring/README.md`, and this handoff. No desktop run was performed. The existing Notepad assessment remains offline: launcher PID handoff and volatile root title are separate observations, and no rebind is proposed because no uniquely verified replacement window owner is in the available evidence. **T12 is ready for re-review. Stop before T13.**


## T12 · Final review corrections — completed for re-review

This entry supersedes the previous T12 follow-up where it reported an assertion-step rename, treated caller-declared edits as evidence of the actual assertion change, or omitted a component failure in setup. T13 remains unstarted.

### Component attribution and lifecycle phase

`RunExecutionStatus` now scopes nested component identity and refines a source failure with the phase and abort state from its enclosing lifecycle. It deduplicates only the same exception object, preserving independent failures even when their messages match. Both runtime entity traversals record a failure thrown while advancing a nested entity iterator against the currently open entity; this covers processors such as `WhileLoopEntity`, whose script can fail before it yields a child component. Context is restored after each nested operation.

The built CLI setup probe ran a successful actor followed by a failing `WhileLoopEntity` under Fatal logging. `run-local` exited **1**, outcome `setupFailure`, with `testSetup` phase. The report mapped scenario step `setup-component-failure` to component `bcc10e69-6cb2-7676-6735-e876d363787b`, fixture `305c7d37-52de-e7d9-f3d1-d0c9e401f893`, and case `9c694652-325e-696f-0edc-84c4ffaf9e46`. Native `pixel-runner-results.json` contained the same component and case IDs, the original `setup component boundary failure` message and stack, and phase `testSetup`. The existing ordinary component failure under Fatal logging still mapped to the actual failing component despite a different GUID in its diagnostic. The second-case probe preserved one passed row and one failed row and mapped the second case to its native component.

### Assertion changes and approval

`AutomationSpec` and `WorkflowPlan` now optionally carry structured scenario check definitions. Appends save each scenario case key and its native fixture/case IDs in the version case map. On update, the authoring library compares the saved check definitions with the requested definitions and derives `expected` and `comparison` edits from the actual differences. It compares the existing check-associated component type and script bytes with the proposed step. An unchanged assertion script does not require scenario review for an implementation-only repair; a changed or new opaque assertion, a removed check association, or a dropped structured check key does. A declared edit that does not match a structured change is rejected as `SCENARIO_EDIT_MISMATCH`. The derived edit list and review flag are recomputed and compared with the approved plan before writes.

The CLI regressions derived `amount-is-one` expected `1 → 2` and comparison `equals → notEquals`. Dropping the prior check key stayed review-required. A no-op declaration was rejected with exit **2**, `SCENARIO_EDIT_MISMATCH`. Tampering with either the approved edit list or review flag returned exit **2**, `PROJECT_PLAN_MISMATCH`; the selected native `.proc` hash stayed unchanged.

### Isolated repair evidence

The direct-export probe now fails at `verify-amount` / `amount-is-one` (exit **1**, `assertionFailure`) and confirms the versioned native provenance maps the failure before a later update removes the case’s stale mapping. Fatal component attribution and provenance rename probes run on that separate direct-export project, outside the repair proof.

The repair proof keeps step key `assertion`, native component `e5839209-ea25-2f6f-3cf8-bad191b666dd`, and assertion script SHA-256 `8915CD15A244792F4555D51F77C7453BDAB2BCA04523C34B28A30D2162CE2E7E` unchanged. The broken implementation exited **1** with `assertionFailure` and mapped to `verify-amount` / `amount-is-one`; the implementation-only plan changed `Amount + 1` to `Amount`; replay in a clean run workspace exited **0**, `passed`, with one passing row. The wrong-observed-value implementation exited **1**, `assertionFailure`, against the unchanged assertion. The actual `T12-teardown-marker.txt` existed and `fixtureTeardownObserved` was true.

### Verification and cleanup

Commands run from the repository root:

```powershell
dotnet build src/Pixel.Automation.Test.Runner/Pixel.Automation.Test.Runner.csproj -f net10.0-windows --no-restore -v:q
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --filter "FullyQualifiedName~RunExecutionStatusTests|FullyQualifiedName~T12RepairLoopTests" --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~T12RepairLoopTests|FullyQualifiedName~RunExecutionStatusTests" --logger "console;verbosity=normal"
git -c core.whitespace=cr-at-eol diff --check
```

The runner build exited **0** with one existing `NU1510` warning; the CLI build exited **0** with no warnings. The T12 CLI integration passed **1/1** after the final assertion changes. The full authoring suite passed **83/83**, with 0 failed and 0 skipped. `diff --check` exited **0**; Git printed only existing line-ending conversion notices.

The final focused CLI run used scratch root `E:\dev\pixel-automation-1\.builds\t12-verification\b2c20e24dc1f4d03820d215c9aa03414`. It captured reports under `direct-export-run\result.json`, `broken-run\result.json`, `component-run\result.json`, `ambiguous-evidence-run\result.json`, `repaired-run\result.json`, `fixture-second-case-run\result.json`, `wrong-outcome-run\result.json`, and `setup-component-run\result.json`; the setup native result was `setup-component-run\runtime\local-results\pixel-runner-results.json`. The test `finally` removed the invocation root after recording outcomes. The pre-existing `.builds\t12-verification` parent is empty. No desktop run was performed. The Notepad assessment remains offline; no rebind is proposed without a uniquely verified window owner. **T12 is ready for re-review. Stop before T13.**


## T12 · Re-review corrections — completed

This section supersedes the prior T12 final-review section for exception outcome handling, direct-export structured check baselines, lifecycle scope, and repair-proof identity checks. T13 remains unstarted.

### Exception outcome and attribution

Component failures are held as exception-keyed attribution candidates until a runner lifecycle catches the same exception; `TryCatchSequence` clears the candidate when its handler consumes it. This prevents a handled child failure from being persisted as a run failure or lingering in the process state. The built CLI regression exercised a throwing actor inside the sequence. `run-local` exited **0**, reported `passed`, returned one passing row, and the native session result contained **0** lifecycle failures. Existing probes remain in the same focused test: ordinary component failure under Fatal logging with an unrelated GUID in its message, nested setup failure, and fixture-wide execution where the second case fails after the first passes.

The native `lifecycleFailures` entries and `run-local` report now include additive `fixtureId` alongside case ID. The environment setup probe selected a fixture and case, then threw `InvalidOperationException: environment setup scope probe`; command exit was **1**. Both native `pixel-runner-results.json` and the report retained `phase=environmentSetup`, `fixtureId=null`, and `caseId=null`. A separate one-time fixture setup probe exited **1** with `setupFailure` and `InvalidOperationException: fixture setup scope probe`; both JSON artifacts retained `phase=fixtureSetup`, fixture `fdc479eb-ed1d-3164-ec2b-fcd0eccb6d4c`, and `caseId=null`. The nested test setup failure still carried fixture `305c7d37-52de-e7d9-f3d1-d0c9e401f893` and case `9c694652-325e-696f-0edc-84c4ffaf9e46` in both JSON artifacts, while its scenario mapping identified component `bcc10e69-6cb2-7676-6735-e876d363787b` at `testSetup`.

### Direct-export check baseline and approved replay

Direct export writes the version-scoped `.pixel-authoring-cases.json` baseline for each authored case. The CLI test confirms the `case-one` entry contains the `direct-check` definition. The first update of the exported case changed only structured check definitions: the plan derived `comparison: equals → notEquals` and `expected: 1 → 2`, and set `scenarioReviewRequired=true`. The apply succeeded. Reapplying the identical approved plan returned `Changes=[]` and preserved every native project file hash. Tampering separately with the approved edit list and review flag returned exit **2**, `PROJECT_PLAN_MISMATCH`; project hashes remained unchanged in both probes. The structured source check definitions also survive `AutomationSpecDefaults.WithDefaults`.

### Repair proof identity and teardown

At each stage, the test rereads the current native case provenance and `.proc`, resolves the assertion component and its referenced script, and compares the stable plan key, scenario step key, component ID, and script bytes with the initial broken run. Identity stayed `case-one/assertion`, `verify-amount`, component `e5839209-ea25-2f6f-3cf8-bad191b666dd`, and script SHA-256 `8915CD15A244792F4555D51F77C7453BDAB2BCA04523C34B28A30D2162CE2E7E` across the broken run, implementation-only repair, clean replay, wrong-outcome implementation update, and wrong-outcome run. The replay passed (exit **0**, one passing row). The wrong observed value still failed (exit **1**, `assertionFailure`), and the fixture teardown marker existed at `wrong-outcome-run\runtime\T12-teardown-marker.txt` (`fixtureTeardownObserved=true`).

### Commands, results, and cleanup

```powershell
dotnet build src/Pixel.Automation.Test.Runner/Pixel.Automation.Test.Runner.csproj -f net10.0-windows --no-restore -v:q
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~T12RepairLoopTests|FullyQualifiedName~RunExecutionStatusTests" --logger "console;verbosity=normal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-build --no-restore -v:q --logger "console;verbosity=minimal"
git -c core.whitespace=cr-at-eol diff --check
```

Runner build exited **0**, with one existing `NU1510` warning for `System.Runtime.Loader` and no errors. CLI build exited **0**, with 0 warnings and 0 errors. The final focused run exited **0** with **6/6 passed**; the final full authoring suite exited **0** with **83 passed, 0 failed, 0 skipped**. `diff --check` exited **0** (Git reported only existing LF-to-CRLF working-copy notices).

This follow-up changed `src/Pixel.Automation.Core/RunExecutionStatus.cs`, `src/Pixel.Automation.Core.Components/Sequences/TryCatchSequence.cs`, `src/Pixel.Automation.Authoring/AutomationSpecDefaults.cs`, `src/Pixel.Automation.Authoring/ProjectExporter.cs`, `src/Pixel.Automation.Authoring/ProjectAppendService.cs`, `src/Pixel.Automation.Authoring/LocalRunService.cs`, `src/Pixel.Automation.Test.Runner/ProjectManager.cs`, `src/Pixel.Automation.Test.Runner/TestSessionManager.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/RunExecutionStatusTests.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/T12RepairLoopTests.cs`, and this handoff.

The final focused run used `E:\dev\pixel-automation-1\.builds\t12-verification\c148ea1a8fe14f6a929a93f627af2fee`. Reports and native JSON were captured during the test under `direct-export-run`, `component-run`, `setup-component-run`, `handled-component-run`, `environment-scope-run`, `fixture-setup-scope-run`, `broken-run`, `repaired-run`, `fixture-second-case-run`, and `wrong-outcome-run`; native results are under each run's `runtime\local-results\pixel-runner-results.json`. The test's `finally` removed the invocation root after capturing evidence. The empty scratch parent was also removed; no T12 scratch remained on exit. No desktop run was performed. Notepad remains offline, and no rebind is proposed without a uniquely verified window owner. **T12 is ready for re-review. Stop before T13.**


## T12 · Re-review follow-up — replay receipt, fixture attribution, and first-update proof

This follow-up fixes three review findings. T13 remains unstarted.

### Approved plan replay

`ProjectAppendService` now checks the persisted applied request/revision receipt before deriving edits from the already-updated structured baseline. On an exact replay, the approved edit list and review flag are compared with the values stored in the receipt. Request hash, project target, and revision checks remain in force. The built CLI regression exports a fresh native project, then as its first update changes only the structured `expected` and `comparison` definitions while leaving the case steps and assertion script unchanged. The request explicitly declares the matching edits. Apply succeeded; applying the exact request and plan again succeeded with `Changes=[]` and all project file hashes unchanged. Tampering with the approved edit list or review flag returned exit **2**, `PROJECT_PLAN_MISMATCH`; all project hashes remained unchanged after each rejection.

### Malformed fixture attribution

`ProjectManager` now records an exception while loading the fixture `.proc` inside the active fixture scope, before the outer runner catch executes after scope disposal. The T11 malformed fixture probe now checks both native `pixel-runner-results.json` and `run-local` output for exactly one `Newtonsoft.Json.JsonReaderException`, the selected fixture ID, and a null case ID. The existing `runnerFailure`, original parse diagnostic, no skipped cases, and environment teardown checks remain. The full T11 harness passed with this assertion active.

### Verification commands and results

```powershell
dotnet build src/Pixel.Automation.Test.Runner/Pixel.Automation.Test.Runner.csproj -f net10.0-windows --no-restore -v:q
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --filter FullyQualifiedName~T12RepairLoopTests --logger "console;verbosity=normal"
pwsh -NoProfile -File src/Unit.Tests/Pixel.Automation.Authoring.T11Harness/verify-t11-cli.ps1
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --logger "console;verbosity=minimal"
git -c core.whitespace=cr-at-eol diff --check
```

Runner build exited **0** (existing `NU1510` and `CS8632` warnings; 0 errors). CLI build exited **0** with 0 warnings and errors. The focused T12 built-CLI regression passed **1/1** in **2m 8s**. The T11 harness exited **0**; run ID `3cf7f45ec3da4f598f76610c2608ec6f`. Its malformed fixture run remained exit **1**, `runnerFailure`, with one parse failure in each JSON artifact, actual fixture ID, and null case ID. The normal-logging variant retained environment setup and teardown completion. Junction watchers reported zero target writes, the traversal sentinel hash was unchanged, and all existing lifecycle probes passed. Each per-probe directory and the invocation root were removed.

The full authoring suite passed **83/83**, 0 failed and 0 skipped. The T12 regression scratch root `E:\dev\pixel-automation-1\.builds\t12-verification\ea3aff160f8a4a9dbcc846a607af07d0` was removed by test cleanup; `.builds\t12-verification` was also removed when empty. T11 run scratch `E:\dev\pixel-automation-1\.builds\t11-verification\run-3cf7f45ec3da4f598f76610c2608ec6f` and its per-probe workspaces were removed. No desktop run was performed; Notepad remains offline. **T12 is ready for re-review. Stop before T13.**

## T13 · Quickstart and local release workflow

This section records the T13 exercise and supersedes earlier notes that T13 had not started. The release exercise uses direct actions in fixture and test scopes; prefab authoring and invocation remain deferred with T09, T10 and R04. No new desktop capture was required: the saved Pixel Identity inventory was used, and the manual Designer step for a future missing capture is documented in `examples/authoring/README.md`.

### Delivered inputs and guidance

- `examples/authoring/README.md` is the Windows PowerShell quickstart. It stages on the repository drive, uses the built CLI, documents application/screen ensure, capture and inventory refresh, compile/validate/export/verify, runner packaging, `run-local`, a known-wrong-result check, incremental update, lifecycle scope, and cleanup/hash checks.
- `examples/authoring/agent-playbook.md` is the short agent sequence from scenario/profile through run, review and apply.
- Reusable inputs: `examples/authoring/scenarios/pixel-identity-registration.json`, `examples/authoring/profiles/pixel-identity-local-playwright.json`, `examples/authoring/scenarios/pixel-identity-capture-request.json`, and `examples/authoring/updates/pixel-identity-case-update.json`.
- `examples/authoring/pixel-identity-smoke-plan.json` uses direct Playwright and scripting actions in the test and a direct scripting action in fixture one-time teardown. Teardown writes `T13-fixture-teardown.txt` so cleanup is independently observable.
- `docs/agent-authoring-plan.md` and T13 in `docs/agent-authoring-tasks.md` now describe the direct-action release scope and explicitly defer prefab work.
- `src/Pixel.Automation.Authoring/LocalRunService.cs` copies `.playwright` into its isolated runner runtime. The CLI build and passing local run confirm the driver is available.

### Build and test

```powershell
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
```

CLI build exited **0**, 0 warnings and 0 errors. Full authoring suite exited **0**: **83 passed, 0 failed, 0 skipped**. The existing .NET 10 runner build at `.builds/Debug/Runner/net10.0-windows` was reused.

### Application, capture resume and native export

Writable data and reports were under `E:\dev\pixel-automation-1\.builds\t13-verification\run-20261110`, then removed after evidence collection. The selected .NET 10 runtime was staged at `worker`; its copied app metadata points to the local fixture. Commands used (paths shortened to `$base`):

```powershell
dotnet $cli application-ensure --pixel-home "$base/worker" --applications "$base/worker/Applications" --alias pixel-identity-local --plugin playwright --name 'Pixel Identity' --url 'http://127.0.0.1:45432/pauth' --browser Chrome --screens 'Register Screen' --native-application-id 6f039b87-ec93-44c6-bfdf-78c0e7a1b20b --out "$base/app-ensure.json"
dotnet $cli catalog --pixel-home "$base/worker" --applications "$base/worker/Applications" --out "$base/context"
dotnet $cli compile-plan --plan examples/authoring/pixel-identity-smoke-plan.json --out "$base/compiled-final.json"
dotnet $cli validate --spec "$base/compiled-final.json" --context "$base/context" --out "$base/validation-final"
dotnet $cli export --spec "$base/compiled-final.json" --context "$base/context" --out "$base/export-final"
dotnet $cli verify --project "$base/export-final/Automations/769d4948-81b7-f467-e092-926269188a9e" --out "$base/verify-final"
```

`application-ensure` exited **0**, reused app ID `6f039b87-ec93-44c6-bfdf-78c0e7a1b20b` (`created: false`), and returned five screen IDs. `catalog` exited **0** with 3 applications and 23 control versions. Compile, validate, export and verify each exited **0**; validate and verify reported `projectState: runnable`. Native project ID: `769d4948-81b7-f467-e092-926269188a9e`; fixture ID: `7f5263a0-87fe-5ba1-23ea-d002dacaca1f`; case ID: `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`.

Application and screen creation was also exercised in the disposable inventory with `dotnet $cli application-ensure --pixel-home "$base/worker" --applications "$base/worker/Applications" --alias t13-discovery --plugin playwright --name 'Pixel Identity T13 Discovery' --url 'http://127.0.0.1:45432/pauth' --browser Chrome --screens 'T13 Discovery' --out "$base/new-app-screen.json"`. It exited **0**, returned `created: true`, application ID `3583fadc-327c-416b-aa18-7d1345b2c81b`, and new screen `T13 Discovery` ID `1c2a83e0-d85c-4f5f-8587-4306930e8ee3`. This scratch-only app was not added to the smoke project.

For the capture handoff, the existing Register Link `.dat` was temporarily moved out of the copied inventory. The same checked-in request file was used both before and after restoration:

```powershell
dotnet $cli catalog --pixel-home "$base/worker" --applications "$base/worker/Applications" --out "$base/missing-context-final2"
dotnet $cli resolve-controls --request examples/authoring/scenarios/pixel-identity-capture-request.json --context "$base/missing-context-final2" --out "$base/missing-resolution-final2"
# restore the saved .dat file
dotnet $cli catalog --pixel-home "$base/worker" --applications "$base/worker/Applications" --out "$base/refreshed-context-final2"
dotnet $cli resolve-controls --request examples/authoring/scenarios/pixel-identity-capture-request.json --context "$base/refreshed-context-final2" --out "$base/refreshed-resolution-final2"
```

Missing catalog exited **0** with 22 control versions. Resolution exited **2** with `CONTROL_CAPTURE_REQUIRED`, blocked step `open-registration`, app ID `6f039b87-ec93-44c6-bfdf-78c0e7a1b20b`, screen `Login Screen`, and target “Click Register link to open the registration form.” After capture restoration, catalog exited **0** with 23 versions and resolution of the same request exited **0** as `matched`: control `036d00d9-74a2-4a9c-8a56-4ebc1c000a05@1.0`, screen ID `82f20275-29e8-4df4-a162-7e3453870ebe`. The restored capture SHA-256 was `E3FBA8FA6EDD97330216B858B7C792EB0142E62E17540532F797EE32A630E513`.

### Pass, deliberately wrong result and teardown

The fixture was served with `pwsh -NoProfile -File examples/authoring/pixel-identity-fixture/serve.ps1` and stopped after the runs. The pass command used the built CLI and selected runner:

```powershell
dotnet $cli run-local --project "$base/export-final/Automations/769d4948-81b7-f467-e092-926269188a9e" --version 1.0.0.0 --fixture 'Generated registration form' --case 'Email input and conditional file operation' --runner "$base/runner" --workspace "$base/final-pass" --out "$base/final-pass/result.json"
```

Exit **0**, outcome `passed`, two passing rows, all five lifecycle phases completed, `fixtureTeardownObserved: true`, and `sourceProjectPreserved: true`. The plan's disposable file is rooted in the runner's current directory (under the E: `run-local` runtime), not `%TEMP%`; no test scratch files remained. The teardown marker exists at `final-pass/runtime/T13-fixture-teardown.txt`.

For the negative run, only the two input row values in a copy of the workflow plan were changed to `wrong@example.invalid`; `check-email` remained `^(alpha|beta)@pixel[.]invalid$`. The modified plan compiled, validated as `runnable`, and exported with exit **0**, then was run in a separate workspace:

```powershell
dotnet $cli compile-plan --plan "$base/wrong-plan-final.json" --out "$base/wrong-spec-final.json"
dotnet $cli validate --spec "$base/wrong-spec-final.json" --context "$base/context" --out "$base/wrong-validation-final"
dotnet $cli export --spec "$base/wrong-spec-final.json" --context "$base/context" --out "$base/wrong-export-final"
dotnet $cli run-local --project "$base/wrong-export-final/Automations/769d4948-81b7-f467-e092-926269188a9e" --version 1.0.0.0 --fixture 'Generated registration form' --case 'Email input and conditional file operation' --runner "$base/runner" --workspace "$base/final-wrong" --out "$base/final-wrong/result.json"
```

`run-local` exited **1** with `assertionFailure`; both rows failed because actual `wrong@example.invalid` did not match the unchanged expected regex. The assertion script bytes were identical in both exports (SHA-256 `92DB74A273C468412D5D1F75EAFAE07E1D871B40B27DC7A4F839FDA974C66A91`; content-addressed filenames differ). The wrong-result report records `fixtureTeardownObserved: true`, phase `testExecution`, and `sourceProjectPreserved: true`; marker exists at `final-wrong/runtime/T13-fixture-teardown.txt`.

### Incremental update and preservation evidence

The checked-in update revises the selected case and step descriptions while retaining scenario key `email-roundtrip`, the model-bound `Email` input, assertion, and native case ID (blank `dataSource` reuses the current source). An early generated draft mistakenly carried `wrong@example.invalid` as a Fill literal from the negative-run input; `run-local` caught the assertion failure. I corrected the checked-in request to bind `Email` from the existing row, replanned and applied the exact corrected file, then reran the case successfully. That interim failed project existed only in scratch and was removed.

```powershell
dotnet $cli project-update-plan --project "$base/export-final/Automations/769d4948-81b7-f467-e092-926269188a9e" --version 1.0.0.0 --fixture 7f5263a0-87fe-5ba1-23ea-d002dacaca1f --test d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896 --spec examples/authoring/updates/pixel-identity-case-update.json --context "$base/context" --out "$base/update-correct-plan.json"
dotnet $cli project-update-apply --project "$base/export-final/Automations/769d4948-81b7-f467-e092-926269188a9e" --version 1.0.0.0 --fixture 7f5263a0-87fe-5ba1-23ea-d002dacaca1f --test d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896 --spec examples/authoring/updates/pixel-identity-case-update.json --context "$base/context" --plan "$base/update-correct-plan.json" --out "$base/update-correct-applied.json"
dotnet $cli verify --project "$base/export-final/Automations/769d4948-81b7-f467-e092-926269188a9e" --out "$base/final-verify-post-update"
dotnet $cli run-local --project "$base/export-final/Automations/769d4948-81b7-f467-e092-926269188a9e" --version 1.0.0.0 --fixture 7f5263a0-87fe-5ba1-23ea-d002dacaca1f --case d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896 --runner "$base/runner" --workspace "$base/final-after-update2" --out "$base/final-after-update2/result.json"
```

The first plan/apply exited **0** with 10 writes, limited to the selected case, generated script dependencies and authoring provenance; it did not alter references or sibling files. After correcting the Fill input binding, the final plan exited **0** with 2 changes (selected case `.proc` and authoring receipt), apply exited **0** with 2 writes, verify exited **0** (`runnable`), and `run-local` exited **0** with both rows passing and teardown observed. The native case ID remained `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`. Across the update, no files were removed. `References.ref` SHA-256 remained `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`; root `Automation.proc` hash remained `80355EBEA215B38ECA6B41751CEBDC206D4626A3B59CA178AB450FCA15DDFA4A`. Project `.atm`, model files and fixture metadata hashes were also unchanged. No sibling case or reference pin was rewritten.

Reports and native runner JSON were inspected under `final-pass`, `final-wrong` and `final-after-update2`. All three run reports show the expected rows and teardown results. The invocation root `E:\dev\pixel-automation-1\.builds\t13-verification\run-20261110` was removed after evidence collection; `Test-Path` confirmed it was absent. No manual desktop run was performed and no Notepad changes were made. **T13 is ready for R05 review.**

## T13 · R05 follow-up — executable local quickstart

This section supersedes the preceding T13 exercise notes for quickstart reproducibility, capture inventory selection, scenario provenance, lifecycle scope, and incremental update evidence. Prefabs remain deferred with T09, T10, and R04.

### Changes

- Added `examples/authoring/quickstart.ps1` as the executable Windows PowerShell flow and rewrote `examples/authoring/README.md` around that command. `examples/authoring/agent-playbook.md` now describes the actual staged-inventory flow.
- Changed `run-local` to accept optional `--applications DIR`. It uses the normal selected runner executable and settings but takes captured apps from the selected inventory, copying only project-referenced native app folders into the run workspace. This kept both the Designer and runner source inventories unchanged.
- The script stages on E: only the selected saved app/captures, `appsettings.json`, its declared reference files at their configured relative paths, and the IO, scripting, Playwright provider and Playwright assemblies required for catalog/export. It does not clone the full Designer or runner runtime.
- Aligned scenario/profile/workflow/update keys: scenario and profile key `email-roundtrip`, steps `open-registration` and `enter-email`, check `email-domain`; the workflow and update preserve these mappings through export/apply. The check is “email input contains `@pixel.invalid`”; the negative run changes only the row values, leaving the assertion unchanged.
- Aligned `http://127.0.0.1:45432/pauth` in the staged `.app`, `application-ensure`, generated profile, fixture server, and workflow/update navigation. The script writes the screen IDs returned by `application-ensure` into its profile copy. The profile's `perDataRow` lifecycle matches fixture `Setup`/`TearDown`; the plan launches in setup and closes plus writes its teardown marker in teardown.

### Build, suite, and published command

```powershell
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
pwsh -NoProfile -File examples/authoring/quickstart.ps1
```

The CLI build exited **0** with 0 warnings and 0 errors. The authoring suite passed **83/83**, with 0 failures and 0 skipped. The quickstart command exited **0**; it asserts every CLI process exit code, including expected nonzero results, then removes its unique scratch directory in `finally`.

### Ordered local workflow results

The completed invocation used `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-bda96699b4c7454e9c83336f941515c1`; the directory was removed after its JSON reports and hashes were inspected. CLI was `src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll`; runner was `.builds/Debug/Runner/net10.0-windows`.

1. `application-ensure` reused Pixel Identity app ID `6f039b87-ec93-44c6-bfdf-78c0e7a1b20b` (exit **0**). It returned Login Screen ID `82f20275-29e8-4df4-a162-7e3453870ebe` and Register Screen ID `a12209db-35ed-48d7-8f13-3ba4c35f9502`. A separate `application-ensure` created app `e98d9c81-b905-425a-9d6a-ad616b837693` and screen T13 Home `f0943acf-e5e5-40ea-a6d3-66bbbb63ad86` (exit **0**); the new app profile copy uses this returned screen ID.
2. The script temporarily removed Register Link `.dat` from the staged inventory. `catalog` exited **0**; `resolve-controls` on the checked-in request exited **2** with `CONTROL_CAPTURE_REQUIRED`, application `6f039b87-ec93-44c6-bfdf-78c0e7a1b20b`, screen `Login Screen`, blocked step `open-registration`. It restored that same saved capture, recataloged (exit **0**), and retried the identical request file (exit **0**, status `resolved`, Register Link `036d00d9-74a2-4a9c-8a56-4ebc1c000a05@1.0`). No manual capture was needed.
3. `compile-plan`, `validate`, `export`, and `verify` each exited **0**; validate and verify reported `runnable`. The generated project was `769d4948-81b7-f467-e092-926269188a9e`, fixture `7f5263a0-87fe-5ba1-23ea-d002dacaca1f`, and selected case `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`.
4. `run-local` passed (exit **0**, outcome `passed`, two passed rows). The deliberate wrong-value run exited **1** with `assertionFailure` and two failed rows. Both failure mappings in `scenarioMappings` retained scenario step `enter-email` and scenario check `email-domain`. The unchanged assertion expected `^(alpha|beta)@pixel[.]invalid$`; the observed `wrong@example.invalid` failed it. The run report's `fixtureTeardownObserved` was true and `run-wrong/runtime/T13-fixture-teardown.txt` existed.
5. A second fresh export included sibling case `sibling-health`, native case ID `77452f4c-5e11-40b7-67ef-6cca0fec7b2e`. The checked-in update plan and apply each exited **0**. The selected case remained `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`; the update receipt retained case key `email-roundtrip` and check key `email-domain`, and native provenance retained step `enter-email` and check `email-domain`. The updated `run-local` exited **0** with two passing rows. `References.ref` remained SHA-256 `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The sibling case `.proc` remained `472B560579F82BE833CD9AAC87E20BB31F79B35E44E4FA712972050E51CCD1C4` before and after. The plan reported `scenarioReviewRequired: true` because the assertion implementation is a script-based native argument; its semantic review flag was preserved through apply.

The source .NET 10 Designer app tree SHA-256 was `7CA8CBF44DF27BFE303A0D0D7343723DC7640564FA45EFC027210CB20592734C` before and after. The built runner's initially empty `Applications` inventory hash was `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855` before and after. Both source inventories were unchanged. The selected case/sibling IDs, report outcomes, scenario mapping, screen IDs, hashes, and scratch-cleanup result were captured from the invocation before removal. **T13 is ready for R05 re-review.**

## T13 · R05 follow-up — corrected scenario proof

This entry supersedes the prior T13 run narrative where the negative proof used a separately compiled project and only two input rows. The final quickstart uses one exported project and unchanged valid inputs/assertion for positive and negative runs. Prefab work remains deferred.

### Updated files and checks

- `examples/authoring/quickstart.ps1` now requires the compatible .NET 10 saved inventory with a clear prerequisite diagnostic, validates scenario/plan/update check semantics, confirms the refreshed capture ID/version/screen against the profile and workflow binding, injects the negative observation through a fixture mode file, and snapshots all native project files around update planning/apply.
- `examples/authoring/pixel-identity-fixture/serve.ps1` serves the same loopback URL and can return a deliberately wrong observed value without changing the test project.
- `examples/authoring/pixel-identity-smoke-plan.json` now includes alpha, beta, and gamma valid addresses. Its native assertion regex `@pixel[.]invalid` implements the scenario's `contains "@pixel.invalid"` check.
- `examples/authoring/README.md` and `examples/authoring/agent-playbook.md` describe the fixture-side negative injection and per-row teardown proof.

The scenario, plan, and update all preserve case key `email-roundtrip`, step keys `open-registration` and `enter-email`, and check key `email-domain` with comparison `contains` and expected value `@pixel.invalid`. The pass and negative runs use the same compiled native project, same three valid rows, same assertion bytes, and same URL `http://127.0.0.1:45432/pauth`. Only the loopback fixture's observed input value changes between runs.

### Executed published command

```powershell
pwsh -NoProfile -File examples/authoring/quickstart.ps1
```

The command exited **0** using the existing .NET 10 CLI `src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll` and runner `.builds/Debug/Runner/net10.0-windows`. No rebuild was needed. The invocation scratch path was `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-10065dfba6bf43ecaad75064cbe29602`; the script removed it in `finally`. A final `Test-Path` check returned `False`, and no `quickstart-*` invocation directories remained. Earlier diagnostic runs from this same work were also removed.

The ordered CLI results asserted by the quickstart were:

| Operation | Exit | Actual result |
| --- | ---: | --- |
| `application-ensure` existing Pixel Identity | 0 | Reused app `6f039b87-ec93-44c6-bfdf-78c0e7a1b20b`; Login Screen `82f20275-29e8-4df4-a162-7e3453870ebe` and Register Screen `30b72856-8205-4d84-86ee-3643c4960fa9` were returned. |
| `application-ensure` new app/screen | 0 | Created app `b95477f9-d46c-4103-895e-c41cd16ab411`, screen `T13 Home` ID `45c3123c-a174-40fe-9c39-2b42fbce2b98`. |
| `catalog` without Register Link capture | 0 | Catalog completed with the capture absent. |
| `resolve-controls` same capture request, missing capture | 2 | `CONTROL_CAPTURE_REQUIRED` for `open-registration`. |
| Restore saved `.dat`, refresh `catalog` | 0 | Capture restored in the staged inventory. |
| `resolve-controls` identical request after refresh | 0 | Resolved capture `036d00d9-74a2-4a9c-8a56-4ebc1c000a05`, version `1.0`, screen ID `82f20275-29e8-4df4-a162-7e3453870ebe`. The script checked app/control/version/screen against the workflow selector and profile screen. |
| `compile-plan`, `validate`, `export`, `verify` | 0 each | Exported project `769d4948-81b7-f467-e092-926269188a9e`; validate and verify succeeded. |
| Positive `run-local` | 0 | `passed`, three rows all passed. Three per-row teardown records were present. |
| Negative `run-local` | 1 | `assertionFailure`, all three rows failed against the unchanged `@pixel[.]invalid` assertion. Each row mapped to `enter-email` / `email-domain`. Three teardown records were present, proving cleanup after every failed row. |
| `project-update-plan` and `project-update-apply` | 0 each | Update applied. The selected case ID remained `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`. |
| Post-update `run-local` | 0 | `passed`, all three rows passed. |

The selected fixture ID was `7f5263a0-87fe-5ba1-23ea-d002dacaca1f`. `References.ref` stayed at SHA-256 `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The sibling case ID `77452f4c-5e11-40b7-67ef-6cca0fec7b2e` retained its full three-file subtree with identical before/after hashes:

| Sibling file | SHA-256 before and after |
| --- | --- |
| `77452f4c-5e11-40b7-67ef-6cca0fec7b2e.csx` | `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855` |
| `77452f4c-5e11-40b7-67ef-6cca0fec7b2e.proc` | `716E1BDAB44E8164A6EE353898B8D2CDA06C3730A99BF0833A6F914AEDD81608` |
| `77452f4c-5e11-40b7-67ef-6cca0fec7b2e.test` | `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D` |

The full-project snapshot comparison found exactly 10 changed files, all included in the reviewed update plan: `.pixel-authoring-cases.json`, `provenance.json`, five generated script dependencies, and the selected case's `.proc`, `.test`, and initialization `.csx`. There were no unplanned changes. The selected native case ID remained stable. The source .NET 10 Designer inventory hash remained `7CA8CBF44DF27BFE303A0D0D7343723DC7640564FA45EFC027210CB20592734C`; the runner's empty `Applications` inventory remained `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`. Both source inventories were unchanged.

The final hygiene checks ran `git -c core.whitespace=cr-at-eol diff --check` and PowerShell's parser over `quickstart.ps1`; both passed. No manual desktop run or new capture was needed. **T13 is ready for R05 re-review.**

### Final inventory-scope confirmation

After the quickstart had passed, its source-inventory guard was strengthened from hashing only the selected app folder to hashing the complete .NET 10 Designer `Applications` directory. The published command was rerun:

```powershell
pwsh -NoProfile -File examples/authoring/quickstart.ps1
```

It completed successfully using the same existing CLI and runner builds. Final invocation scratch was `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-50803e25eb864683ac769f1175d88e3a`; the quickstart removed it, and the post-run existence check was false. The entire Designer Applications inventory hash was `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7` both before and after. The runner Applications inventory remained empty and unchanged at `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`. The script's reported pass/negative/update outcomes and hash assertions remained successful. This full-inventory hash is authoritative over earlier selected-app-only hash notes.

## T13 · R05 follow-up — strict row and update evidence

This entry supersedes earlier T13 R05 evidence for capture resolution strictness, per-row failure mapping/teardown, and independent update scope.

### Guards and mutation probes

- `quickstart.ps1` now requires exactly one `open-registration` item in both resolution files. The missing capture must identify `CONTROL_CAPTURE_REQUIRED`. After refresh it requires overall `resolved`, no clarification, exactly one matched candidate, and matching app/control/version/screen against the workflow and profile. A cloned result changed to `clarify` with clarification required is rejected by the same strict predicate used for the live result.
- Baseline and post-update reports must be `passed` with three passed rows. The negative result must be `assertionFailure` with three failed rows for the selected fixture and case. Every row must include the expected `@pixel[.]invalid` assertion and actual `wrong@example.invalid`. Three scenario mappings must identify `enter-email` / `email-domain` for that fixture and case. The negative report passed with three matching mappings and row evidence.
- Test initialization records the current row email for fixture teardown. Each teardown line contains that email. Baseline and negative runs each recorded alpha, beta, and gamma exactly once. A duplicate teardown record and a two-entry mapping set were injected into the same validation predicates and rejected.
- Before apply, `Assert-UpdateScope` independently allows only files under the selected case directory, generated `.csx` dependencies under the version Scripts directory, and `.pixel-authoring-cases.json` / `provenance.json`. A mutation adding `References.ref` to the plan was rejected before apply. After apply, the full-project snapshots were compared by path and add/update/delete operation. The actual set matched the reviewed plan exactly, so there were no deletes, extra writes, or planned writes missing from the result.

### Execution

Command:

```powershell
pwsh -NoProfile -File examples/authoring/quickstart.ps1
```

Exit **0**, using the existing .NET 10 CLI and runner builds. Invocation scratch `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-64c0b04081ff4acd943ed05a2e819b6f` was removed by the script. The post-run existence check was false. Both the full Designer Applications inventory and runner Applications inventory hashes matched before and after.

The capture request remained identical across the missing-capture and refreshed steps. The missing result returned `CONTROL_CAPTURE_REQUIRED` for `open-registration` with exit **2**. After restoring the saved capture and cataloging, resolution exited **0** as `resolved` and matched application `6f039b87-ec93-44c6-bfdf-78c0e7a1b20b`, control `036d00d9-74a2-4a9c-8a56-4ebc1c000a05`, version `1.0`, Login Screen ID `82f20275-29e8-4df4-a162-7e3453870ebe`.

`compile-plan`, `validate`, `export`, and `verify` each exited **0**. Baseline `run-local` exited **0** as `passed` with three passing rows and teardown records `alpha@pixel.invalid`, `beta@pixel.invalid`, and `gamma@pixel.invalid`, once each. Negative `run-local` exited **1** as `assertionFailure` with three failed rows. Each row retained the failed expected-versus-actual assertion evidence. All three mappings named `enter-email` and `email-domain`, and each failed row had its own teardown record. Both runs used the same exported project, rows, assertion, and URL. The loopback fixture supplied the wrong observed input only for the negative run.

The update plan and apply each exited **0**. The selected native case ID remained `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`. The post-update run exited **0** as `passed` with three passing rows. The snapshot found 10 changed paths: **6 adds, 4 updates, and 0 deletes**, matching the reviewed path/operation pairs exactly. These were the case receipt, provenance, five generated script dependencies, and selected case `.proc`, `.test`, and initialization `.csx`. `References.ref` SHA-256 was `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B` before and after. The full three-file sibling subtree was unchanged. Its `.csx`, `.proc`, and `.test` hashes were respectively `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`, `6A6A84B616ABF42598499665724EB32C4FE6B842B7F7E064E2B53C9FD7A44334`, and `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D`, identical before and after.

The full Designer Applications inventory hash was `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7` before and after. The runner Applications inventory remained empty with hash `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`. PowerShell parsing and `git -c core.whitespace=cr-at-eol diff --check` passed. No manual desktop run or new capture was needed. **T13 is ready for R05 re-review.**

## T13 · R05 follow-up — independent scope allowlist and path-operation evidence

This entry supersedes the previous T13 update-scope details. It tightens the pre-apply scope check and records a fresh published quickstart run with explicit reviewed and actual path/operation pairs.

### Scope policy and probes

`examples/authoring/quickstart.ps1` no longer allows every file below the selected case directory or every `.csx` under `Scripts`. Before apply it constructs an exact allowlist from:

- the selected case's native `.csx`, `.test`, and `.proc` paths, plus the deterministic initialization script path derived from the update's test initialization;
- generated script dependency paths independently derived from the update's step/script keys and contents, and from scripted argument bodies matched to the corresponding script reference in the selected native case;
- only `1.0.0.0/.pixel-authoring-cases.json` and `1.0.0.0/provenance.json` as authoring metadata.

The same `Assert-UpdateScope` guard rejected all injected paths before apply: `1.0.0.0/Scripts/unrelated-probe.csx`, an `unrelated.probe` file under the selected case directory, and `1.0.0.0/References.ref`. The duplicate teardown probe preserved three lines while replacing gamma with a second alpha (`alpha`, `beta`, `alpha`); the identity check rejected it. The actual baseline and negative teardown traces each still contained alpha, beta, and gamma exactly once.

### Fresh published command and results

Command:

```powershell
pwsh -NoProfile -File examples/authoring/quickstart.ps1
```

Exit **0**. It reused the existing .NET 10 authoring CLI at `src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll` and runner at `.builds/Debug/Runner/net10.0-windows`; no build was run. Invocation scratch was `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-acc881f301fb46028f0d6d1656fafbf0`. The quickstart's `finally` removed it; `Test-Path` returned `False`, and `.builds/t13-verification` contained no invocation directories.

The same capture-resolution sequence passed: missing capture returned `CONTROL_CAPTURE_REQUIRED` for `open-registration` (exit **2**); restoring the saved capture and refreshing resolved the same request (exit **0**) to control `036d00d9-74a2-4a9c-8a56-4ebc1c000a05`, version `1.0`, Login Screen ID `82f20275-29e8-4df4-a162-7e3453870ebe` on app `6f039b87-ec93-44c6-bfdf-78c0e7a1b20b`.

The run also reused Pixel Identity app ID `6f039b87-ec93-44c6-bfdf-78c0e7a1b20b` and created the new app `d0dd7659-f589-4939-adb0-4736d66dc282` with screen ID `3528e417-20ed-4b21-887c-f0b9905b1538`; the generated profile used that returned screen ID.

`compile-plan`, `validate`, `export`, and `verify` exited **0**. The selected fixture/case IDs were `7f5263a0-87fe-5ba1-23ea-d002dacaca1f` / `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`. Baseline `run-local` exited **0**, outcome `passed`, with three passing rows. The negative run exited **1**, outcome `assertionFailure`, with three failed rows mapped to `enter-email` / `email-domain`; each row's own assertion evidence matched the selected fixture/case. The negative teardown marker existed and all three row-specific cleanup records were present. The update plan/apply exited **0**; the post-update run exited **0** as `passed` with three passing rows. The selected case ID remained unchanged.

### Reviewed versus actual changes

The pre-apply reviewed list and the post-apply actual snapshot both contained **10 path/operation pairs**: **6 adds, 4 updates, and 0 deletes**. Exact pairs (reviewed = actual for every row):

| Path | Reviewed operation | Actual operation |
| --- | --- | --- |
| `1.0.0.0/.pixel-authoring-cases.json` | update | update |
| `1.0.0.0/provenance.json` | update | update |
| `1.0.0.0/Scripts/07a23246-d6ca-3a67-fe86-afd72cab061d.csx` | add | add |
| `1.0.0.0/Scripts/1f96dc4a-659e-584f-56db-bdf71825df97.csx` | add | add |
| `1.0.0.0/Scripts/7e932d65-86c1-9613-f1c7-1d772e6d35ac.csx` | add | add |
| `1.0.0.0/Scripts/80c4fc36-6416-4ee6-6ce5-704599677589.csx` | add | add |
| `1.0.0.0/Scripts/90b1199f-caf4-cddb-b857-640479032586.csx` | add | add |
| `1.0.0.0/TestCases/7f5263a0-87fe-5ba1-23ea-d002dacaca1f/d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896/d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896.proc` | update | update |
| `1.0.0.0/TestCases/7f5263a0-87fe-5ba1-23ea-d002dacaca1f/d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896/d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896.test` | update | update |
| `1.0.0.0/TestCases/7f5263a0-87fe-5ba1-23ea-d002dacaca1f/d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896/init-03ecea39-09af-021c-ffd6-6a1456d760ab.csx` | add | add |

No deleted files, extra writes, or planned-but-missing writes were found. `References.ref` was unchanged at SHA-256 `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The sibling case `77452f4c-5e11-40b7-67ef-6cca0fec7b2e` retained all three files and identical before/after hashes: `.csx` `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`, `.proc` `5BF1C939D10C7468039C8D1DDADB4F738BCB264843055CA10212EA6BEF48D730`, `.test` `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D`.

The full .NET 10 Designer `Applications` inventory hash remained `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7`; the runner's empty `Applications` inventory remained `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`. Both source inventories were unchanged. **T13 is ready for R05 re-review.**

### Verification after using the compiled baseline

`pwsh -NoProfile -File examples/authoring/quickstart.ps1` exited **0** with the existing builds. The compiled `AutomationSpec` was used as the source for baseline argument definitions. Fragment and type-only mutations were both rejected. At that point, the real-apply and hidden-file paths used separate change calculations; the hidden file was found as an `add`, and its list failed comparison with the reviewed plan. The follow-up below replaces both calculations with one shared function.

The run passed all three baseline rows and all three post-update rows. The deliberate negative run failed all three rows and produced the teardown marker. The actual and reviewed update lists matched at **10 paths: 6 adds, 4 updates, 0 deletes**. `References.ref` remained `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The sibling subtree had three files, with identical hashes before and after. The Designer Applications inventory remained `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7`; the runner Applications inventory remained `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`.

## T13 · R05 follow-up — exact argument check and hidden snapshots

The scripted-argument guard now looks up the same keyed action in the checked-in baseline scenario and compares mode, complete `templateBody`, binding, and imports before using the native script bytes. A fragment mutation (`return`) was rejected against the original ClickOptions definition. The native project snapshot now uses `Get-ChildItem -Force`; a hidden `.hidden-snapshot-probe` file was detected as an extra path and removed before project checks continued.

Fresh published command `pwsh -NoProfile -File examples/authoring/quickstart.ps1` exited **0** using the existing .NET 10 builds. Both focused probes reported true. Baseline and post-update runs passed three rows. The negative run failed three assertion rows and retained the teardown marker. The update had 10 exact path/operation pairs, **6 adds, 4 updates, 0 deletes**, equal between reviewed and actual snapshots. `References.ref` remained `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2CA7`. The sibling subtree stayed unchanged with `.csx` SHA-256 `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`, `.proc` `A7BB659E1F85D549E3EF56C1E6316E8C5E7541E729D53B75FED2FECED8AC7A1C`, and `.test` `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D`, each unchanged before and after. Designer Applications hash was `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7` before/after. Runner Applications hash was `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855` before/after. Scratch `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-c61ab9b25fa94986a65fc7ab51cefb52` was removed by `finally` and its existence check returned false. **T13 is ready for R05 re-review.**

## T13 · R05 follow-up — complete argument identity and shared change comparison

This entry supersedes the earlier argument-match and hidden-file calculation notes above.

### Argument-definition guards

`Get-UpdateScriptAllowlist` now resolves exactly one baseline fixture and case matching the update's selected keys, then exactly one matching step and argument for each scripted argument. It completes those lookups before reading native script bytes. Missing or ambiguous matches stop with a field-specific diagnostic. Baseline and update `ArgumentSpec` values are compared across all seven fields: `type`, `mode`, `value`, `binding`, `scope`, `templateBody`, and `imports`. Omitted fields use the model defaults (`mode=literal`, `scope=auto`, empty imports, null for the remaining fields); string/template values are compared ordinally so script text must match exactly.

The probes rejected the script fragment, type-only change, scope-only change, and ambiguous baseline step. The normal update's unique matching definition passed the guard and generated-script allowlist.

### Shared reviewed-versus-actual comparison

`Get-ReviewedProjectChanges` computes sorted path/operation pairs and compares them with the reviewed plan. The real apply calls it with the pre-plan snapshot and post-apply snapshot. The hidden-file probe calls the same function with the **same pre-plan snapshot and same reviewed plan**, using a post-apply snapshot with the hidden file. Its result contained the ten normal plan changes plus exactly one unexpected `add` for `1.0.0.0/.hidden-snapshot-probe`; the shared comparison rejected it. The hidden file was removed in `finally`.

### Fresh quickstart execution

Command:

```powershell
pwsh -NoProfile -File examples/authoring/quickstart.ps1
```

Actual exit code: **0**. Existing .NET 10 CLI and runner builds were reused. Invocation scratch was `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-f15b2c8d96754542bb9130a8c547e0bf`; the script's `finally` removed it. Post-run `Test-Path` returned `False`, and no invocation directories remained under `.builds/t13-verification`.

Actual probe fields were `ScriptFragmentProbeRejected=true`, `ScriptTypeProbeRejected=true`, `ScriptScopeProbeRejected=true`, `AmbiguousBaselineStepProbeRejected=true`, and `HiddenFileSnapshotProbeDetected=true`. The missing capture returned `CONTROL_CAPTURE_REQUIRED`; the same request resolved after restoring and refreshing the saved capture. The baseline and post-update runs passed all three rows. The deliberately wrong observed value failed all three rows with `assertionFailure`, retained the `enter-email` / `email-domain` mapping, and produced the per-row teardown marker.

The reviewed plan and real apply each contained **10 path/operation pairs: 6 adds, 4 updates, 0 deletes**. Their shared comparison matched exactly. The hidden-file comparison contained those same ten pairs plus exactly one hidden-file `add` and did not match the reviewed plan. The selected native case ID remained `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`. `References.ref` SHA-256 remained `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The sibling case's `.csx`, `.proc`, and `.test` hashes were unchanged at `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`, `7FBC914FF1F5580C363DFC6C8E9326A6A406E33E2E3545085E464E78EE3C5033`, and `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D`, respectively. The Designer Applications inventory was unchanged at `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7`; the runner Applications inventory remained unchanged and empty at `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`.

PowerShell parser validation passed. **T13 is ready for R05 re-review.**

## T13 · R05 follow-up — JSON presence and exact string probes

The guard selects the unique baseline fixture and case by deriving their IDs from the compiled baseline keys and the exporter's stable ID function. It then requires the update fixture and case keys to match those selected baseline nodes. This identity validation runs before reading the native case or script files.

Argument values retain property presence and typed JSON serialization. All seven fields are compared. `ConvertFrom-Json -DateKind String` keeps timestamp-shaped strings intact, and script strings use ordinal equality. The focused probes call `Get-UpdateScriptAllowlist` with a nonexistent native case path so a passing probe requires the expected field mismatch to occur before native file access. The omitted-versus-explicit-null `value`, null-versus-empty `templateBody`, timestamp formatting, and Unicode normalization mutations were rejected. Existing wrong fixture ID, wrong case ID, fragment, type, scope, ambiguous-step, and other typed value probes also passed.

Fresh published command `pwsh -NoProfile -File examples/authoring/quickstart.ps1` exited **0** using the existing .NET 10 builds. Scratch `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-98f731a2e2df46469818e33cf4eb78a4` was removed by `finally`; post-run `Test-Path` returned `False`.

The baseline and updated runs passed all three rows. The deliberate negative run failed all three rows with `assertionFailure`, mapped to `enter-email` / `email-domain`, and produced per-row teardown evidence. The reviewed and actual update sets matched at **10 path/operation pairs: 6 adds, 4 updates, 0 deletes**. The hidden-file snapshot contained those ten expected pairs and one unexpected hidden-file `add`, which the shared comparison rejected. `References.ref` remained SHA-256 `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The sibling case subtree remained unchanged with `.csx` hash `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`, `.proc` hash `3774106F36B6213689F618E8545138F0532224C223648294988BB99AB621098C`, and `.test` hash `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D`. Designer Applications hash remained `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7`, and the runner Applications inventory remained empty at `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`.

## T13 · R05 follow-up — selected IDs and typed argument values

The argument guard now receives the selected native fixture and case IDs. It derives the expected fixture and test IDs from the compiled baseline's namespace, name, and keys using the exporter's stable ID rule. It rejects any mismatch between those IDs and the unique update/baseline fixture and case keys before opening the native case or script files. Separate mutations of only the selected fixture ID and only the selected case ID were rejected.

Correction: this entry overstated the previous probe coverage. Its `ConvertFrom-Json` path converted JSON numbers to PowerShell numeric values, and it did not prove effective-default equivalence. Treat the coverage and typed-number claim in this entry as superseded by the verification below.

Fresh command `pwsh -NoProfile -File examples/authoring/quickstart.ps1` exited **0** using the existing .NET 10 builds. The invocation scratch was `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-950acff19ae74fb2befdf589b6922ea6`. `Test-Path` after exit returned `False`, and no `quickstart-*` invocation directories remained.

The baseline and updated runs passed all three rows. The negative run failed all three rows with `assertionFailure`, preserved the `enter-email` / `email-domain` mapping, and completed per-row teardown. Reviewed and actual changes matched at **10 path/operation pairs: 6 adds, 4 updates, 0 deletes**. The hidden-file run produced those ten changes plus one unexpected hidden-file `add`, and the shared comparison rejected it. `References.ref` remained SHA-256 `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The selected case ID remained `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`. The sibling subtree hashes remained unchanged: `.csx` `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`, `.proc` `2383DE2AE2E80FC714FE7C35A887F2153939FE4CF9F9D7CF7E6A2195CD340716`, and `.test` `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D`. Designer Applications hash remained `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7`; runner Applications remained empty and unchanged at `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`. **T13 is ready for re-review.**

## T13 · R05 follow-up — effective defaults and lossless JSON values

This entry supersedes the previous T13 argument-value coverage notes. The selected fixture/case stable-ID lookup and shared reviewed-versus-actual/hidden-file change comparison remain unchanged.

`quickstart.ps1` now reads the compiled baseline and update with a shared `System.Text.Json` reader. It keeps number tokens as cloned `JsonElement` values (so precision is not collapsed to `double`), preserves timestamp-shaped values as strings, and retains array shape. The comparison applies effective `ArgumentSpec` defaults: omitted `scope` equals explicit `auto`, omitted `imports` equals `[]`, and omitted `type`/`binding` equals explicit `null`. Omitted `value` remains distinct from explicit JSON null. Script text is compared with ordinal string semantics; JSON `null` template text remains distinct from `""`.

Fresh run command:

```powershell
pwsh -NoProfile -File examples/authoring/quickstart.ps1
```

The PowerShell parser check passed and the quickstart exited **0** using the existing .NET 10 builds. It reported `EquivalentArgumentDefaultsAccepted=true`; pre-native-read guard probes returned true for rejected omitted-value/explicit-null, omitted-value/empty-array, scalar `1`/singleton array `[1]`, null binding/`"<null>"`, null/empty template, timestamp-string, and high-precision number mutations. The tested precision pair was `0.1234567890123456789012345` versus `0.1234567890123456789012346`; both values retained their original JSON number tokens through the same reader used for the baseline and update. The timestamp pair `2026-11-12T00:00:00Z` versus `2026-11-12T00:00:00.000Z` remained two distinct strings through that reader. Existing wrong fixture ID, wrong case ID, fragment, type-only, scope-only, ambiguous-step, and Unicode script probes also rejected their mutations. The hidden-file probe remained detected by the shared comparison.

The baseline and post-update runs each passed all three rows. The negative run exited **1** with `assertionFailure`; all three rows failed the unchanged `enter-email` / `email-domain` check, with per-row teardown evidence. Reviewed and actual update sets matched at **10 path/operation pairs: 6 adds, 4 updates, 0 deletes**. `References.ref` stayed at SHA-256 `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The selected case ID remained `d61bd8cd-c1b6-e9b4-b64e-3f8de1b60896`; the sibling subtree's `.csx`, `.proc`, and `.test` hashes were unchanged at `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`, `28957DF5ACDF61351F4380AE6F5DC445F19809DF43C1AA184A2B985DAB6ACADA`, and `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D`, respectively. The Designer inventory hash was unchanged at `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7`; the runner inventory remained empty and unchanged at `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`.

Invocation scratch was `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-5aa612ab40db451592f88dbbf707f8bd`. Post-run `Test-Path` returned `False`, with **0** remaining `quickstart-*` directories under `.builds\t13-verification`. **T13 is ready for R05 re-review.**

## T13 · R05 follow-up — nested JSON and same-reader probes

This entry replaces the previous JSON precision probe implementation and records the final R05 verification. `Read-AuthoringJson` now keeps every `ArgumentSpec.value` as a cloned `JsonElement`, including nested arrays and objects. The comparer uses the element's original JSON text, preserving numeric precision, array shape, and case-sensitive object property names. The precision mutation tests put their raw JSON values in both documents before parsing. Both documents then use the production reader and pass through `Get-UpdateScriptAllowlist`. There is no probe-only value reparse.

The harness reported `HighPrecisionNumberPairRejected=true`, `HighPrecisionArrayPairRejected=true`, `NestedObjectNumberPairRejected=true`, and `CaseSensitiveObjectKeysRejected=true`, each before native file reads. The values were respectively `0.1234567890123456789012345` versus `0.1234567890123456789012346`, those same numbers nested in singleton arrays, `{"count":1}` versus `{"count":2}`, and `{"Code":1,"code":2}` versus `{"Code":9,"code":2}`. The simulated reader mutation replacing `JsonElement.Clone()` with `GetDouble()` reported `DoubleConversionMutationBreaksPrecisionProbe=true`. Existing effective-default acceptance, omitted-value/null, omitted-value/empty-array, scalar/array, binding/null, template null/empty, timestamp, Unicode, wrong-ID, fragment, type, scope, and ambiguous-step probes also passed. The shared hidden-file comparison still passed.

Command `pwsh -NoProfile -File examples/authoring/quickstart.ps1` exited **0** using the existing .NET 10 builds. The baseline and updated runs each passed all three rows. The negative run exited **1** with all three rows failing the unchanged `enter-email` / `email-domain` check. Per-row teardown completed for all three rows. Reviewed and actual update changes matched at **10 paths: 6 adds, 4 updates, 0 deletes**. `References.ref` remained SHA-256 `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The sibling subtree remained unchanged, with `.csx` hash `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`, `.proc` hash `1A3AE18DCE58E6670C766FBF74ED14F04C122D9B589525CA57E039C773E969DD`, and `.test` hash `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D`. Designer Applications inventory hash was unchanged at `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7`. Runner Applications remained empty and unchanged at `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`.

Invocation scratch `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-90867b74eae94290a2744527fa1f1031` was removed. Post-run `Test-Path` returned `False`, with **0** remaining `quickstart-*` directories. **T13 is ready for R05 re-review.**

## T13 · R05 follow-up — semantic JSON value comparison

`ArgumentSpec.value` now compares through `JsonElement.DeepEquals`. The guard accepts equivalent JSON values despite whitespace, property order, and escaped-string spelling while retaining numeric precision and case-sensitive object keys. The omitted-versus-explicit-null distinction remains enforced through property presence. Effective defaults and ordinal script text comparisons remain in place.

Two positive probes passed through `Read-AuthoringJson` and `Get-UpdateScriptAllowlist`. They compared `{"count":1,"label":"a"}` with `{ "label": "\u0061", "count": 1 }`, both as an object and nested in an array. Each probe reached the intentional missing native `.proc` read, confirming the argument guard accepted the equivalent values. Existing precision, nested array/object, case-sensitive-key, scalar/array, omitted/null, timestamp, Unicode, ID, type, scope, ambiguous-step, and default probes passed. The simulated `Double` conversion still made the precision probe fail as required.

Fresh command `pwsh -NoProfile -File examples/authoring/quickstart.ps1` exited **0** with the existing .NET 10 builds. PowerShell parsing and `git diff --check` passed. The baseline and post-update runs passed all three rows. The negative run exited **1** and all three rows failed the unchanged `enter-email` / `email-domain` check. Per-row teardown completed for all three rows. Reviewed and actual update changes matched at **10 paths: 6 adds, 4 updates, 0 deletes**. `References.ref` hash remained `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`. The sibling subtree hashes were unchanged: `.csx` `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`, `.proc` `BC220599A6E43BF03DDDF81AFC8946E210ECB5CF584232C9F5D2F974B910C49A`, and `.test` `EA553993E1774AD696B9486A6F1F812493D1E78563933F99F0FB2A1E6E99106D`. The Designer Applications inventory hash remained `80D81842C2ED6CE4FE67D9627F34A306B8F48EADBBAAD0B2BDACAA49650F2CA7`. The runner Applications inventory remained empty and unchanged at `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`.

Invocation scratch `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-547aa454577843b497d8835a77ed3f4f` was removed. Post-run `Test-Path` returned `False`, and **0** quickstart scratch directories remained. **T13 is ready for R05 re-review.**

## T13 · R05 follow-up — verify the precision mutation reaches native read

The temporary reader mutation now converts each JSON number token through `JsonSerializer.SerializeToElement<double>`, then exercises the same `Test-RawValueEquivalentReachesNativeRead` guard probe as the positive equivalent-value cases. The rounded pair becomes equivalent after conversion and is accepted by the argument guard, reaching the intentional missing `.proc` read. The original lossless-reader probe still rejects the unrounded pair before native file access. The reader function is restored in `finally`.

Fresh command `pwsh -NoProfile -File examples/authoring/quickstart.ps1` exited **0** using the existing .NET 10 builds. The output reported `DoubleConversionMutationBreaksPrecisionProbe=true`, `HighPrecisionNumberPairRejected=true`, `EquivalentJsonFormattingAccepted=true`, and `EquivalentJsonArrayFormattingAccepted=true`. Baseline and post-update runs each passed all three rows; the negative run exited **1** with all three rows failing the unchanged `enter-email` / `email-domain` check, and per-row teardown completed three times. Reviewed and actual changes matched at **10 paths: 6 adds, 4 updates, 0 deletes**. `References.ref` remained SHA-256 `33236653025DC0D46A33687BA91F57BB9AA6E60537C62B9A7451A9AC58350F2B`; the sibling subtree and both source inventories remained unchanged.

Invocation scratch `E:\dev\pixel-automation-1\.builds\t13-verification\quickstart-be240c4391984f4ead5a0da6d1fd1458` was removed by the quickstart. Post-run `Test-Path` returned **False**, and **0** `quickstart-*` directories remained under `.builds\t13-verification`.

## Pilot follow-up · Temporary authoring metadata

The authoring CLI built successfully with `dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q`. A built CLI regression exercised two failing cases with shared scenario keys and a separate fixture teardown failure. Each case mapped to its own ID and teardown mapped to the fixture. After deleting the temporary case binding and provenance files, the runner returned all three native failures as unresolved. An update planned and applied with explicit fixture and case IDs, flagged scenario review, and preserved sibling files and reference hashes.

New project metadata lives under the version’s `Temp` directory. Application aliases created by the CLI live under the system temporary directory in `PixelAutomation/Authoring`. Keep catalog output and reports in scratch. The Playwright quickstart stopped at its prerequisite check because the saved Pixel Identity application was missing from the Designer inventory. The CLI ownership and cleanup proof used a script-only project and the normal runner.

The focused CLI regression passed. Its scratch directory under `.builds/t12-verification` was removed. The rest of the authoring suite passed separately with **82 passed, 0 failed, 0 skipped**, including the application binding checks for a cleared alias cache.

## Temporary authoring metadata follow-up — multi-version migration, baseline evidence, and request compatibility

This entry supersedes the earlier migration summary above.

### Per-version migration and shared legacy metadata

Legacy `.pixel-authoring-cases.json` and `provenance.json` files remain readable from project root and version root until a version is successfully migrated. Migration is staged and published through the existing journaled transaction. For the selected version, legacy bindings and provenance are filtered against native case/component IDs and version metadata, copied into that version's `Temp`, and the version-root legacy files are deleted transactionally. Shared project-root files are retained because another unmigrated version may still use them. The version receives `.pixel-authoring-metadata-migrated`; after that marker exists, neither `run-local` nor a later update imports root metadata again, including when `Temp` has been cleared. Other versions without the marker continue to resolve their own root-backed provenance.

The built CLI regression creates a two-version project whose `1.0.0.0` and `2.0.0.0` failures are both mapped from project-root provenance before migration. Updating version 1 removes its obsolete scenario mapping and migrates its records; version 2's distinct root-backed mapping remains available. After clearing version 1 `Temp`, `run-local` still returns the original native assertion failure and has no matched scenario mapping for version 1, while version 2 still maps its own failure. A subsequent version 1 plan reports `scenarioBaselineUnavailable`. A later acknowledged apply does not reimport the old version 1 mapping or assertion baseline. The project-root metadata remains present, and the version-root legacy files are removed through the transaction. The transaction rollback regression continues to verify restoration of deleted version-root metadata after an interrupted publication.

### Missing assertion baselines

An empty `previousScenarioChecks: []` is not evidence. Apply without valid prior definitions or `acknowledgeMissingScenarioBaseline: true` returns `SCENARIO_BASELINE_ACK_REQUIRED` (exit **2**) and preserves the complete project hash map. Nonempty prior check definitions are validated before they count as evidence; malformed keys/comparisons produce `SCENARIO_BASELINE_INVALID` with the exact `previousScenarioChecks[i].field` path. A valid prior definition supplied with the proposed definition produced the expected `comparison` and `expected` scenario edits, marked `scenarioBaselineEvidenceSupplied: true`, and applied successfully. Tampering with that approval flag returned `PROJECT_PLAN_MISMATCH` (exit **2**) with unchanged project hashes. Explicit acknowledgment also planned and applied successfully; removing the acknowledgment from the approved plan was rejected without writes.

### Request and replay compatibility

Requests serialized without the newer baseline fields continue to omit `previousScenarioChecks` and the false acknowledgment flag, preserving the prior serialized request shape and request hash. The built CLI planned, applied, and replayed the same request; exact replay returned zero project changes. Existing stale-revision and altered-plan checks remain covered. Nondefault prior definitions and acknowledgments remain bound to the approved request and plan.

### Verification

Commands run in `E:\dev\pixel-automation-1`:

```powershell
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q --filter "FullyQualifiedName~T12RepairLoopTests"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
```

The CLI build succeeded with **0 warnings and 0 errors**. The focused T12 CLI regression passed (**1 passed, 0 failed**). The full authoring suite passed (**84 passed, 0 failed, 0 skipped**). The focused and full-suite runs used disposable invocation directories under `.builds/t12-verification`; the tests removed their owned directories in `finally`, and a post-run check found no invocation directories remaining. No manual desktop run was needed.

Changed files for this follow-up: `src/Pixel.Automation.Authoring/ProjectAppendService.cs`, `src/Pixel.Automation.Authoring/LocalRunService.cs`, `src/Pixel.Automation.Authoring/ScenarioContracts.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/T12RepairLoopTests.cs`, `examples/authoring/agent-playbook.md`, and this handoff.
## T12 follow-up — evidence support, metadata precedence, and legacy replay

Latest closure adds a persisted digest of each applied plan's path and operation pairs to the version receipt. Exact replay validates the submitted list against that digest and returns zero writes. The T12 regression tampers with one path while keeping the list nonempty and requires `PROJECT_PLAN_MISMATCH` with unchanged project hashes. The plan exposes `removedScenarioCheckKeys` and `addedScenarioCheckKeys`, and approval validation compares both lists. Valid previous checks with an omitted proposed list now require acknowledgment. Provenance runtime lookup, migration, and opaque assertion review share `ProvenanceMetadata.Read`, which filters by version and native component IDs before overlaying project root, version root, and Temp. A migrated version reads only Temp.

The focused T12 CLI regression passed (**1 passed, 0 failed**). The mapped case update regression passed (**1 passed, 0 failed**). The full authoring suite passed (**84 passed, 0 failed, 0 skipped**). An initial full-suite run caught replay digest validation rejecting a fresh plan request. Validation was restricted to apply requests, and the mapped case regression and full suite passed on rerun.

`ProjectAppendService` now requires acknowledgment when an update's nonempty prior checks cannot be compared with the proposed checks, including an empty proposed list or disjoint keys. The CLI regression covers both cases and verifies `SCENARIO_BASELINE_ACK_REQUIRED` with unchanged project hashes. The existing matching-key expected/comparison test remains passing.

Binding/provenance resolution now overlays shared project-root metadata, then version-root metadata, then `Temp` metadata. The migrated-version marker suppresses every legacy fallback, including opaque assertion review. Runtime provenance uses the same precedence. The two-version migration regression verifies both root-backed mappings before migration, no stale mapping for the migrated version after `Temp` is cleared, and continued mapping for the untouched version.

`NativeRevision` excludes both the current Temp receipt and the legacy version-root receipt path so a legacy receipt’s native revision can be checked using its original revision boundary. Cross-version replay is now verified with an approved plan and version-root receipt produced by the prior CLI build at commit `03bce73057f825c23306213e58fe882180d5158a`.

The prior CLI cataloged the existing .NET 10 runner, exported a script-only project, planned and applied an implementation update using explicit native fixture and case IDs, and wrote the receipt to `1.0.0.0/.pixel-authoring-cases.json`. Its commands all exited **0**: catalog discovered 0 applications and 0 controls; export created project `a4598150-e196-3ee4-a48e-3f0229164836`; update planning produced 4 changes; apply published those 4 changes. Fixture ID was `15761c40-e011-f450-bf36-1fa6b8b2f4ad`; case ID was `8235e62b-21bd-64d5-3612-583c197c9324`. The version-root receipt SHA-256 was `3F60FEE82245403562A57CEAA1E5406B4DCD497F64D72B375F75869C14E46798`.

The rebuilt CLI replayed that prior approved plan and exact request with exit **0**, reported **0 changes**, and left the complete project file path/hash map identical before and after (`projectHashMapIdentical=True`). The version-root receipt remained present. The proof used requests omitting all T12 scenario-review fields, matching the prior request serialization. `RequestDigest` now excludes default-empty `scenarioEdits`, null checks, and false acknowledgment fields while retaining explicitly supplied check lists (including an empty list) and nondefault review data. The replay path recognizes the matching persisted receipt before enforcing missing-baseline acknowledgment; this was necessary for legacy receipts that predate structured baseline fields. Stale revisions and altered approvals remain rejected by the focused tests.

The successful invocation scratch was `E:\dev\pixel-automation-1\.builds\t12-verification\legacy-cli-replay-5a44636e807344b3ad9fc6bed9949f84`; the harness removed it in `finally`. The detached prior-build worktree `.builds\t12-legacy-cli` was removed after recording its commit, commands, receipt hash, and replay result.

Commands in `E:\dev\pixel-automation-1`:

```powershell
dotnet build .builds/t12-legacy-cli/src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
pwsh -NoProfile -File .builds/t12-legacy-cli/replay-check.ps1
dotnet build src/Pixel.Automation.Authoring.Cli --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q --filter "FullyQualifiedName~T12RepairLoopTests"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
```

Prior CLI build succeeded with 0 warnings and errors. The cross-version harness exited **0** and reported prior catalog/export/plan/apply/replay exits of **0/0/0/0/0**, 4 prior changes, 0 replay changes, and an identical project hash map. Rebuilt CLI build succeeded with 0 warnings and errors. Focused T12 test passed (**1 passed, 0 failed, 0 skipped**). Full authoring suite passed (**84 passed, 0 failed, 0 skipped**). The harness removed its invocation scratch under `.builds/t12-verification` in `finally`; the detached prior-build worktree and its harness script were removed after evidence capture. No manual desktop run was needed.

## T12 final follow-up — migration, approval receipts, and no-op apply

This entry is the latest verification record for T12-A through T12-E and supersedes earlier T12 follow-up command and result summaries above.

### T12-A · Provenance migration

`MigrateLegacyMetadata` now reads the merged provenance view while the version is still unmigrated, writes the merged records into that version's `Temp`, and only then stages the migration marker. These writes remain in the existing project transaction. The regression uses a two-case, two-version project: v1 Temp overrides a conflicting legacy value for one case; a sibling omitted from Temp resolves from the valid v1 project-root record even though the conflicting version-root record is tagged for v2. Both failures map before migration. Updating the first v1 case migrates and retains the sibling record; clearing v1 Temp leaves v1's native diagnostic and an unresolved mapping tied to its native component ID, while untouched v2 still maps its own failure.

### T12-B · Reviewed check key changes

Added/removed check keys are calculated only when both prior and proposed check lists are supplied. For a missing stored baseline, the built CLI regression verifies that valid prior checks paired with omitted, empty, or disjoint proposed checks all require explicit acknowledgment. The empty proposal exposes `removedScenarioCheckKeys: ["prior-key"]`; the disjoint proposal exposes `removedScenarioCheckKeys: ["prior-key"]` and `addedScenarioCheckKeys: ["disjoint-key"]`. Each rejected apply exited **2** with `SCENARIO_BASELINE_ACK_REQUIRED` and left the full project hash map unchanged. A shared-key prior/proposed list still derives `expected` and `comparison` edits and applies after review.

Successful applies now persist the reviewed added/removed key lists in the version receipt. Exact replay validates against those receipt lists rather than the already-updated baseline. A built CLI probe applied a reviewed change from `removed-key` to `added-key`, replayed the original plan with **0 changes**, then altered each approved list separately. Both tampered plans exited **2** with `PROJECT_PLAN_MISMATCH` and identical project hashes.

### T12-C · Fresh empty plan

`CliUpdatesOneMappedCaseAndProtectsItsSibling` now applies the fresh empty plan generated after the successful update. It exited **0**, reported an empty `changes` list, and preserved every project file hash. The original nonempty approval remains bound to its applied path/operation digest; changing one operation while preserving the rest of that list exited **2** with `PROJECT_PLAN_MISMATCH` and unchanged hashes. A fresh no-op plan at the current revision is required to contain no writes. The test's stale revision rejection remains passing.

### T12-D · Real prior CLI receipt replay

Built the CLI from prior commit `03bce73057f825c23306213e58fe882180d5158a` in a detached worktree, then used it to catalog the existing .NET 10 runner, export a script-only project, plan and apply an implementation update. The five CLI operations (catalog, export, plan, apply, replay) all exited **0**. The prior plan contained **4** changes and wrote the real version-root receipt `1.0.0.0/.pixel-authoring-cases.json` (SHA-256 `2204AC4D448270605610F401778802AECE1525F6E342EE6447FC7E11BA78820B`). Native IDs discovered from the exported fixture were project `361e8205-92ff-4940-522a-d025d5ce470b`, fixture `4c3df3d4-5904-79b1-49e9-5d6a8326c04c`, and case `4a409824-6c79-0f30-5db0-1bbcf9082ac3`.

The rebuilt CLI replayed the exact prior request and approved plan with exit **0**, returned **0** changes, and preserved the complete project path/SHA-256 map (`ProjectHashMapIdentical=true`). The prior `CaseBinding` stored only fixture/test IDs, request hash, applied base revision, and native revision; its plan stored the target, request/revision, and change list. It cannot authenticate the newer scenario edit/review fields, missing-baseline acknowledgment/evidence, added/removed check-key lists, or the receipt's applied path/operation digest. The replay was valid because these newer fields were omitted/default and the legacy request hash remained compatible.

### T12-E · Verification and cleanup

Commands run from `E:\dev\pixel-automation-1` (PowerShell set `TEMP` and `TMP` to `E:\dev\pixel-automation-1\.builds\tmp` so test and compiler scratch stayed on E:):

```powershell
git worktree add --detach .builds/t12-legacy-cli 03bce73057f825c23306213e58fe882180d5158a
dotnet build .builds/t12-legacy-cli/src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj -v:q
pwsh -NoProfile -File .builds/t12-legacy-cli/replay-check.ps1
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --filter "FullyQualifiedName~T12RepairLoopTests|FullyQualifiedName~CliUpdatesOneMappedCaseAndProtectsItsSibling" --logger "console;verbosity=normal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
git worktree remove --force .builds/t12-legacy-cli
```

The prior CLI build exited **0** with 35 pre-existing compiler warnings and no errors. The cross-version replay harness exited **0**. The current CLI build exited **0** with **0 warnings and 0 errors**. Focused T12 regressions passed (**2 passed, 0 failed**). The full authoring suite passed (**84 passed, 0 failed, 0 skipped**, 4 m 27 s). The temporary prior-build worktree, replay scratch, and E: compiler temp were removed; post-cleanup checks confirmed all three paths absent. No manual desktop check was needed. **T12 is ready for re-review; T13 work was not part of this follow-up.**

Files changed for this T12 follow-up: `src/Pixel.Automation.Authoring/ProjectAppendService.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/T12RepairLoopTests.cs`, `src/Unit.Tests/Pixel.Automation.Authoring.Tests/ProjectUpdateTests.cs`, `examples/authoring/agent-playbook.md`, and `docs/t02-verification-handoff.md`. Other modified files in the checkout belong to earlier work and were left untouched here.

## T12 re-review follow-up — provenance precedence and additions

T12-F now distinguishes all three provenance layers for the first v1 case: its Temp record is `verify-amount`, its eligible version-root record is `version-root-first-case`, and the project-root value is `legacy-first-case`. `run-local` reports `verify-amount`, proving Temp takes precedence over the distinct version-root mapping. The sibling's valid v1 record is at project root (`verify-amount-v1-root`), while its conflicting version-root record is tagged for v2 and is filtered for v1. Migration, the post-migration sibling run, clearing v1 Temp, native failure diagnostics, unresolved migrated v1 mappings tied to each structured failure's component ID, and the untouched v2 mapping remain covered.

T12-G isolates the added-check trigger. The regression applies the exact existing-check/assertion request to a clean direct-export copy, then plans that request against the stored post-apply baseline with only the now-redundant prior-check evidence omitted. The no-addition plan has `scenarioReviewRequired: false`, no added or removed keys, and no scenario edits. It then changes only the proposed check list by adding `added-only`; the plan lists only that addition, has no removed keys or edits to the existing check, and sets `scenarioReviewRequired: true`. Clearing only that flag makes apply exit **2** with `PROJECT_PLAN_MISMATCH`; complete project file hashes remain identical.

The mutation check temporarily removed `addedChecks ||` from the production review condition, rebuilt the CLI, and reran the focused test. The test exited **1** at the addition-only assertion (`Adding a structured check requires QA review`), confirming the regression detects removal of the production condition. The original source text was restored exactly in a `finally` block, and the restored CLI build and focused test then passed.

Verification commands and actual results:

```powershell
$env:TEMP='E:\dev\pixel-automation-1\.builds\t12-verification\temp'
$env:TMP=$env:TEMP
dotnet build src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj --no-restore -v:q
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --filter "FullyQualifiedName~T12RepairLoopTests" --logger "console;verbosity=normal"
dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore -v:q
```

For the mutation check, the same CLI build and focused-test commands were run after temporarily replacing `opaqueAssertionChanged || droppedChecks || addedChecks || !baselineComparisonSupported` with `opaqueAssertionChanged || droppedChecks || !baselineComparisonSupported` in `ProjectAppendService.cs`; the focused test failed at the expected addition-only assertion. The replacement was restored in `finally` before the successful verification commands above.

The restored CLI build exited **0** with **0 warnings and 0 errors**. The focused T12-F/T12-G regression exited **0** (**1 passed, 0 failed**, 3 m 52 s). The full authoring suite exited **0** (**84 passed, 0 failed, 0 skipped**, 4 m 49 s). All test invocation scratch was under `.builds/t12-verification`; the regression removed its GUID directory. The E: `TEMP`/`TMP` directory and mutation log created for that verification were removed after recording the results; the pre-existing `.builds/t12-verification` parent was preserved.

### T12-J · Verify unresolved failure mappings after Temp cleanup

After clearing migrated v1 Temp, both selected-case runs still exit **1** and retain their original native assertion diagnostics. Each report now must also contain exactly one `unresolved` scenario mapping with that run's native fixture ID, case ID, and component ID from its structured lifecycle failure, and the mapping phase must match the failure phase. The v2 mapping assertion remains in place. The fixture comments and T12-A/T12-F handoff text now accurately place the sibling's valid v1 record at project root and its conflicting v2-tagged record at version root.

The focused command was `dotnet test src/Unit.Tests/Pixel.Automation.Authoring.Tests/Pixel.Automation.Authoring.Tests.csproj --no-restore --filter "FullyQualifiedName~T12RepairLoopTests" --logger "console;verbosity=normal"`, with `TEMP` and `TMP` set to `E:\dev\pixel-automation-1\.builds\t12-j-verification\temp`. It exited **0** (**1 passed, 0 failed**, 3 m 50 s). The regression removed its GUID scratch directory. The E: temporary compiler directory was removed after the test, and the pre-existing `.builds/t12-verification` parent was preserved.
