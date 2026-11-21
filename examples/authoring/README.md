# Pixel Identity agent-authoring quickstart

This quickstart runs the local Pixel Identity workflow end to end on Windows. It uses the checked-in QA scenario, target profile, WorkflowPlan, and incremental update; saved controls; the built .NET 10 authoring CLI and runner; and the loopback fixture. It does not require a Designer run or a new desktop capture. Prefab creation and invocation remain deferred with T09, T10, and R04.

## Local prerequisites

Run from a Windows checkout with PowerShell 7 and the .NET 10 authoring CLI and runner already built. The CLI DLL is under `src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll`. The quickstart selects the Designer installation at `.builds/Debug/Designer/net10.0-windows`; its `PixelHome` is the parent of `pixel-design.exe`. It also requires the saved Pixel Identity `.app` and Register Link capture in that installation's `Applications/<app-id>`. The script reports the expected inventory if the capture is missing. Ensure E: has enough free space for a temporary runner workspace under `.builds/t13-verification`.

The authoring CLI loads these optional component plugins from the selected installation's `Plugins.json` and `Plugins` directory: `Pixel.Automation.Window.Management.Components`, `Pixel.Automation.Windows.Shell`, `Pixel.Automation.CloudFile`, and `Pixel.Automation.Assertions.Components`. Choose the intended `pixel-design.exe` installation before cataloging; when using the CLI directly, pass its PixelHome with `--pixel-home` or use a catalog context created from that installation. Refresh the shared catalog after changing the selected Designer installation, upgrading its plugins, or changing its application/capture inventory. Reuse the existing catalog for routine operations when those inputs have not changed. Projects that use plugin types in data models or scripts still need the corresponding saved project references; keep those references configured through the selected installation's settings for new projects or through Designer for existing projects.

## Run the complete flow

From the repository root, run:

```powershell
pwsh -NoProfile -File examples/authoring/quickstart.ps1
```

The script reuses the local `.builds/Debug/Designer/net10.0-windows` settings and the CLI/runner binaries at their documented build paths. These outputs must be built in the checkout and are not tracked source files. It stages only the saved Pixel Identity application, the .NET 10 settings references, and the Playwright, scripting, and IO assemblies needed by authoring in a new `.builds/t13-verification/quickstart-*` directory on E:. It does not write to the Designer capture inventory or built runner inventory. `run-local --applications` supplies that staged capture inventory while the normal runner executable and dependencies come from the selected runner build. This core-only quickstart does not need optional plugin actors; plugin workflows load their actors from the selected installation.

The script follows this order and checks each exit code. It requires the saved Pixel Identity app in the selected .NET 10 Designer inventory and stops with a prerequisite message if it is missing; it does not silently fall back to a different runtime's capture format.

1. Stage the app/capture inventory and required runtime references.
2. Run `application-ensure` for the saved app and a separate new app. Use the returned screen IDs in profile copies for both bindings in the scratch workspace.
3. Move the saved Register Link capture out of the staged inventory, run `catalog`, and submit the checked-in capture request. The expected response is exit 2 with `CONTROL_CAPTURE_REQUIRED`.
4. Restore the capture, run `catalog` again, and submit the **same request file**. The expected response is exit 0 with status `resolved`.
5. Compile, validate, export, and verify the checked-in workflow plan.
6. Start the loopback fixture, run the selected case with `run-local`, then set the fixture to return a wrong observed value and run the same compiled project, valid rows, and assertion in a separate workspace. The negative result must report `assertionFailure`, three failed rows, scenario step `enter-email`, check `email-domain`, and one teardown record per failed row.
7. Export a fresh project containing the selected case and a sibling case, plan and apply the checked-in update, compare the selected case ID, sibling `.proc` hash, and `References.ref` hash, then rerun the updated case.

The script stops its fixture server and removes only its unique invocation directory on exit. Pass `-KeepArtifacts` when debugging locally. The verification handoff records a run with evidence retained until it was inspected and then removed.

## Scenario, profile, and generated workflow

The reusable inputs are [the scenario](scenarios/pixel-identity-registration.json), [the Playwright profile](profiles/pixel-identity-local-playwright.json), [the capture request](scenarios/pixel-identity-capture-request.json), [the workflow plan](pixel-identity-smoke-plan.json), and [the incremental update](updates/pixel-identity-case-update.json).

For a step that needs the raw Playwright .NET API, see [Call Playwright directly from a script step](agent-playbook.md#call-playwright-directly-from-a-script-step).

| Scenario key | Generated artifact mapping |
| --- | --- |
| Scenario/case `email-roundtrip` | `WorkflowPlan.fixtures[registration].tests[email-roundtrip]`; the native case keeps the same authoring key and native case ID on update. |
| Step `open-registration` | The `open-registration` click action in the generated case. |
| Step `enter-email` | The `fill-email`, `read-email`, and `check-email` actions. |
| Check `email-domain` | `check-email` provenance and `scenarioChecks`; a failed assertion maps back to this key in `run-local.scenarioMappings`. |

The check means the entered value contains `@pixel.invalid`. The three fixture rows provide alpha, beta, and gamma addresses, so the proof covers an address beyond the original alpha/beta pair. The Playwright assertion uses `@pixel[.]invalid`, implementing the declared `contains` comparison. For the negative run the loopback fixture changes the input's observed value to `wrong@example.invalid` on input. It does not change the compiled project, data rows, assertion bytes, or URL. Each row's fixture teardown appends its own line to `T13-row-teardown.txt`, so the negative proof checks all three failed rows were cleaned up.

The logical scenario alias `pixel-identity` is distinct from the local workspace alias `pixel-identity-local` and native app ID. The profile's `baseUrl`, staged `.app` target, `application-ensure --url`, fixture listener, and workflow `GotoActorComponent` all use `http://127.0.0.1:45432/pauth`. The script copies returned app/screen IDs into a profile instance in scratch. Pixel assigns screen IDs when a screen is created; use the `application-ensure` result when binding a newly created screen, then capture controls against that screen.

The profile declares `perDataRow` setup and teardown. The WorkflowPlan puts browser launch in fixture `Setup` and browser close plus the independent marker in fixture `TearDown`, so those operations surround each row. Environment lifecycle remains available for operations that truly wrap the whole selected run; the smoke case does not claim that scope.

## Manual capture handoff

If the saved control is absent in another workspace, use the `CONTROL_CAPTURE_REQUIRED` payload's application, screen, target description, and blocked step to guide QA. Open **Pixel Identity → Login Screen** in Designer and capture the requested **Register Link**. Save the capture, rerun `catalog` against the selected PixelHome, and retry the exact same request. No new manual capture is part of this quickstart because it rehearses the same refresh using the saved capture.

## CLI usage note

`run-local` uses the selected runner runtime's normal executable and settings. If the runner's own `Applications` folder does not contain the saved controls, provide a separate staged inventory with `--applications DIR`; the service copies only the project-referenced native apps into its disposable runner workspace. The source inventory remains unchanged. Omit the option when the selected runner already contains the required application captures.

The short agent sequence is in [agent-playbook.md](agent-playbook.md). The T13 commands, results, IDs, and hash evidence are recorded in [the verification handoff](../../docs/t02-verification-handoff.md).
