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

Successful calls return ordinary structured JSON with stable camel-case fields. Query failures return an MCP tool error whose text is JSON containing `code`, `message` and `targetId`. A malformed exact version returns `InvalidVersion`. Unexpected exceptions are logged with details in Designer; the client receives a generic `InternalError` response.

Successful calls also include the same JSON in a text content block so clients can consume either result representation.

## Tool organization

`DesignerMcpEndpoint` owns HTTP hosting, authentication and shutdown for all Designer tools. `ApplicationMcpTools` owns the current application and control operations. Its result models live in `ApplicationMcpResults.cs`.

`McpToolRunner` handles result serialization, error mapping and logging. Future project and prefab tool classes can use that same runner and register alongside ApplicationMcpTools in the endpoint. Keep their repository operations in their own services.

## Verification

DesignerMcpEndpointFixture connects an SDK client to a real HTTP endpoint backed by test repository services. It covers tool discovery, reads, changed data, JSON output, query errors, authentication, host and origin checks, disabled mode and port release. Starting the full Designer, saving through its UI and confirming shutdown through the application remain manual acceptance checks.

The implementation checkpoint passed all 55 AppExplorer tests and the Designer build. The build reported seven package warnings. Full Designer acceptance is pending. Use a disposable inventory to complete these checks.

1. Enable MCP, start Designer without opening a project and connect an MCP client.
2. Read an existing application and control.
3. Rename the application in Designer and save it. Confirm the next MCP read returns the saved name.
4. Close Designer and confirm the configured port is released.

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
