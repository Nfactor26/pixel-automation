# Designer MCP endpoint

Designer exposes application, control, and automation-project authoring tools over the MCP C# SDK's Streamable HTTP transport. `Pixel.Automation.Mcp` provides the reusable HTTP host, tool adapters, result models, and error formatting. Designer registers the services that perform and persist the operations.

See the [application and control pilot](DESIGNER-MCP-APPLICATION-PLAN.md#implementation-status), the [automation-project architecture](DESIGNER-MCP-AUTOMATION-PROJECT-PLAN.md#architecture), and the [Phase 2 acceptance results](DesignerMcpTask10Acceptance.md).

## Enable and authenticate

The endpoint is disabled by default. In the local Designer `appsettings.json`, set:

```json
{
  "mcp": {
    "enabled": true,
    "port": 8765
  }
}
```

Set a private bearer token in the environment before starting Designer. Do not add it to `appsettings.json` or source control:

```powershell
$env:PIXEL_DESIGNER_MCP_BEARER_TOKEN = "<replace-with-a-private-token>"
```

The MCP URL is `http://127.0.0.1:8765/mcp`. Choose another available loopback port by changing `mcp.port`. If the configured port is already occupied, Designer logs the port conflict and continues without the endpoint. When enabled, a missing token prevents the endpoint from starting and is reported in the Designer log. The token value is never logged.

Only loopback connections and loopback `Host` values are accepted. Requests without a browser `Origin` are allowed for native MCP clients. If `Origin` is present, it must be an HTTP loopback origin on the same port. Requests must include `Authorization: Bearer <token>`.

## Available tools

### Applications and controls

- `list_application_types`: lists compact installed type summaries. Supply `typeKey` to include its editable settings schema and registered control identity schemas.
- `list_applications`: lists non-deleted applications with optional name filter and zero-based paging.
- `get_application`: reads an application by ID, with saved settings and screens.
- `list_controls`: lists active controls by application or screen, with one owner screen per control.
- `get_control`: reads a control by ID, optionally for an exact version.
- `create_application`: validates settings against the selected installed type, saves the application and its Home screen, then refreshes the explorer without changing selection.
- `update_application`: applies an optional name and settings patch if `expectedRevision` still matches the saved application.
- `add_screen`: validates a screen name, persists it on the application by ID, and refreshes the explorer without changing selection.
- `add_control`: validates and registers a plugin identity on the requested screen, then refreshes the owning application's explorer projection when Designer is attached.

### Automation projects

| Operation | Tools |
| --- | --- |
| [Discover projects and versions](#read-automation-project-metadata) | `list_automation_projects`, `get_automation_project` |
| [Create, save, and reload](#create-save-and-reload-a-project) | `create_automation_project`, `save_automation_project`, `reload_automation_project` |
| [Publish](#publish-a-project-version) | `publish_automation_project` |
| [Manage project and control references](#manage-project-references) | `get_automation_project_references`, `update_automation_project_references`, `list_automation_project_control_references`, `set_automation_project_control_reference_version` |
| [Manage fixture definitions](#automation-project-fixture-tools) | `list_test_fixtures`, `get_test_fixture`, `create_test_fixture`, `update_test_fixture`, `delete_test_fixture` |
| [Manage case definitions and assignments](#test-case-definitions) | `list_test_cases`, `get_test_case`, `create_test_case`, `update_test_case`, `delete_test_case`, `assign_test_case_data_source` |
| [Manage model source files](#c-data-model-files) | `list_automation_data_model_files`, `get_automation_data_model_file`, `add_automation_data_model_files`, `update_automation_data_model_files`, `reconcile_automation_data_model_files` |
| [Manage data sources](#project-data-sources) | `list_test_data_sources`, `get_test_data_source`, `create_test_data_source`, `update_test_data_source`, `rename_test_data_source`, `delete_test_data_source`, `ensure_test_data_source_empty` |
| [Manage data-source groups](#project-data-sources) | `list_test_data_source_groups`, `create_test_data_source_group`, `rename_test_data_source_group`, `move_test_data_source` |

### Author an automation project from MCP

1. Call `create_automation_project`, or discover an existing project with `list_automation_projects`. Use its `projectId` and exact editable version for subsequent calls. New projects start at `1.0.0.0`.
2. Read and update references if needed. Create a fixture with the revision from `get_automation_project_references`, then create a case with the revision from `list_test_cases` for that fixture.
3. Add a model such as `OrderRow.cs` using the revision from `list_automation_data_model_files`. Read `list_test_data_sources`, then create a CSV or coded source with a saved model type. To use the standard one-row source, call `ensure_test_data_source_empty` instead.
4. Read `get_test_case` and use its revision plus the saved `dataSourceId` to assign the source. Read the case back and verify `testDataId`.
5. Use `get_automation_project` to read a fresh project revision before save, reload, or publish. After publishing the latest active version, read the published version and the editable successor by their exact versions.

Treat each revision as an opaque token for the operation that reads or returns it. For example, a source-list revision cannot authorize a case assignment. On a conflict, re-read the relevant state before deciding whether to retry. A committed response can include a `warning` when Designer could not refresh its view. For a partial persistence error, follow that tool's recovery instructions using the reported ID or revision.

### Read automation project metadata

Project catalog reads use `IProjectDataManager.GetAllProjects()` and do not depend on which project is open in Designer. They do not open an editor or initialize a project workspace. For example, first call `list_automation_projects`, then request one exact version:

```json
{
  "projectId": "sample-project-id",
  "version": "1.2"
}
```

`get_automation_project` returns the project summary, its available versions, and the matching `requestedVersion`. A malformed version returns `InvalidAutomationProjectVersion`; a missing project and a missing version return `UnknownAutomationProject` and `UnknownAutomationProjectVersion` respectively.

Example response for that read-only request:

```json
{
  "project": {
    "projectId": "sample-project-id",
    "name": "Sample project",
    "availableVersions": [
      { "version": "1.2", "isActive": true, "isPublished": false }
    ],
    "latestActiveVersion": "1.2"
  },
  "requestedVersion": { "version": "1.2", "isActive": true, "isPublished": false },
  "revision": "sha256-revision-token"
}
```

### Create, save, and reload a project

- `create_automation_project` takes a `name`, applies Designer's project-name validation, creates the standard active `1.0.0.0` version and initial scaffolding, and adds the project to the project list without opening it or changing the active editor. Initial process, model, and script assets use the same scaffold operation as UI creation. If remote asset persistence partially fails, a local pending marker preserves a retry path: the next `save_automation_project` replays those three initial uploads idempotently, including for a closed version, then removes the marker.
- `save_automation_project` and `reload_automation_project` take `projectId`, exact numeric `version`, and `expectedRevision`. Get the revision from `get_automation_project` and use the revision returned by each successful write for the next operation. Stale revisions return `AutomationProjectRevisionConflict`.
- Save flushes the matching editor's open fixtures, open cases, and process. Reload returns `AutomationProjectDirtyReloadConflict` if the matching editor has unsaved process, fixture, or case edits. For a closed version, both operations check and return its committed revision without opening a tab or changing the current selection. For a clean open version, reload stages the process, fixture/case, and data-source reads before updating the views. Clean open fixture/case editors are closed without saving and reopened by ID when those IDs still exist. Reload does not run setup, teardown, or test workflows and does not activate another tab. A failed staged read leaves the visible explorer state intact. Revisions include persisted project documents and exclude generated files under the version's `Temp` directory.
- Writes to the same project version are serialized. Persistence errors are returned to the MCP caller.

```json
{
  "projectId": "sample-project-id",
  "version": "1.0.0.0",
  "expectedRevision": "revision-from-get_automation_project"
}
```

### Publish a project version

`publish_automation_project` takes the exact `projectId`, numeric `version`, and `expectedRevision` returned by `get_automation_project` or the last successful authoring write. It compiles the saved model using the version's effective code-editor references, verifies authoritative data-source membership and saved target types, and compile-checks saved data-source scripts when their metadata, script files, and compiler references are available. Definite script compile errors block publication; unavailable script inputs are returned as unchecked dependents. It stages the versioned assembly and process assembly-identity changes, and then publishes the version. It never executes initialization scripts, data-source scripts, workflows, or tests. A dirty target editor or any incomplete project write recovery blocks publication.

Publishing the latest active version creates one deterministic editable successor cloned from the published version. Publishing a different active version creates no successor. A partial persistence error returns a recovery ID and the original revision; retry `publish_automation_project` for the same project/version with that original revision to replay the exact staged publication. Recovery verifies the saved validation inputs and authoritative reference snapshot before changing staged files, and skips asset uploads already confirmed in its marker. If version publication commits but successor creation or editor refresh is incomplete, the tool returns the committed publication with a warning and an actionable retry instruction; it reports a successor only after project metadata confirms it. The persistence API has no conditional multi-file write, so independent remote writers can still race after input validation. Saved workflow expressions remain unchecked; publication never executes them.

```json
{
  "projectId": "sample-project-id",
  "version": "1.0.0.0",
  "expectedRevision": "revision-from-get_automation_project"
}
```

### Manage project references

`get_automation_project_references` reads the six editor-reference collections for an exact project version: common, code-editor, script-editor, script-engine, script imports, and whitelisted references. Its revision covers the project version and the authoritative reference snapshot returned by that read, including an online reference-service snapshot. `update_automation_project_references` accepts the same collections as optional inputs. Omitted collections retain their saved values; an explicitly supplied empty array clears that collection. Application-configured whitelist defaults seed a new project's saved references. The saved whitelist is authoritative thereafter, so an empty array clears those entries too and reopening does not restore them. Supply the revision returned by `get_automation_project_references` or the latest successful reference write. Updates preserve control and prefab references, fixture membership, and grouped data-source membership. The remote reference service has no conditional-write API, so an independent remote writer can still race after the snapshot is read and before this update is persisted. For example, this clears script imports while changing only the code-editor assembly list:

```json
{
  "projectId": "sample-project-id",
  "version": "1.0.0.0",
  "expectedRevision": "revision-from-get_automation_project_references",
  "codeEditorReferences": ["./References/DomainModel.dll"],
  "scriptImports": []
}
```

`list_automation_project_control_references` reads each selected application/control/version tuple. `set_automation_project_control_reference_version` takes the project ID/version and reference revision, plus an existing `applicationId`, `controlId`, and exact available `controlVersion`. It validates the application, control revision, and existing project reference before saving. A successful write returns the updated project revision. Control-reference changes update the live reference cache without recompiling or running project scripts. Clean open targets apply unchanged code-reference inputs and supported script-editor, script-engine, import, and whitelist changes from one staged persisted snapshot, without saving or executing initialization scripts. If effective code-editor references change, candidate script references cannot be loaded, an editor is dirty, or refresh otherwise cannot be applied safely, the response includes a warning and the committed reference change remains available for a later refresh; the current editor workspace stays intact. Close and reopen that project version to apply deferred code-reference changes. Closed versions remain closed. The persisted editor-reference snapshot is also the source future draft compilation uses for effective code-editor assembly references.

## Installed application capability matrix

This matrix records automated coverage for concrete application types represented by the repository's plugin assemblies. `MCP` means exercised through the SDK endpoint fixture; `Service` means exercised directly through `Pixel.Automation.Applications` tests. A type appears in a running Designer only when its plugin is installed and discovered. “Pending” means the operation still needs focused verification.

| Application type | Discover type key | Create and read settings | Revision-checked settings update | Register and read control identity |
| --- | --- | --- | --- | --- |
| Playwright WebApplication | Verified (MCP) | Verified (MCP) | Verified (Service; MCP response path) | Verified (MCP, `Identifier`) |
| Selenium WebApplication | Verified (MCP) | Verified (MCP) | Verified (MCP, `GridUrl`, omitted settings preserved) | Verified (MCP, `FindByStrategy`, `Identifier`, frame default) |
| Windows UI Automation WinApplication | Verified (MCP) | Verified (MCP) | Verified (Service) | Verified (MCP, `AutomationId`, `NameProperty`) |
| Java Access Bridge JavaApplication | Verified (MCP) | Verified (MCP) | Verified (MCP, `LaunchArguments`, omitted settings preserved) | Verified (MCP, `Role`, `ControlName`) |
| Android Appium AndroidApplication | Verified (MCP) | Verified (MCP, defaults and `Capabilities`) | Verified (MCP, `Capabilities`, omitted settings preserved) | Verified (MCP, native and web identities) |
| iOS Appium application | Unavailable (no concrete application type) | Unavailable | Unavailable | Unavailable |
| RestApiApplication | Verified (MCP) | Verified (MCP, `BaseUrl`) | Verified (MCP, `BaseUrl`) | Unsupported by current plugin metadata (no control identity registration) |

The abstract Appium base and the commented iOS application are not concrete discoverable application types; iOS remains unavailable because this repository has no concrete iOS application. Selenium's settings patch and control round-trip and Java's settings, update, identity validation, and control readback were exercised through the SDK MCP client and shared services. The Java fixture does not launch a Java application or connect to the Java Access Bridge; live Java Access Bridge locator playback remains unverified. Android's fixture verifies MCP schemas, defaults, capability updates and both identity types, but does not connect to an Appium server or device; live locator playback remains unverified. Other cells use the indicated test boundary; none imply a live browser, Selenium Grid, Android device, or Designer UI session.

Successful calls return ordinary structured JSON with stable camel-case fields. Query failures return an MCP tool error whose text is JSON containing `code`, `message` and `targetId`. A malformed exact version returns `InvalidVersion`. Unexpected exceptions are logged with details in Designer; the client receives a generic `InternalError` response.

Successful calls also include the same JSON in a text content block so clients can consume either result representation.

The MCP adapter uses typed C# records for known result structure such as summaries, pages, screens and the selected application type. Plugin-defined settings and control identity values, along with generated JSON Schemas, remain `JsonElement` payloads. Their fields come from the shared schema service and native plugin metadata, so supporting a new plugin property does not require a matching MCP DTO change. Newtonsoft token handling remains inside `ApplicationSchemaService`.

## Tool organization

`Pixel.Automation.Mcp.McpEndpoint` owns Streamable HTTP hosting, loopback binding, bearer authentication, Host and Origin checks, and endpoint lifecycle. It does not know about application or project data managers. The calling host registers `ApplicationMcpTools` and `AutomationProjectMcpTools` and supplies their services through its registration callbacks:

```csharp
await using var endpoint = await McpEndpoint.StartAsync(options,
    configureServices: services =>
    {
        services.AddApplicationMcpServices(
            applicationTypeRegistry, schemaService, queryService, creationService, updateService, screenCreationService);
        services.AddAutomationProjectMcpServices(projectCatalog, projectManagementService);
    },
    configureAdditionalTools: serverBuilder => serverBuilder.AddApplicationMcpTools(
        postCreateCallback: refreshCreatedApplication,
        postUpdateCallback: refreshUpdatedApplication,
        postScreenCreateCallback: (applicationId, screenId) => refreshAddedScreen(applicationId, screenId))
        .AddAutomationProjectMcpTools(),
    configureHost: host => host.UseSerilog(logger, dispose: false));
```

`AddApplicationMcpTools` accepts optional post-create, post-update, post-screen-create and post-control-create callbacks. The screen callback receives both the application ID and the assigned screen ID. The control callback also receives the assigned control ID and exact version. Designer reads the committed application, verifies that it contains the requested screen and exact control revision, and only then replaces the explorer model on its dispatcher. Screen and control creation preserve the selected application, screen and unrelated edits; an inactive owning application's cached projection is refreshed by ID. The create-application command can still select its new application. A headless host can omit these callbacks. A host can register other services and tool groups through the endpoint callbacks. `ApplicationMcpTools` and its result models live in `Pixel.Automation.Mcp`.

Designer keeps `DesignerMcpEndpointOptions`, the configuration keys, and startup and shutdown orchestration. It supplies the application explorer callbacks and the `IAutomationProjectManagementService` implementation that coordinates with active editors. A discovery-only host can register the project catalog alone. `McpToolRunner` handles result serialization, error mapping, and logging.

When a host does not supply callbacks, the tools still persist and return their results. The `explorerUpdated` response field is `null` because no explorer was attached. Designer clients retain its `true`/`false` meaning. If the repository confirms a screen save but the readable local snapshot does not yet contain its assigned ID, the add remains successful, `explorerUpdated` is `false`, and the result keeps both IDs. Any local repair warning is retained alongside the refresh warning; the remote add is never replayed.

## Shared Designer control registration

Designer capture converts plugin data into its native `IControlIdentity` and encodes captured bitmaps as PNG. It passes the prepared control and image stream to `IApplicationControlRegistrationService` in `Pixel.Automation.Applications`. The service uses explicit application and screen IDs, verifies the screen against the saved application under the shared per-application write coordinator, assigns the application ID to each identity node, and delegates image, control and membership persistence to the configured data manager. It returns the original control ID, screen ID and version. If a save fails after the control may have been written, the service checks the same IDs and repairs membership where possible; unknown outcomes are reported without replaying control creation. Designer capture and MCP `add_control` share this service. The optional MCP callback reloads the owning application by ID and applies its control projection on the dispatcher without changing the user's selection or an unrelated edit.

## Verification

The cross-platform `Pixel.Automation.Mcp.Tests` project targets `net10.0` and references `Pixel.Automation.Mcp`, `Pixel.Automation.Applications`, Core and Persistence.Services.Client only. Its `McpEndpointFixture` starts the shared endpoint without an explorer callback and uses the official SDK client to discover and call the application tools, create and read an application and screen, validate ordinary JSON results, check query and version errors, reject missing authentication and unexpected Host or Origin values, and confirm the port is released. The test application is a lightweight Core-derived type, so the fixture does not load desktop plugins.

The [application and control review](DESIGNER-MCP-APPLICATION-REVIEW.md) added regression coverage for failed local writes, exact-ID reads, identity error codes, and regex validation. Local application and control saves publish complete documents from temporary files beside their destinations. Exact application and control reads look in the requested application's local directory and prefer the application file named for its ID. A single legacy `.app` file is accepted when its embedded ID matches. Live service-backed verification remains pending.

The Windows-targeted `DesignerMcpEndpointFixture` separately covers the Designer callback path. It verifies refresh success, and that a refresh failure returns the committed IDs and warning while the application remains readable. It also registers Playwright and Windows controls and reads their identities back through `get_control`. Its host, tool and callback behavior uses test services; it does not launch the full Designer.

The `Pixel.Automation.Applications` dependency graph is Core plus Persistence.Services.Client. `Pixel.Automation.Mcp` references Applications, Projects, and the ASP.NET Core shared framework for hosting the MCP SDK. The reusable libraries target `net10.0` and can be used by hosts without the Windows desktop framework.

The [follow-up review](DESIGNER-MCP-APPLICATION-REVIEW.md#verification) records the latest focused test and build results. The [offline acceptance run](#task-10-end-to-end-verification-2026-11-25) records the live Designer checks.

Phase 2 automation-project Task 10 acceptance, including the SDK full-flow regression and the Release Designer composition-root run, is documented in [DesignerMcpTask10Acceptance.md](DesignerMcpTask10Acceptance.md).

A live Designer smoke run used a disposable offline data directory. It opened with no automation project, connected an SDK client, discovered all six tools, created Playwright and Windows applications, queried each saved application, showed both in the explorer, saved a UI rename and read the new name through MCP. Closing the window released the configured port. The process remained alive without a window after graceful close and required explicit termination; investigate that process lifetime separately if a fully clean process exit is required.

## Example C# client

The C# SDK client can set the bearer header on its HTTP transport:

```csharp
using ModelContextProtocol.Client;

var token = Environment.GetEnvironmentVariable("PIXEL_DESIGNER_MCP_BEARER_TOKEN")
    ?? throw new InvalidOperationException("Set the Designer MCP bearer token.");

var transport = new HttpClientTransport(new HttpClientTransportOptions
{
    Endpoint = new Uri("http://127.0.0.1:8765/mcp"),
    TransportMode = HttpTransportMode.StreamableHttp,
    AdditionalHeaders = new Dictionary<string, string>
    {
        ["Authorization"] = $"Bearer {token}"
    }
});

await using var client = await McpClient.CreateAsync(transport);
var tools = await client.ListToolsAsync();
```

## Create an application

`create_application` takes the stable `typeKey`, a first-class `applicationName`, and an optional `settings` object. The settings object must match the schema returned by `list_application_types` for that type. Do not put `ApplicationName` inside `settings`.

`get_application` returns an opaque `settingsRevision`. Supply it as `expectedRevision` to update the name and/or a partial settings object. Omitted settings remain unchanged; explicit `null` is accepted only for nullable schema fields. A stale revision returns `ApplicationRevisionConflict` with the application ID. Read the application again and decide how to reapply the change; do not retry the stale patch blindly.

Designer property-grid edits use the same update service. The grid edits a detached draft and submits it with the revision captured when editing began, so a draft opened before an MCP update receives a revision conflict instead of overwriting the newer save. In Designer, successful updates refresh the explorer on its dispatcher and publish `ApplicationUpdatedEventArgs` so open automation editors reload the application. MCP update callbacks run only after persistence succeeds; a callback failure returns the committed application ID and revision with a warning. Headless hosts can omit the update callback.

```json
{"applicationId":"app-123"}
```

```json
{"applicationId":"app-123","expectedRevision":"sha256:...","settingsPatch":{"TargetUri":"https://example.test"}}
```

Example MCP tool request for Playwright:

```json
{
  "typeKey": "Pixel.Automation.Web.Playwright.Components:Pixel.Automation.Web.Playwright.Components.WebApplication",
  "applicationName": "Storefront",
  "settings": {
    "TargetUri": "https://example.com",
    "PreferredBrowser": "Chrome"
  }
}
```

The response includes the assigned `applicationId`, `homeScreenId`, effective application name, type key and saved editable settings. It also includes `explorerUpdated` and an optional `warning`. Exactly one `Home` screen is created. Use `get_application` with the returned ID to read the saved result immediately.

Creation settings are projected and serialized before persistence. If the save succeeds but the explorer refresh fails, `create_application` still returns the saved IDs and settings with `explorerUpdated: false`. The warning directs the client to retrieve the application by ID and not repeat creation. Designer logs the refresh exception with the application and Home screen IDs. A settings projection failure occurs before persistence and therefore cannot create an application without returning its ID.

If persistence reports a failure, the tool returns an error with the assigned application ID. Reconciliation reads only that application's configured local file, then consults the remote repository in online mode if the local file is absent or unreadable. A remote result is checked against the requested ID and repairs the local copy where possible. A damaged unrelated application file cannot block reconciliation. If reconciliation cannot establish the result, the error identifies the ID and says its state is unknown; check that ID before issuing another create request. Creation is never replayed during reconciliation.

Application listings skip directories without an `.app` file, including empty directories left by a failed save.

## Add a screen

`add_screen` takes an explicit `applicationId` and `screenName`. Names must contain at least three ASCII letters and be unique without regard to case within that application. Invalid names return `InvalidScreenName`, duplicate names return `DuplicateScreenName`, and missing applications return `UnknownApplication`.

```json
{"applicationId":"app-123","screenName":"Checkout"}
```

The result contains `applicationId`, the assigned `screenId`, `screenName`, `persistenceOutcome`, `explorerUpdated`, and an optional `warning`. Screen names must match the entire string and contain at least three ASCII letters; trailing line breaks are invalid. Duplicate checks use current saved names under the per-application write coordinator, including when a rename races with `add_screen`. A rename may reuse its own current name, including a case-only change.

If an online add fails during local persistence, the service queries the authoritative repository for the application and assigned screen ID. A confirmed screen is returned as saved and the local file is repaired where possible. A confirmed absence or unknown outcome is returned as a tool error with both IDs and `persistenceOutcome`; unknown means the caller should read the application before retrying. Reconciliation never repeats the add. A refresh failure after a confirmed save still returns the successful result and screen ID with a warning. Designer refresh preserves the current application and screen selection. A headless host can omit the screen refresh callback.

## Add a control

`add_control` accepts application and screen IDs, a control name, and one `identity` object. The identity is validated against the schemas registered for the saved application's plugin. For example, Playwright uses `Identifier`, while Windows UI Automation uses `AutomationId`:

```json
{
  "applicationId": "app-123",
  "screenId": "screen-home",
  "controlName": "Submit",
  "identity": { "Identifier": "#submit" }
}
```

For applications with multiple identity types, include the schema's `identityType` discriminator; each `Next` node resolves independently against the same registered alternatives. Unknown kinds, invalid fields, unknown applications and screens owned by another application are rejected before registration writes. A valid control is saved as version `1.0`, with application ownership propagated through the identity chain. The response contains `applicationId`, `screenId`, `controlId`, `version`, `persistenceOutcome`, `explorerUpdated` and an optional `warning`.

At the root, omission selects the sole registered identity type or returns `IdentityTypeRequired` when multiple types are registered. An unknown string key returns `UnknownIdentityKind`. A supplied non-string key, including null, returns `InvalidControlIdentity`. The server also validates supplied fields on each concrete identity in the chain, including [regex rules enforced on the server](ApplicationSchemaService.md).

Read the saved identity with `get_control`, using the returned IDs:

```json
{"applicationId":"app-123","controlId":"control-456","version":"1.0"}
```

In headless mode, `explorerUpdated` is `null`. Designer reports `false` with a warning if its committed snapshot cannot verify the exact revision and screen membership. A confirmed remote save retains its assigned IDs and persistence outcome even if local repair or explorer refresh fails. Do not repeat registration; read the control by ID to check the saved result.

## Selenium example

The two installed web plugins both call their application class `WebApplication`; use the returned stable `typeKey` to select the intended plugin. Selenium's editable settings include `PreferredBrowser`, `TargetUri`, `UseGrid`, and `GridUrl`:

```json
{
  "typeKey": "Pixel.Automation.Web.Selenium.Components:Pixel.Automation.Web.Selenium.Components.WebApplication",
  "applicationName": "Selenium storefront",
  "settings": {
    "PreferredBrowser": "Chrome",
    "TargetUri": "https://example.test/store",
    "UseGrid": true,
    "GridUrl": "https://grid.example.test:4444/wd/hub"
  }
}
```

Read the created application to get its `applicationId`, `homeScreenId`, and `settingsRevision`. Patch only `GridUrl` with that revision; omitted settings remain unchanged:

```json
{"applicationId":"app-123","expectedRevision":"sha256:...","settingsPatch":{"GridUrl":"https://grid-next.example.test:4444/wd/hub"}}
```

Register a Selenium control with one strategy supported by its locator (`Id`, `ClassName`, `CssSelector`, `LinkText`, `Name`, `PartialLinkText`, `TagName`, or `XPath`) and a non-whitespace `Identifier`:

```json
{"applicationId":"app-123","screenId":"screen-home","controlName":"Submit","identity":{"FindByStrategy":"CssSelector","Identifier":"#submit"}}
```

The `add_control` result supplies `controlId` and version `1.0`. Read it back with:

```json
{"applicationId":"app-123","controlId":"control-456","version":"1.0"}
```

`get_control` returns the native `FindByStrategy` and `Identifier`, version, and owning screen. A nested Selenium frame may omit `FindByStrategy` to use the plugin's existing `Name` default; if provided, frame strategies are exactly `Id`, `Name`, `Index`, `CssSelector`, or `XPath`. When a frame uses `Index`, its string `Identifier` must parse as a nonnegative 32-bit integer (for example, `"0"`). Nonnumeric, negative, and overflowing indexes are rejected before registration writes.

## Java Access Bridge example

`JavaApplication` is discovered as a Windows application. Its writable settings include `ExecutablePath`, `WorkingDirectory`, `WindowStyle`, `UseShellExecute`, and `LaunchArguments`. When `WorkingDirectory` is omitted, the Java plugin derives it from the executable path. `Role` is required for each `JavaControlIdentity` because the Java locator always compares the accessible role; the hidden scrape depth and process ID are not writable MCP fields.

Create a Java application, then read its IDs and settings revision:

```json
{
  "typeKey": "Pixel.Automation.Java.Access.Bridge.Components:Pixel.Automation.Java.Access.Bridge.Components.JavaApplication",
  "applicationName": "Java sample",
  "settings": {
    "ExecutablePath": "C:\\Apps\\Sample\\sample.exe",
    "WindowStyle": "Maximized",
    "UseShellExecute": true,
    "LaunchArguments": "--initial"
  }
}
```

Patch only `LaunchArguments` with the revision from `get_application`; omitted settings are retained:

```json
{"applicationId":"app-123","expectedRevision":"sha256:...","settingsPatch":{"LaunchArguments":"--updated --safe"}}
```

Register a Java control on the returned Home screen and read it back using the returned control ID and version:

```json
{"applicationId":"app-123","screenId":"screen-home","controlName":"Save button","identity":{"Role":"push button","ControlName":"Save"}}
```

The SDK fixture verifies Java type discovery and schema output, settings creation and patch readback (including the working-directory fallback), rejection of missing or blank roles before a control write, and the saved role, control name, owning screen, and version. A live Java Access Bridge session is still needed to verify that a running Java application exposes matching accessible roles and that locator playback succeeds.

## Android Appium example

`AndroidApplication` is discovered with Android and UIAutomator2 constructor defaults. Its settings schema includes a string-valued `Capabilities` dictionary. Its two registered identity schemas are `AndroidNativeControlIdentity` and `AppiumWebControlIdentity`; use each returned `identityType` key to select the identity when registering a control.

Create an Android application with additional string capabilities, read its `settingsRevision`, then patch only the capabilities that need changing:

```json
{
  "typeKey": "Pixel.Automation.Appium.Components:Pixel.Automation.Appium.Components.Android.AndroidApplication",
  "applicationName": "Android sample",
  "settings": {
    "DeviceName": "Pixel_8_API_35",
    "App": "C:\\Apps\\sample.apk",
    "Capabilities": { "appium:appWaitActivity": "com.example.MainActivity" }
  }
}
```

```json
{"applicationId":"app-123","expectedRevision":"sha256:...","settingsPatch":{"Capabilities":{"appium:appWaitActivity":"com.example.MainActivity","appium:autoGrantPermissions":"true"}}}
```

The supplied `Capabilities` dictionary replaces the entire field. Callers must send the complete dictionary they want to retain, including existing entries. Other omitted application settings are preserved.

Register a native selector or a web-view selector on the returned Home screen. Replace the identity discriminators with the corresponding stable keys from `list_application_types`:

```json
{"applicationId":"app-123","screenId":"screen-home","controlName":"Native button","identity":{"identityType":"Pixel.Automation.Appium.Components:Pixel.Automation.Appium.Components.Android.AndroidNativeControlIdentity","FindByStrategy":"Accessibility Id","Identifier":"save"}}
```

```json
{"applicationId":"app-123","screenId":"screen-home","controlName":"Web button","identity":{"identityType":"Pixel.Automation.Appium.Components:Pixel.Automation.Appium.Components.AppiumWebControlIdentity","FindByStrategy":"CssSelector","Identifier":"#save"}}
```

Both locators require a supported `FindByStrategy` and nonblank `Identifier`. Web frame indexes use a string identifier containing a nonnegative 32-bit integer (for example, `"0"`); omitted frame strategies retain the plugin's `Name` default. The SDK MCP fixture verifies the generated settings and both identity schemas, defaults, capability dictionary replacement and preservation of supplied entries, valid native/web control readback, and rejection of missing or unregistered identity kinds and invalid locator values before writes. This is MCP and service coverage only; live Appium server, Android device, native lookup, and web-view playback checks remain pending.

## REST API example

`RestApiApplication` exposes `BaseUrl` as an editable setting. The runtime-only `RestClient` is excluded from the settings schema. REST applications do not register control identity schemas, so `add_control` returns `UnsupportedApplicationType` for their Home screen.

Create with a fixture HTTPS URL, then patch `BaseUrl` with the revision returned by `get_application`:

```json
{
  "typeKey": "Pixel.Automation.RestApi.Components:Pixel.Automation.RestApi.Components.RestApiApplication",
  "applicationName": "REST sample",
  "settings": { "BaseUrl": "https://api.example.test/v1" }
}
```

```json
{"applicationId":"app-123","expectedRevision":"sha256:...","settingsPatch":{"BaseUrl":"https://api.example.test/v2"}}
```

The SDK fixture covers discovery, schema visibility, creation/readback, and revision-checked updates without making network requests.

## Automation project fixture tools

Fixture tools always take a `projectId` and exact numeric `version`. `list_test_fixtures` and `get_test_fixture` read only fixtures that are members of that project version. `create_test_fixture` takes the project-reference revision from `get_automation_project_references`. `update_test_fixture` and an initial `delete_test_fixture` take the per-fixture revision returned by `get_test_fixture`; that token covers both the authoritative reference snapshot and the exact saved fixture metadata snapshot. Re-read the fixture before another update or delete. Pending deletion recovery is the exception: after a partial delete has removed the server fixture, retry with the `currentRevision` field in the error result, which hashes the saved deletion marker and the current reference snapshot.

```json
{"projectId":"project-123","version":"1.0.0.0"}
```

```json
{"projectId":"project-123","version":"1.0.0.0","expectedRevision":"sha256:...","displayName":"Smoke fixture"}
```

`create_test_fixture` creates the standard empty fixture scaffold with Designer defaults for category, order, delays, mute state, and tags. `update_test_fixture` changes only metadata fields supplied in its request; it preserves the fixture ID, setup and teardown, scripts, process, cases, and usage records. Display names must be unique within the project version. A partial create returns the affected fixture ID and an actionable retry message; pass that exact value as `recoveryFixtureId` to resume. Ordinary create requests never adopt a pending fixture marker. A partial delete records its owned-test confirmation in its marker so an authorized retry can finish the same deletion. If a metadata update commits but post-write readback fails, the result includes a warning and an empty revision; call `get_test_fixture` for the next write token.

The revision in a successful create result is the project-reference token used by create; call `get_test_fixture` to obtain the fixture snapshot token before updating or deleting that new fixture. A successful update result includes a new fixture snapshot token.

`delete_test_fixture` deletes the fixture and its owned test cases and files. The request must include `confirmDeleteOwnedTests: true` when the fixture has cases. Writes reject stale revisions and will not overwrite or remove a fixture or case with unsaved Designer edits. Only the exact open project version is refreshed after persistence; other tabs are left alone, and closed versions remain closed. If the exact open editor cannot refresh after the write commits, the tool returns the committed result with a warning.

Online fixture writes compare the revision against the authoritative references snapshot read for the operation, then seed local membership updates from that same snapshot so unrelated references are retained. The persistence service does not expose conditional reference writes, so independent remote writers racing after the snapshot check cannot be excluded.

## Test case definitions

`list_test_cases` and `get_test_case` require `projectId`, exact `version`, and parent `fixtureId`; case-specific operations also require `testCaseId`. A case is readable or writable only when its ID is in that fixture's saved membership for that project version. Use the revision returned by `list_test_cases` or `get_test_fixture` with `create_test_case`, and the per-case revision returned by `get_test_case` with update or delete. Omitted metadata fields retain their values. New cases use Designer's defaults and empty workflow/script scaffold and do not require an assigned data source. Metadata updates preserve the case ID, parent, workflow, script, usage records, and data-source assignment. A partial create can be resumed with its exact `recoveryCaseId`; a partial delete can be resumed with the exact `recoveryCaseId` and `currentRevision` from the error. An open target fixture with pending edits rejects the write; only the exact matching open project version is refreshed, and a post-commit refresh failure is returned as a warning.

`assign_test_case_data_source` takes `projectId`, exact `version`, `fixtureId`, `testCaseId`, a saved `dataSourceId`, and the case `expectedRevision` returned by `get_test_case`. It verifies the source is a current member of that version and has no pending create/delete recovery, then persists the assignment before refreshing the open Designer view. It supports reassignment and the standard Empty Data Source. Cases open for editing and published versions reject assignment. The revision and local coordinator detect changes made through this Designer instance; the persistence service does not offer conditional writes against independent remote writers. For example, read the case, then call `assign_test_case_data_source` with the returned `revision` and the desired source ID; `get_test_case` returns the persisted `testDataId` afterward.

For example, list a fixture's cases, then create a case using the returned `revision`:

```json
{"tool":"list_test_cases","arguments":{"projectId":"project-id","version":"1.0.0.0","fixtureId":"fixture-id"}}
{"tool":"create_test_case","arguments":{"projectId":"project-id","version":"1.0.0.0","fixtureId":"fixture-id","expectedRevision":"<revision-from-list>","displayName":"Smoke case"}}
```

The server coordinates writes per project version and checks authoritative fixture membership plus the exact case metadata snapshot. The persistence service has no remote conditional-write API, so independent remote writers can still race after the check.

## Task 10 end-to-end verification (2026-11-25)

The live pass used Designer in offline mode with a disposable inventory under `.builds/task10-offline-inventory` and an SDK MCP client over loopback. No fixture URL was requested. MCP discovery found the Playwright and Windows application types; creation returned Storefront `c4eb04d3-7299-4159-a273-5a0b6deff3b4` / Home `d995ef14-b2c8-4359-92d4-3ca35f10fb0e` and DesktopDemo `9bab2aea-1cfd-45e1-b0d8-50d5d2d45fc4` / Home `e8c2af4d-5d25-4b26-9a85-b58862a80ff4`. DesktopDemo was selected in Designer immediately before MCP created Storefront's Checkout screen and Submit control. MCP readback showed Checkout `7ce76e53-cfe0-4dc3-9faf-4c1054f8f6aa` owns Submit `acbb2526-cc0e-4f4a-91b5-f4a5681bd660` at version `1.0`; DesktopDemo Home owns Save `fd212e5a-5f40-4ad9-a41a-ce7c2343f502` at version `1.0`.

An MCP settings patch changed Storefront `TargetUri` to `https://storefront-updated.example.com`, retained `PreferredBrowser`, and returned revision `sha256:224e824adf6286519fad626a7c93ed8b1934c79a4eae3602106a3c57a67f4329`. Replaying the prior revision returned `ApplicationRevisionConflict`, and readback kept the patched URI. After restarting Designer on the same inventory, MCP returned both original application IDs, Home and Checkout IDs, settings revisions, control IDs and versions, and screen memberships; the user confirmed the patched URI and memberships were visible in Designer.

The live instance was offline, and no service listener was available on `localhost:5000`; live service-backed verification remains pending. The partial-save readback was verified by the test-double path in `DesignerMcpEndpointFixture`: the fixture verifies the `ApplicationPersistenceFailed` tool error, then reads the assigned ID and confirms the partial application name and settings remain stored. The persistence client fixtures also use test doubles for local save and reconciliation failure cases.


The UI edit was completed manually: Storefront `TargetUri` was changed to `https://storefront-ui.example.test/catalog`. MCP read back that value with revision `sha256:bad3d1efb2ae4c45fe4b7953fe2ec69f49a476a7f4ab58a20d109e2cc61db5d7`. Using that UI-originated revision, MCP patched the value to `https://storefront-updated.example.com`; replaying the UI revision returned `ApplicationRevisionConflict` and left the new value intact.

The plan's rejected-write checks also ran against the live offline instance. A Storefront `add_control` request using DesktopDemo's Home screen returned `ScreenNotInApplication`; an array-valued `TargetUri` patch returned `InvalidApplicationPatch`. Subsequent MCP readback preserved the saved Storefront URI and the Home, Checkout, and BackgroundCheck memberships. BackgroundCheck is screen `a3aaab69-bf18-4caf-b5eb-135aececdccb`; MCP registered and read back `Background Submit` (`71d261d2-249f-409b-b68e-3c3656717eee`) and `Background Submit Selection Check` (`350633e1-a428-486b-ace0-40cfe64e79a6`), both version `1.0`, as owned by that screen. Before the second registration, the user selected DesktopDemo Home and confirmed Save was visible; after MCP saved and read back the control, the user confirmed DesktopDemo Home remained selected with Save visible.

Verification completed: Applications tests 61/61, Persistence Services Client tests 19/19, AppExplorer tests 58/58, headless MCP tests 1/1, and Designer.Views Release build succeeded (107 warnings, 0 errors). The CRLF-aware `git -c core.whitespace=cr-at-eol diff --check` is recorded after this edit.

## Project data sources

`list_test_data_sources`, `get_test_data_source`, and the data-source write tools use an exact `projectId` and numeric `version`. The list result includes the revision for create, update, rename, delete, and group mutations. Re-read the list after each successful write. `get_test_data_source` accepts only an ID that is a member of that exact version. New targets must resolve to a concrete type in that version's saved data model; `EmptyModel` is the built-in empty target. The service resolves project types without opening a Designer tab, executing the data-source script, or running project initialization/workflows. `ensure_test_data_source_empty` is the explicit idempotent action for closed versions: it creates or returns the exact standard one-row `EmptyModel` source, even if the project already has unrelated custom sources. It never substitutes an arbitrary source. `list_test_data_sources` and `get_test_data_source` remain read-only; Designer still invokes the shared initializer automatically only when an opened project's source list is empty.

Create supports coded and CSV sources. CSV `csvFileName` is a single project-scoped `.csv` filename stored under the version's `TestData` directory; it cannot be a rooted path or contain path separators. An omitted name uses an ID-based filename. A supplied filename must be free: source metadata and existing files are checked with Windows case-insensitive filename rules, and creation never overwrites an existing CSV asset. `csvContent`, `hasHeader`, and `delimiter` initialize its backing file and configuration. A CSV target must be a concrete class with a public parameterless constructor, matching `IDataReader.GetAllRowsAs<T>()`. Coded sources reject CSV-only settings. Updating a target type preserves the data-source ID and case assignments while regenerating its backing script when no replacement script is supplied. Updates otherwise change only supplied script or CSV settings/assets. Rename preserves the source ID, configuration, assets, group, and assignments. Group tools list, create, rename, and move source memberships without changing source identity. When a legacy project has multiple sources sharing one CSV file, changing one source's target preserves the old shared file.

Deletion is rejected while saved cases assign the source; the error reports the dependent case IDs. Writes require the current list revision and reject published or inactive versions. A partial create returns its exact `recoverySourceId` and a `currentRevision`; retry `create_test_data_source` with the same name, kind, exact ID, and returned revision to finish it. If remote metadata committed but an asset upload failed during update, the error returns a `currentRevision`; read the source again and retry the update for that same ID with the intended asset content. A partial delete returns its exact `recoverySourceId` and `currentRevision`; retry delete for that same ID with both values after resolving the reported cause. The current persistence client has no API to remove an orphaned remote group membership. In that case deletion is not reported as complete, list calls surface the pending-delete warning, and service-side membership repair is required before exact recovery can finish. As with reference writes, the service cannot prevent a separate remote writer from racing after the authoritative snapshot is read because the server exposes no conditional write API. A committed operation whose readback or open-editor refresh fails returns the committed result with a warning. An exact open Designer version refreshes only when its project and data-source views are clean; otherwise the write remains committed and the warning asks the user to refresh/reopen after resolving local edits. Closed versions remain closed. Designer's Test Data Explorer uses the shared project-layer initialization path to create one standard Empty Data Source when a project opens with no data sources; the path is idempotent and MCP reads do not create it.

For example, explicitly ensure the standard source in a closed project, then list sources to get the current revision before creating another source:

```json
{"tool":"ensure_test_data_source_empty","arguments":{"projectId":"project-id","version":"1.0.0.0"}}
{"tool":"list_test_data_sources","arguments":{"projectId":"project-id","version":"1.0.0.0"}}
{"tool":"create_test_data_source","arguments":{"projectId":"project-id","version":"1.0.0.0","expectedRevision":"<revision-from-list>","name":"Orders","dataSource":"CsvFile","targetTypeName":"Example.OrderRow","csvFileName":"orders.csv","csvContent":"Id\n42","hasHeader":true,"delimiter":","}}
```

The revision covers saved version files, the authoritative reference snapshot, and source metadata used by the operation. The persistence service does not expose conditional remote writes, so independent service-side writers racing after the snapshot check cannot be excluded.

## Example client configuration

For clients that accept an HTTP MCP server URL and custom headers, use this shape and replace the placeholder at runtime with the environment token:

```json
{
  "mcpServers": {
    "pixel-designer": {
      "url": "http://127.0.0.1:8765/mcp",
      "headers": {
        "Authorization": "Bearer <PIXEL_DESIGNER_MCP_BEARER_TOKEN>"
      }
    }
  }
}
```

Client configuration formats differ; keep the placeholder out of committed files and enter the actual token through that client's secret or environment-variable facility.

## C# data-model files

`list_automation_data_model_files` and `get_automation_data_model_file` read top-level `.cs` files from one exact project ID and version. The list result includes a revision covering the saved source set and effective code-editor references. `add_automation_data_model_files` and `update_automation_data_model_files` accept a `files` array of `{ "fileName", "content" }` entries, so interdependent changes compile as one candidate. Add rejects existing names; update requires existing files unless an entry sets `"create": true`, which lets one update batch mix new files with edits. Names must be plain top-level `.cs` names without rooted paths or traversal, Windows reserved names, trailing dots or spaces, or non-normalized Unicode. Both writes require the latest list revision, reject published versions, and reject dirty source buffers in the open target.

The full candidate source set is compiled before source persistence. Compiler failures include source file and line diagnostics and preserve the saved files and last good type resolver. A write that partially reaches service-backed persistence creates a durable per-version recovery marker before the first upload and returns its recovery ID. Until reconciliation, list/get expose the preserved local source snapshot with a warning, further writes are blocked, and type resolution refuses to activate any possibly partial remote snapshot, including after Designer restarts. Call `reconcile_automation_data_model_files` with the exact project ID, version, and recovery ID to replay that batch idempotently; if replay fails, the marker remains and the same ID can be retried. Removed or changed public and protected types and members are reported as compatibility breaks. Definite data-source targets and assigned cases are included when they can be read; dependent scripts, workflows, or unreadable dependent metadata are listed as unchecked. Breaking changes are rejected by default. `allowBreakingChanges: true` opts in only for an active editable version and returns the impact report with the resulting revision. For an open Designer version, compilation is committed but activation of the new model is deferred until the version is reopened; the tool returns a warning and does not execute initialization scripts. Publishing and automatic dependency repair are separate operations. The persistence service has no conditional remote write or atomic multi-file batch API, so independent remote writers can still race with reconciliation.

For example, add two interdependent files:

```json
{"tool":"list_automation_data_model_files","arguments":{"projectId":"project-id","version":"1.0.0.0"}}
{"tool":"add_automation_data_model_files","arguments":{"projectId":"project-id","version":"1.0.0.0","expectedRevision":"<revision-from-list>","files":[{"fileName":"OrderRow.cs","content":"namespace Example { public class OrderRow { public int Id { get; set; } } }"},{"fileName":"OrderEnvelope.cs","content":"namespace Example { public class OrderEnvelope { public OrderRow Row { get; set; } } }"}]}}
```

The saved model can be resolved for a closed project version without opening a tab or executing project scripts. The resolver rebuilds after restart and whenever saved sources or effective code-editor references change.
