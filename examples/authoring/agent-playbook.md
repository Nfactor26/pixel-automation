# Agent playbook for local Pixel authoring

Use [the scenario](scenarios/pixel-identity-registration.json) as QA-owned intent and [the profile](profiles/pixel-identity-local-playwright.json) as the plugin and environment binding. Keep native controls, component choices, arguments, scripts, and lifecycle implementation in the generated [WorkflowPlan](pixel-identity-smoke-plan.json). Preserve the scenario/case key `email-roundtrip`, step keys `open-registration` and `enter-email`, and check key `email-domain` in generated artifacts and updates.

## Discover and bind

Run the full CLI exercise from the repository root with `pwsh -NoProfile -File examples/authoring/quickstart.ps1`. Build outputs are local and are not checked into the repository. The quickstart expects the .NET 10 authoring CLI and runner at the paths listed in the README, plus the saved Pixel Identity app and captures in the .NET 10 Designer inventory. It stages those captures, runtime settings, and required references under `.builds/t13-verification` on E: and leaves source inventories untouched.

For a new local app, call `application-ensure` with `--pixel-home`, its configured `--applications` inventory, logical `--alias`, plugin, name, URL, browser, screen names, and a JSON `--out`. Read the returned application ID and screen ID map. Bind a newly created screen with the ID returned by that command. Do not infer a screen ID from its display name or capture one before the screen exists.

If `resolve-controls` returns `CONTROL_CAPTURE_REQUIRED`, send QA the named app, screen, blocked step key, and target description. After capture, refresh with `catalog` and resubmit the **same request file**. Treat ambiguous matches as a QA choice; do not guess.

## Build, run, and update

Compile the plan with `compile-plan`, inspect the result with `validate`, write the native project with `export`, then check it with `verify`. Select the project version, fixture, and case explicitly in `run-local`. If captures are in a separate staged inventory, pass `--applications DIR`; the command still uses the selected runner's normal executable and copies only referenced apps into its isolated workspace.

Read both the CLI exit code and JSON outcome/rows. The negative quickstart run uses the same compiled project and three valid input rows as the pass run. The loopback fixture changes only the observed input value to `wrong@example.invalid`; the assertion remains `@pixel[.]invalid` for the declared `contains "@pixel.invalid"` check. Expect `assertionFailure`, three failed rows mapped to `enter-email` / `email-domain`, and three per-row teardown records.

For a scenario update, provide the full replacement case under its existing case key and include the same structured `scenarioChecks`. Use `project-update-plan`, review the changed native files and scenario edits, then apply that plan with `project-update-apply`. The quickstart updates one case in a fresh export that also has a sibling case; it checks that the native case ID stays stable and that the sibling `.proc` and `References.ref` hashes do not change.

## Lifecycle scope

Map profile `perDataRow` setup/teardown to Pixel fixture `Setup`/`TearDown`. Pixel fixture `OneTimeSetUp`/`OneTimeTearDown` run once for a fixture; environment setup/teardown wrap the selected run. Keep the scenario's lifecycle wording aligned with the profile and generated plan.

Prefabs remain deferred for this release exercise. Keep credentials out of scenario and profile documents.
