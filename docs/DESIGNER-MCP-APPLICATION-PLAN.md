# Designer MCP application pilot

## Implementation status

The application and control pilot is implemented through all nine tools. Offline Designer acceptance is complete. Live service-backed verification remains pending.

| Pilot scope | Implemented behavior and reference |
| --- | --- |
| Type discovery and plugin schemas | Stable application and identity keys, constructor defaults, generic settings conversion, and plugin validation. [Schema service guide](ApplicationSchemaService.md) |
| Application and control reads | Paged listings, committed settings and screen counts, single-owner control membership, and numeric control version lookup. Exact reads use the requested application's local directory. [Query service guide](ApplicationRepositoryQueryService.md) |
| Endpoint and reusable libraries | The Applications and MCP libraries are cross-platform. Designer supplies the live repository, application services, and explorer callbacks. Headless hosts can use the same tool group. [Tool organization](DesignerMcpEndpoint.md#tool-organization) |
| Application, screen, and control writes | Application creation adds a Home screen. Revision checks protect settings updates. Screen creation and control registration share persistence with Designer, preserve selection on refresh, and reconcile partial saves using the assigned IDs. [Tool reference and examples](DesignerMcpEndpoint.md#available-tools) |
| Plugin coverage and acceptance | The capability matrix covers installed Playwright, Selenium, Windows, Java, Android, and REST types. The offline run verifies Designer and MCP readback after restart. [Capability matrix](DesignerMcpEndpoint.md#installed-application-capability-matrix) · [Offline acceptance](DesignerMcpEndpoint.md#task-10-end-to-end-verification-2026-11-25) |
| Follow-up review | All five tasks are complete. They cover atomic local writes, exact-ID lookup, typed identity errors, regex validation, and cleanup of the schema service and endpoint fixture. [Review record and test results](DESIGNER-MCP-APPLICATION-REVIEW.md) |

The sections below preserve the original plan. Use the endpoint reference for current request and response shapes.

## Goal and first demonstration

Connect a model to a running Pixel Designer with no project open. Have it create a Playwright application and a Windows application, edit their settings, add screens and register controls. A user should see the results in the explorer, make a change there, and have the model read it back on its next call. Restart Designer and retrieve the same objects by ID.

Discover all installed concrete application types. Generate settings and identity schemas generically from metadata, so new supported properties require no central registry changes. Use Playwright and Windows as the first demonstration cases because their settings and identities differ. Here, adding a control means saving an identity supplied by the caller, such as a Playwright selector or Windows automation ID. Interactive capture continues through the existing Designer UI. The pilot covers the application repository only.

## Architecture

```text
MCP client → Designer-hosted MCP tools ──┐
                                        ├→ shared application repository operations
Designer dialogs, property grid, capture ┘     ├→ installed plugin types and identity adapters
                                              ├→ IApplicationDataManager → configured persistence
                                              └→ committed model changes → explorer refresh
```

**Transport and lifetime.** Host an opt-in Streamable HTTP endpoint on loopback at a configurable port and route `/mcp`. Start after the Designer repository is ready and stop on exit. Use the official C# SDK and pin a release compatible with the Designer target. Pass the existing Designer service instance from Ninject into the HTTP host. Starting another container full of repository services would give the client a different view of the application data. Require a configured user-local bearer token, restrict Host to loopback and reject unexpected browser Origins. A port collision should leave the editor usable and identify the port. [C# SDK transport guide](https://csharp.sdk.modelcontextprotocol.io/v2/concepts/transports/transports.html)

**Shared operations.** Put the first implementation alongside AppExplorer. Take ordinary typed requests with explicit application and screen IDs and return awaitable results. Extract the existing mutation sequences and reuse them from UI and MCP. Keep dialogs, selection changes, notifications, and WPF collection refresh in the explorer. Dispatch collection updates to the UI thread. Updating an inactive application must preserve the user's selection and refresh that application's projection when visible.

**Live queries.** Reuse the repository load that seeds the explorer. Read committed application settings and screen membership by ID. Query control details only for the requested scope. A UI rename, screen addition, deletion, move or capture must be reflected on the next call. A control has one screen owner; duplicate membership IDs within that screen count once, while membership on multiple distinct screens is reported as inconsistent repository data. Define latest using numeric version ordering and offer exact revision lookup. Never treat the selected screen's Controls collection as the whole repository. See [ApplicationRepositoryQueryService](ApplicationRepositoryQueryService.md) for the query API, result shapes and error behavior.

**Plugin contract.** Derive available types from the installed concrete IApplication types that supply KnownApplications. Use stable keys such as assembly simple name plus full type name. Selenium and Playwright both define WebApplication. Resolve keys through the discovered registry. Expose reviewed persisted settings, their types, defaults and enum choices. Application name is a first-class field. Keep runtime objects such as a Playwright page and process handle out of tool schemas. Describe supported identity inputs per owning application type. The current capture handler accepts a native IControlIdentity or passes plugin-specific captured data to an optional IControlIdentityBuilder. Each MCP adapter must construct the expected native identity or typed builder input.

**Persistence and concurrent editing.** Serialize writes to the same application across both entry points. Validate the full request before persistence. Stage property-grid and MCP settings edits on detached copies, or guard an application while its grid edit is pending. A committed settings revision lets clients detect stale edits. Preserve the data manager's local and configured service-backed paths. Screen and control creation also update the owning application's membership and persist the application file. Report success only after the object and its membership are readable. If a write fails midway, report the stage and affected IDs, invalidate stale state and reconcile using the original IDs before replay. A client that loses a create response should look up the result before repeating it.

## Generic discovery and schema requirements

Keep ApplicationTypeRegistry limited to keys, runtime types and display metadata. Discovery must avoid constructing applications or reading instance properties. Its constructibility rule must match the public parameterless constructor used by existing application creation.

Implement settings and control schema generation in a separate service, requested on demand. Use one explicitly configured JSON contract for schema generation and eventual MCP value conversion. Preserve native Designer persistence through its existing serializer. Include inherited editable persisted fields through a common metadata policy, with framework-managed IDs and runtime state excluded. Represent ApplicationName as a first-class input. A newly added supported property should appear without adding a type-name branch or field list.

Use JSON Schema Draft 7 for generated schemas and validate each input against that schema before constructing an application or identity. Enum converters are reflected directly in enum schemas; other Newtonsoft property converters that change a value's JSON shape must implement the schema-provider contract so the schema and converter agree. TimeSpan uses ISO 8601 duration strings (for example, `PT5S`) for defaults and inputs. Polymorphic identity objects use `identityType`, whose value is the stable application type key format (`assemblySimpleName:fullTypeName`) for the registered identity type; each `Next` node resolves independently through its owning application's registrations.

Nullability uses Newtonsoft's explicit `Required` null constraints first, then nullable reference metadata and `Nullable<T>`. Unknown reference nullability is treated as nullable for compatibility with nullable-disabled plugins; non-nullable value types remain non-nullable. Defaults are emitted only when they validate against their property schema, with invalid instance defaults omitted. Enum choices and defaults use the selected Newtonsoft enum converter, including naming strategies and `EnumMember`; flags schemas admit converter-formatted combinations of atomic flag names.

Schemas must describe dictionaries as objects with typed values, collections with item schemas, nested objects, nullable values, integer and numeric values, enums, URI values and recursive references. Defaults, when supplied, must be JSON values with their original types. Default inspection must be explicit and isolated from type discovery, with failures reported for the requested type. Prefer a compatible serializer-backed schema facility. Verify its handling of this repository's DataMember and IgnoreDataMember metadata before adopting it.

Declare application-to-control identity associations in plugin-owned metadata or registration. Reuse an existing association if one actually provides this information. Support multiple identities per application where needed and validate registered identities against IControlIdentity. Generate their schemas using the same service. Application type names, property names and installed plugin lists must not be embedded in central dispatch branches. Derive advertised support from actual registrations and implemented operations.

The correction to the current task 1 implementation should first complete task 1 alone. Implement task 1a in a subsequent assignment.

## MCP tools

Lists return compact summaries and support a bounded page size, continuation cursor and optional name filter. IDs are opaque. Return tool errors with a stable code and the relevant field or target ID. Distinguish empty results, unknown targets, invalid fields, unsupported capabilities, conflicting edits and persistence failures.

| Tool | Inputs | Result |
| --- | --- | --- |
| list_application_types | Optional type key | Installed keys and labels. For one key, return writable settings schema, supported operations and control input schema. |
| list_applications | Filter and paging | Application IDs, names and types. Omit deleted applications. |
| get_application | Application ID | Name, type, settings, settings revision, platforms, screens and their IDs. |
| create_application | Type key, name, optional settings | New application ID, effective settings, revision and Home screen ID. |
| update_application | Application ID, expected settings revision, name or settings patch | Saved settings and new revision. Preserve omitted fields. |
| add_screen | Application ID and screen name | New screen ID and name. Apply the dialog's naming rules. |
| list_controls | Application ID, optional screen ID, filter and paging | IDs, names, one owning screen ID and name, identity kinds and latest versions. |
| get_control | Application ID, control ID, optional version | Name, one owning screen ID and name, version and identity details. |
| add_control | Application ID, screen ID, name, typed identity fields | Control ID, screen ID, initial version and normalized identity. Resolve the identity type from the owner. |

## Refactor before task 5

The refactor moved repository operations and HTTP hosting into two reusable libraries. The six existing MCP tools and the Designer creation flow passed automated verification across four test projects. Continue with task 5, `update_application`. [Verification](DesignerMcpEndpoint.md#verification)

```text
Designer startup and configuration
    ├─ Pixel.Automation.Mcp → Pixel.Automation.Applications → Core and persistence
    └─ AppExplorer UI      → Pixel.Automation.Applications

Future standalone executable → Pixel.Automation.Mcp
                               → supplies plugins, persistence and host configuration
```

| Project | Responsibility |
| --- | --- |
| `Pixel.Automation.Applications` | Type discovery, schema generation and conversion, repository queries, and creation. Reference Core and the existing persistence client. |
| `Pixel.Automation.Mcp` | Tool registration, application tool adapters and DTOs, result and error formatting, and reusable Streamable HTTP hosting. Reference the Applications library. |
| Designer and AppExplorer | Read Designer configuration, supply existing service instances, control host lifetime and update WPF collections on the dispatcher. |

Both libraries should use the solution's cross-platform target framework. Keep plugin discovery at the host boundary through the existing `ITypeProvider`. Installed plugins retain their own platform requirements. A standalone executable would also need to configure its serializer, inventory and persistence mode. Use a headless test host to prove the dependency split in this checkpoint.

### Refactoring tasks

1. **Move the application services.** Move `ApplicationTypeRegistry`, `ApplicationSchemaService`, its converters, `ApplicationRepositoryQueryService` and `ApplicationCreationService` into `Pixel.Automation.Applications`. Update the solution, project references and tests. Keep `ControlIdentityTypeAttribute` in Core because plugins already use it. The explorer and MCP should use the same configured repository instances. The new library must build without WPF, WinForms, Designer or the MCP SDK.
2. **Simplify the JSON boundary.** Keep names, IDs, revisions, paging, results and errors typed. Use a single `JsonElement` for each plugin-defined payload exposed by shared service or MCP APIs. Keep `JObject`, token traversal and Newtonsoft conversion inside the schema implementation. Remove the duplicate settings fields from `ApplicationCreationResult` and prepare its settings payload before persistence. Keep Newtonsoft for native persistence where already configured. Preserve existing property names, typed scalar values, nested identities and converter behavior. Parse inputs with settings that preserve JSON strings and numeric precision. Reuse typed projection records when the wire shape already matches and keep MCP-specific records beside their tools.
3. **Separate the explorer refresh.** Keep `IApplicationExplorerUpdater` on the Designer side. Give the MCP host an optional, awaited post-create callback that receives the committed application through a UI-independent contract. Designer supplies it and dispatches the refresh while preserving the user's selection. The existing explorer command can continue to select the new application and open its grid. Preserve the saved ID and refresh warning if the callback fails. Hosting and creation must work with no callback. Make the refresh status optional for headless hosts and keep its current meaning for Designer clients. Use this single extension point for the current flow.
4. **Move MCP hosting and tool adapters.** Move `ApplicationMcpTools`, its DTOs and `McpToolRunner` into `Pixel.Automation.Mcp` along with reusable endpoint setup. Make service registration and tool registration reusable so a host can supply existing instances. Keep Designer-specific settings, environment variable names, startup and shutdown in Designer. Preserve the current opt-in configuration, loopback endpoint, bearer authentication, Host and Origin validation, tool names, response fields and error codes. Keep an explicit registration point for additional tool groups.
5. **Verify both hosts.** Adapt the existing SDK HTTP integration fixture to run against the new library with no Designer project reference, using test repository services and a temporary inventory where needed. Exercise discovery, all read tools and creation with no UI callback. Cover the Designer callback path, including a refresh failure that returns the saved ID, and keep existing persistence recovery tests. Build both libraries and Designer. Verify the project dependency graph excludes the Windows desktop framework from the reusable libraries. Update [Designer MCP endpoint](DesignerMcpEndpoint.md) and the two service guides with the final project boundaries and configuration. Record live Designer checks separately from SDK integration checks.

The handoff for each assignment can use the prompt below.

> Implement refactoring task N under “Refactor before task 5” in docs/DESIGNER-MCP-APPLICATION-PLAN.md. Read applicable AGENTS.md instructions and inspect the current service, host and tests before editing. Preserve the existing tool contracts and user-visible behavior. Follow the repository's naming and formatting conventions. Use readable methods and comments that explain decisions. Run the affected tests and builds. Report what moved, any dependency or contract changes, exact verification results, and any pending live Designer checks. Stop at the end of the assigned refactoring task.

## Luna implementation tasks

Tasks 1, 1a and 2 are implemented and committed. Task 3 is implemented with automated HTTP client coverage. During the task 4 live smoke run, the full Designer started without an automation project, served MCP reads, returned a saved UI rename on the next query and released the port after its window closed. The process remained alive without a window and required explicit termination; see docs/DesignerMcpEndpoint.md for that observation.

Execute one row per assignment in dependency order. Each checkpoint should leave the current UI usable. Task 3 is the first live read demonstration. Task 8 is the first complete write demonstration.

| Task | Implementation boundary | Acceptance criteria |
| --- | --- | --- |
| 1. Discover types | Extract InitializeKnownApplications into a shared registry for all installed concrete applications. Keep keys, runtime types, display metadata and platforms. Remove field descriptors and manually maintained capabilities from the registry. | Existing explorer choices survive. Both web plugins have distinct keys when installed. Unknown keys fail explicitly. Discovery invokes zero application constructors and getters. Advertised types meet the existing creation path's constructor requirements. |
| 1a. Generate schemas generically | Implement the separate JSON contract and schema service and plugin-owned identity associations described above. | Synthetic types demonstrate automatic inclusion of a newly added field, inheritance, enums, nullable integers, dictionaries, collections, nested objects and recursion. Defaults retain JSON types. Runtime and managed fields are excluded. Two unrelated synthetic application/identity pairs work without central branches. Validate representative schemas against real installed types. |
| 2. Read the repository | Implement application and control queries. Start with the explorer's initial load, LoadControlDetails and the data manager's revision reads. | With two apps, an empty screen, a deleted app and multiple versions, listing, filtering, paging and exact reads give the expected results. Latest selects 1.10 over 1.9. Every control has one screen owner; inconsistent multi-screen memberships return a stable error. Saved moves are visible on the next query. Reading an inactive app leaves selection intact. Existing captures remain readable. |
| 3. Host read tools | Wire only the read tools through the Designer composition root and AppBootStrapper. Document the tested endpoint and client configuration with token redacted. | A real MCP client initializes, lists tools and reads an existing app without opening a project. A saved UI rename appears on the next call. Missing token is rejected. Disabled mode opens no listener. Closing Designer releases the port. |
| 4. Create applications | Extract AddApplication initialization and persistence. The UI may still select the new app and open its grid. MCP supplies all initial values in one operation. On persistence errors, reconcile the assigned ID before a caller retries. | Create Playwright and Windows apps with distinct IDs, correct platforms, persisted settings and exactly one Home screen each. Both appear in the explorer. Unknown type or invalid settings create zero entries. |
| 5. Edit name and details | Share the update operation with grid save and rename. Check the expected revision within the shared per-application write coordinator. Grid edits remain detached and save with the revision captured at edit start. | Change TargetUri alone and preserve PreferredBrowser, ID and screens. Edit one Windows field. An invalid mixed patch saves nothing. Two patches from one revision yield one success and one conflict. A pending grid edit and an MCP edit cannot silently overwrite each other. Application-document mutations reload current state and persist under the same coordinator. |
| 6. Add screens | Share validation with ApplicationScreenViewModel and extract the membership save from CreateScreen. | With another app selected, add Checkout to the requested app. It appears once, including after reopen. Invalid and duplicate names match UI behavior. Concurrent identical additions yield one membership. |
| 7. Share control registration | Extract the common storage path from HandleAsync and AddControlDetails. Accept an explicit owner, screen and native identity. Keep existing typed capture conversion, optional image handling, ID propagation through Next and initial version 1.0. | UI capture with an image still round-trips. All nodes in a chained identity have the right owner. Adding on a background screen writes one membership and leaves the visible screen accurate. Inject failure between control storage and membership save and demonstrate repair with the same ID. |
| 8. Add controls through MCP | Resolve registered identity kinds and convert supplied values through the task 1a JSON contract. Use task 7 for storage. | Add a Playwright Submit selector and Windows Save automation ID. Retrieve both by ID and confirm native field values and versions after restart. Reject unknown identity kinds, incompatible fields and another application's screen ID before writing. Support a new registered identity without central dispatch changes. |
| 9. Extend installed plugin coverage | Repeat one assignment per remaining installed type. Inspect its editable persisted properties, including collections, and its native control identities. Start with Selenium, then cover Java, Android, iOS and REST as installed. | Record a capability matrix for all discovered concrete types. For each, create, edit a representative type-specific field and read it back. For every control-capable type round-trip one identity. For a type with no supported control identity advertise that fact and return an unsupported error. Mark outstanding adapters explicitly. |
| 10. Verify end to end | Run the focused suite and the demonstration below in a disposable inventory. Exercise local persistence and service-backed behavior. | Both entry points see each other's committed changes. IDs, revisions and membership survive restart. A failed save returns a tool error. Record which persistence modes were tested live and which used doubles. |

## Manual acceptance run

1. Start Designer with MCP enabled. Connect a client and discover the Playwright and Windows schemas. Create Storefront with TargetUri set to https://example.com and DesktopDemo with a Windows executable path. Record returned app and Home IDs.
2. Leave DesktopDemo selected. Through MCP add Checkout to Storefront, then add Submit with Identifier set to `[data-testid="submit"]`. Read Submit by ID. Confirm DesktopDemo is still selected and its screen contains its own controls.
3. Open Storefront in Designer and save a different TargetUri. Read it through MCP. Patch it again with the returned revision and confirm the UI shows the new value. Replay the old revision and verify the value stays intact.
4. Add a Windows control with AutomationId set to SaveButton. List each application's controls. Attempt a cross-application screen ID and an invalid settings patch. Check the listings and details against the last successful saves.
5. Restart Designer and reconnect. Retrieve both applications and controls by their original IDs. Inspect both screens in Designer. Pass when both clients agree on names, settings, ownership, versions and membership.

## Execution handoff

> Implement task N from docs/DESIGNER-MCP-APPLICATION-PLAN.md in this checkout. Read its named source methods and existing fixtures first. Reuse Designer's existing persistence and event paths. Add focused tests for the row's acceptance criteria. Report files changed, exact commands and results, and any criterion still requiring a live Designer. Stop at the task boundary.

Run these commands from the repository root on Windows. Add the affected host or plugin tests as their tasks land.

  ```powershell
  dotnet test src/Unit.Tests/Pixel.Automation.Applications.Tests/Pixel.Automation.Applications.Tests.csproj
  dotnet test src/Unit.Tests/Pixel.Persistence.Services.Client.Tests/Pixel.Persistence.Services.Client.Tests.csproj
  dotnet test src/Unit.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests/Pixel.Automation.AppExplorer.ViewModels.Tests.csproj
  dotnet test src/Unit.Tests/Pixel.Automation.Mcp.Tests/Pixel.Automation.Mcp.Tests.csproj
  dotnet build src/Pixel.Automation.Designer.Views/Pixel.Automation.Designer.Views.csproj
  ```

## Source map

- [ApplicationExplorerViewModel](../src/Pixel.Automation.AppExplorer.ViewModels/Application/ApplicationExplorerViewModel.cs) owns type discovery, application creation, property-grid save and screen creation. [ApplicationScreenViewModel](../src/Pixel.Automation.AppExplorer.ViewModels/Application/ApplicationScreenViewModel.cs) validates screen names.
- [ControlExplorerViewModel](../src/Pixel.Automation.AppExplorer.ViewModels/Control/ControlExplorerViewModel.cs) owns selected-screen projection, capture conversion, image handling and registration.
- [ApplicationDataManager](../src/Pixel.Persistence.Services.Client/DataManagers/ApplicationDataManager.cs) provides local and service-backed persistence and revision lookup. [ApplicationDescription](../src/Pixel.Automation.Core/Models/ApplicationDescription.cs) defines screen and control membership.
- [AppBootStrapper](../src/Pixel.Automation.Designer.ViewModels/AppBootStrapper.cs) owns Designer startup and exit. [PersistenceModules](../src/Pixel.Automation.Designer.ViewModels/Modules/PersistenceModules.cs) registers the singleton data manager.
- [Playwright WebControlIdentity](../src/Pixel.Automation.Web.Playwright.Components/WebControlIdentity.cs), [WebControlIdentityBuilder](../src/Pixel.Automation.Web.Playwright.Components/WebControlIdentityBuilder.cs) and [Windows WinControlIdentity](../src/Pixel.Automation.UIA.Components/WinControlIdentity.cs) supply the first two control formats.
