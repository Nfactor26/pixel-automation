# Agent playbook for local Pixel authoring

Use [the scenario](scenarios/pixel-identity-registration.json) as QA-owned intent and [the profile](profiles/pixel-identity-local-playwright.json) as the plugin and environment binding. Keep native controls, component choices, arguments, scripts, and lifecycle implementation in the generated [WorkflowPlan](pixel-identity-smoke-plan.json). Preserve the scenario/case key `email-roundtrip`, step keys `open-registration` and `enter-email`, and check key `email-domain` in generated artifacts and updates.

## Discover and bind

Run the full CLI exercise from the repository root with `pwsh -NoProfile -File examples/authoring/quickstart.ps1`. Build outputs are local and are not checked into the repository. The quickstart expects the .NET 10 authoring CLI and runner at the paths listed in the README, plus the saved Pixel Identity app and captures in the .NET 10 Designer inventory. It stages those captures, runtime settings, and required references under `.builds/t13-verification` on E: and leaves source inventories untouched.

For a new local app, call `application-ensure` with `--pixel-home`, its configured `--applications` inventory, logical `--alias`, plugin, name, URL, browser, screen names, and a JSON `--out`. Read the returned application ID and screen ID map. Bind a newly created screen with the ID returned by that command. Do not infer a screen ID from its display name or capture one before the screen exists.

If `resolve-controls` returns `CONTROL_CAPTURE_REQUIRED`, send QA the named app, screen, blocked step key, and target description. After capture, refresh with `catalog` and resubmit the **same request file**. Treat ambiguous matches as a QA choice; do not guess.

## Build, run, and update

For a project that should appear in Designer, read the Designer runtime's `automationDirectory` setting and resolve it relative to that runtime when it is a relative path. Give `scaffold --out` or `export --out` a separate staging directory outside the live automation inventory. These commands produce a package containing `Automations/<project-id>`. Verify the generated project, then, if the user requested installation in Designer, place the inner `<project-id>` directory directly under the configured automation directory. Check that the destination does not already exist and stop if it does. Use the installed native directory for subsequent commands and return that path to the user. For example, with the default setting, **Bing Demo** belongs at `<Designer runtime>/Automations/<project-id>`; the display name belongs in project metadata.

Compile the plan with `compile-plan`, inspect the result with `validate`, write the native project with `export`, then check it with `verify`. Select the project version, fixture, and case explicitly in `run-local`. If captures are in a separate staged inventory, pass `--applications DIR`; the command still uses the selected runner's normal executable and copies only referenced apps into its isolated workspace.

Read both the CLI exit code and JSON outcome/rows. The negative quickstart run uses the same compiled project and three valid input rows as the pass run. The loopback fixture changes only the observed input value to `wrong@example.invalid`; the assertion remains `@pixel[.]invalid` for the declared `contains "@pixel.invalid"` check. Expect `assertionFailure`, three failed rows mapped to `enter-email` / `email-domain`, and three per-row teardown records.

For a scenario update, provide the full replacement case under its existing case key and include the same structured `scenarioChecks`. Use `project-update-plan`, review the changed native files and scenario edits, then apply that plan with `project-update-apply`. The quickstart updates one case in a fresh export that also has a sibling case; it checks that the native case ID stays stable and that the sibling `.proc` and `References.ref` hashes do not change.

## Temporary authoring metadata

Keep catalog output, draft plans, and reports in scratch outside the Designer inventories. Pass the catalog directory explicitly to `verify --context` when checking runtime references. The CLI caches application aliases under the system temporary directory in `PixelAutomation/Authoring`. If the cache is cleared, use a unique application name or the native application ID. Custom aliases may need to be supplied again.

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
