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

R03 passed. Prefab tasks T09, T10 and R04 are deferred. T11 is the next active task.

## Notepad UIA trial and recovery evidence

The user provided a Notepad scenario and three saved UIA captures from the .NET 8 Designer inventory. A disposable .NET 10 workspace copied those captures and used the authoring CLI to discover the app, scaffold **NotePad Demo** version `1.0.0.0`, and append **Edit Fixture → Verify Can Edit**. Setup launches Notepad and teardown closes it. The case sets the editor value from the script variable `noteText`, waits two seconds, invokes File, waits one second, and invokes Exit. The CLI verified the native project as runnable and the authoring suite passed 76 tests.

The user ran the case in Designer and confirmed it worked after two lookup corrections.

- **Process handoff after launch.** The PID returned by launch differed from the PID that owned the Notepad window. Lookup failed with process matching enabled, even when the root name was already empty. The user turned off `MatchProcessId` for this disposable app locator, and the saved `Automation.proc` records `false`.
- **Root name changes after typing.** The root window's UIA name changes when the editor content changes. Removing the exact root `NameProperty` constraint lets the File and Exit lookups continue to use the other captured identity fields.

The successful Designer log records the editor value, both waits, both invocations, case completion, and fixture teardown. The evidence is in `C:\Users\Nish26\AppData\Local\Temp\Pixel-Notepad-Demo-ef8b74ad8a784cb981edc2fd11b8bcd5\logs\Pixel-Automation-20261109.txt`. The earlier failure at lines 478–484 records a window lookup failure with an empty root name. Lines 515–539 record the successful run.

For T11, preserve the lifecycle phase, native step and control IDs, and original exception or diagnostic in the run report. For T12, distinguish a process handoff from selector drift. Prefer rebinding to a uniquely verified window owner when the launcher PID is stale. If the evidence supports relaxing a volatile title, propose a change to that root predicate while retaining the remaining identity constraints. If more than one window matches, return candidates for review. The demo's local process filter change does not change the runtime default.
