# Designer MCP endpoint

Designer can expose application and control tools over the official MCP C# SDK's Streamable HTTP transport. The `Pixel.Automation.Mcp` library provides the reusable `McpEndpoint`, application tool adapters, result models and error formatting. Designer registers its existing application services and tools with the endpoint; the endpoint itself only owns HTTP hosting and lifecycle.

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

- `list_application_types`: lists compact installed type summaries. Supply `typeKey` to include its editable settings schema and registered control identity schemas.
- `list_applications`: lists non-deleted applications with optional name filter and zero-based paging.
- `get_application`: reads an application by ID, with saved settings and screens.
- `list_controls`: lists active controls by application or screen, with one owner screen per control.
- `get_control`: reads a control by ID, optionally for an exact version.
- `create_application`: validates settings against the selected installed type, saves the application and its Home screen, then refreshes the explorer without changing selection.
- `update_application`: applies an optional name and settings patch if `expectedRevision` still matches the saved application.
- `add_screen`: validates a screen name, persists it on the application by ID, and refreshes the explorer without changing selection.
- `add_control`: validates and registers a plugin identity on the requested screen, then refreshes the owning application's explorer projection when Designer is attached.

Successful calls return ordinary structured JSON with stable camel-case fields. Query failures return an MCP tool error whose text is JSON containing `code`, `message` and `targetId`. A malformed exact version returns `InvalidVersion`. Unexpected exceptions are logged with details in Designer; the client receives a generic `InternalError` response.

Successful calls also include the same JSON in a text content block so clients can consume either result representation.

The MCP adapter uses typed C# records for known result structure such as summaries, pages, screens and the selected application type. Plugin-defined settings and control identity values, along with generated JSON Schemas, remain `JsonElement` payloads. Their fields come from the shared schema service and native plugin metadata, so supporting a new plugin property does not require a matching MCP DTO change. Newtonsoft token handling remains inside `ApplicationSchemaService`.

## Tool organization

`Pixel.Automation.Mcp.McpEndpoint` owns Streamable HTTP hosting, loopback binding, bearer authentication, Host and Origin checks, and endpoint lifecycle. It does not know about application services or tools. The calling host registers `ApplicationMcpTools` and supplies the existing services through its registration callbacks:

```csharp
await using var endpoint = await McpEndpoint.StartAsync(options,
    configureServices: services => services.AddApplicationMcpServices(
        applicationTypeRegistry, schemaService, queryService, creationService, updateService, screenCreationService),
    configureAdditionalTools: serverBuilder => serverBuilder.AddApplicationMcpTools(
        postCreateCallback: refreshCreatedApplication,
        postUpdateCallback: refreshUpdatedApplication,
        postScreenCreateCallback: (applicationId, screenId) => refreshAddedScreen(applicationId, screenId)),
    configureHost: host => host.UseSerilog(logger, dispose: false));
```

`AddApplicationMcpTools` accepts optional post-create, post-update, post-screen-create and post-control-create callbacks. The screen callback receives both the application ID and the assigned screen ID. The control callback also receives the assigned control ID and exact version. Designer reads the committed application, verifies that it contains the requested screen and exact control revision, and only then replaces the explorer model on its dispatcher. Screen and control creation preserve the selected application, screen and unrelated edits; an inactive owning application's cached projection is refreshed by ID. The create-application command can still select its new application. A headless host can omit these callbacks. A host can register other services and tool groups through the endpoint callbacks. `ApplicationMcpTools` and its result models live in `Pixel.Automation.Mcp`.

Designer keeps `DesignerMcpEndpointOptions`, configuration keys, the bearer-token environment variable, and startup and shutdown orchestration. It supplies the optional awaited post-create callback to refresh the explorer on the UI dispatcher without changing selection. `McpToolRunner` handles result serialization, error mapping and logging. Future project and prefab tool groups can register alongside `ApplicationMcpTools` without adding Designer dependencies to `Pixel.Automation.Mcp`.

When a host does not supply callbacks, the tools still persist and return their results. The `explorerUpdated` response field is `null` because no explorer was attached. Designer clients retain its `true`/`false` meaning. If the repository confirms a screen save but the readable local snapshot does not yet contain its assigned ID, the add remains successful, `explorerUpdated` is `false`, and the result keeps both IDs. Any local repair warning is retained alongside the refresh warning; the remote add is never replayed.

## Shared Designer control registration

Designer capture converts plugin data into its native `IControlIdentity` and encodes captured bitmaps as PNG. It passes the prepared control and image stream to `IApplicationControlRegistrationService` in `Pixel.Automation.Applications`. The service uses explicit application and screen IDs, verifies the screen against the saved application under the shared per-application write coordinator, assigns the application ID to each identity node, and delegates image, control and membership persistence to the configured data manager. It returns the original control ID, screen ID and version. If a save fails after the control may have been written, the service checks the same IDs and repairs membership where possible; unknown outcomes are reported without replaying control creation. Designer capture and MCP `add_control` share this service. The optional MCP callback reloads the owning application by ID and applies its control projection on the dispatcher without changing the user's selection or an unrelated edit.

## Verification

The cross-platform `Pixel.Automation.Mcp.Tests` project targets `net10.0` and references `Pixel.Automation.Mcp`, `Pixel.Automation.Applications`, Core and Persistence.Services.Client only. Its `McpEndpointFixture` starts the shared endpoint without an explorer callback and uses the official SDK client to discover and call the application tools, create and read an application and screen, validate ordinary JSON results, check query and version errors, reject missing authentication and unexpected Host or Origin values, and confirm the port is released. The test application is a lightweight Core-derived type, so the fixture does not load desktop plugins.

The Windows-targeted `DesignerMcpEndpointFixture` separately covers the Designer callback path. It verifies refresh success, and that a refresh failure returns the committed IDs and warning while the application remains readable. It also registers Playwright and Windows controls and reads their identities back through `get_control`. Its host, tool and callback behavior uses test services; it does not launch the full Designer.

The `Pixel.Automation.Applications` dependency graph is Core plus Persistence.Services.Client. `Pixel.Automation.Mcp` references Applications and the ASP.NET Core shared framework for hosting the MCP SDK. Both reusable projects target `net10.0`; neither has a Windows desktop framework reference. The dependency check also confirms no `Microsoft.WindowsDesktop.App` entry in either library's resolved assets.

Earlier verification counts below predate the `add_screen` tool and are retained as historical refactor results. Current task-specific verification is recorded in the implementation report.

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

Read the saved identity with `get_control`, using the returned IDs:

```json
{"applicationId":"app-123","controlId":"control-456","version":"1.0"}
```

In headless mode, `explorerUpdated` is `null`. Designer reports `false` with a warning if its committed snapshot cannot verify the exact revision and screen membership. A confirmed remote save retains its assigned IDs and persistence outcome even if local repair or explorer refresh fails. Do not repeat registration; read the control by ID to check the saved result.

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
