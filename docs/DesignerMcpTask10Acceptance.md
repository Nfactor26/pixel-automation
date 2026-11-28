# Designer MCP automation-project Task 10 acceptance

## Offline full-flow regression

`AutomationProjectPhaseTwoEndToEndFixture.FullProjectFlowSurvivesFreshServicesAndKeepsUnrelatedEditorUntouched` exercises the SDK MCP endpoint against a disposable filesystem using the real offline `ProjectDataManager`, project creation, references, fixture, case, data-model, data-source, and publish services. The fixture seeds an unrelated pre-existing project containing persisted workflow content and a prefab reference. It discovers and creates a second project through MCP, updates editor references and a seeded control-reference version, creates a fixture and case, adds `OrderRow.cs`, creates a CSV source while the project is closed, assigns it, saves, reloads, and publishes. Fresh services then verify the published and successor versions, project/fixture/case/source IDs, memberships, assignment, model file, control and prefab references, and the untouched pre-existing workflow/prefab data.

The test attaches a dirty unrelated editor through the Designer session lookup and verifies background project creation and writes do not save it. The editor and UI dispatcher are test doubles; persistence, compilation, file layout, reference/case/source services, revision handling, publishing, and the SDK MCP calls use real implementations. No source, script, initialization routine, or workflow is executed.

Run it with:

```powershell
dotnet test src/Unit.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests.csproj --no-restore -c Release --filter "FullyQualifiedName~AutomationProjectPhaseTwoEndToEndFixture.FullProjectFlowSurvivesFreshServicesAndKeepsUnrelatedEditorUntouched" --logger "console;verbosity=minimal"
```

Result on 2026-11-28: **1 passed, 0 failed**.

## Release Designer composition-root acceptance

`AutomationProjectPhaseTwoEndToEndFixture.ReleaseDesignerMcpFlowCreatesPublishesAndReadsBackAfterRestart` is an explicit acceptance test. It stages only the Release executable, managed dependencies, and approved runtime resource directories into a unique temporary directory; it skips reparse points and excludes mutable inventories, logs, and user-local directories. It creates fresh empty `Applications`, `Automations`, and `logs` directories, then rewrites only the copied configuration for offline mode, an ephemeral loopback port, and a generated short-lived bearer token. It launches `pixel-design.exe` hidden, and an SDK client calls the actual `AppBootstrapper` MCP endpoint. The run creates a project, updates editor references, adds a fixture and case, compiles and saves `OrderRow.cs`, creates and assigns a CSV source, saves, reloads, and publishes. It stops and restarts Designer against the same disposable inventory. After restart it verifies the fixture, case, and source IDs and case assignment in both published and successor versions, the versioned assembly and `OrderRow.cs`, and that the real endpoint rejects a write to the published version. The test removes its temporary inventory on success with retries for transient Windows file-handle release, and does not write a token to disk.

For the isolated copied build, `defaultEditorReferences` is set to the current runtime's trusted platform assembly paths. The checked-in local references do not include all runtime implementation assemblies needed by the compiler after Designer is relocated to this temporary directory; using the current process's trusted platform assembly list makes those compiler references available without editing project data or checked-in/build configuration. The acceptance run used no service URL or network-backed fixture URL.

Run Designer build and the explicit composition-root acceptance with:

```powershell
dotnet build src/Pixel.Automation.Designer.Views/Pixel.Automation.Designer.Views.csproj --no-restore -c Release
dotnet test src/Unit.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests.csproj --no-restore -c Release --filter "FullyQualifiedName~AutomationProjectPhaseTwoEndToEndFixture.ReleaseDesignerMcpFlowCreatesPublishesAndReadsBackAfterRestart" --logger "console;verbosity=minimal" -- NUnit.Explicit=Run
```

Result on 2026-11-28: **1 passed, 0 failed**. The first rerun reached data-source assignment and exposed a Windows `File.Replace` failure. The assignment cache now publishes with a same-directory overwrite move; the persistence regression suite passed, and the explicit composition-root flow then passed all restart, artifact, assignment, and published-write assertions. The first post-flow run also found a transient access-denied result during temp cleanup; the harness now retries briefly, and the rerun passed with cleanup. The unused fixture-mutation guard dependency was removed from the project service and Designer composition root. The temporary test configuration does not simulate an online persistence service.

## Verification boundaries and follow-up

- Actual Release Designer MCP startup, authenticated loopback calls, local persistence, compilation, publish, process restart, and version readback ran live against disposable local files.
- The cross-tool SDK flow and fresh-service restart checks ran offline with real project services and a test double for the unrelated dirty editor.
- No listener was found on `localhost:5000`, and no disposable service-backed persistence environment was available. Service-backed acceptance remains pending. Existing remote failure/recovery cases use failure-injection fakes; they are not presented as live service verification.
- The automated acceptance tests did not run workflows, initialization scripts, or source scripts.

## Separately observed visible offline check

Alpha was open and selected in a separate disposable Designer instance. A fixture created through MCP appeared in Alpha's Test Explorer. The Automation Process root's `Enabled` property was toggled off without saving. While Beta remained closed, MCP created and read back a Beta fixture. Alpha stayed selected, the unsaved `Enabled = false` value remained visible, and Alpha's fixture stayed in Test Explorer. Reloading Alpha through MCP rejected the unsaved edit.

## Test results on 2026-11-28

| Command | Result |
| --- | --- |
| `dotnet test src/Unit.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests.csproj --no-restore -c Release --filter "FullyQualifiedName~AutomationProjectPhaseTwoEndToEndFixture.FullProjectFlowSurvivesFreshServicesAndKeepsUnrelatedEditorUntouched" --logger "console;verbosity=minimal"` | 1 passed, 0 failed. |
| `dotnet test src/Unit.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests.csproj --no-restore -c Release --filter "FullyQualifiedName~AutomationProjectPhaseTwoEndToEndFixture.ReleaseDesignerMcpFlowCreatesPublishesAndReadsBackAfterRestart" --logger "console;verbosity=minimal" -- NUnit.Explicit=Run` | 1 passed, 0 failed. |
| App Explorer view-model suite, Release | 152 passed, 0 failed. The explicit process test ran separately. |
| `dotnet test src/Unit.Tests/Pixel.Persistence.Services.Client.Tests/Pixel.Persistence.Services.Client.Tests.csproj --no-restore -c Release --filter "FullyQualifiedName~TestCaseOptionalLookupFixture" --logger "console;verbosity=minimal"` | 4 passed, 0 failed. |
| `dotnet test src/Unit.Tests/Pixel.Automation.Mcp.Tests/Pixel.Automation.Mcp.Tests.csproj --no-restore -c Release --logger "console;verbosity=minimal"` | 3 passed, 0 failed. |
| `dotnet test src/Unit.Tests/Pixel.Persistence.Services.Client.Tests/Pixel.Persistence.Services.Client.Tests.csproj --no-restore -c Release --logger "console;verbosity=minimal"` | 29 passed, 0 failed. |
| `dotnet build src/Pixel.Automation.Designer.Views/Pixel.Automation.Designer.Views.csproj --no-restore -c Release -v:q` | Succeeded, 0 errors, 8 dependency and existing source warnings. |
| `git -c core.whitespace=cr-at-eol diff --check` | Passed, exit code 0. Git reported an LF-to-CRLF notice for the endpoint documentation. |

The endpoint's prior application-settings pilot evidence remains in [DesignerMcpEndpoint.md](DesignerMcpEndpoint.md#task-10-end-to-end-verification-2026-11-25). This document records the separate Phase 2 automation-project Task 10 acceptance.
