# Designer MCP endpoint

Designer can expose the five read-only application repository tools over the official MCP C# SDK's Streamable HTTP transport. The endpoint shares the running Designer's application type registry, schema service and repository query service; it does not create a separate persistence manager.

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

Successful calls return ordinary structured JSON with stable camel-case fields. Query failures return an MCP tool error whose text is JSON containing `code`, `message` and `targetId`. A malformed exact version returns `InvalidVersion`. Unexpected exceptions are logged with details in Designer; the client receives a generic `InternalError` response.

Successful calls also include the same JSON in a text content block so clients can consume either result representation.

## Tool organization

`DesignerMcpEndpoint` owns HTTP hosting, authentication and shutdown for all Designer tools. `ApplicationMcpTools` owns the current application and control operations. Its result models live in `ApplicationMcpResults.cs`.

`McpToolRunner` handles result serialization, error mapping and logging. Future project and prefab tool classes can use that same runner and register alongside ApplicationMcpTools in the endpoint. Keep their repository operations in their own services.

## Verification

`DesignerMcpEndpointFixture` connects an official SDK client to the HTTP endpoint backed by test repository services. It covers tool discovery, reads, creation, JSON output, query and persistence errors, authentication, host and origin checks, disabled mode and port release. The task 4 checkpoint passed all 71 AppExplorer tests, and the Designer build succeeded with seven package warnings.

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
