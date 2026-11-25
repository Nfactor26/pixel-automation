# Designer MCP application and control review

The review started from `9f4cfc2a` and follows the [application pilot](DESIGNER-MCP-APPLICATION-PLAN.md). All five tasks below were implemented and reviewed. The [endpoint documentation](DesignerMcpEndpoint.md) records the resulting behavior and verification.

## Architecture to retain

Designer supplies its live services, selection, dispatcher and post-save callbacks. The Applications project owns discovery, plugin conversion, queries and writes. The MCP project owns transport and public tool contracts. The headless fixture exercises the same tool group. Keep the typed result envelopes and the dynamic settings and identity payloads. A plugin author should be able to add a persisted property without changing a central list of CLR types.

Keep the same write coordinator instance across the UI, MCP and persistence services in each host. Its guarantee is per process. If independent hosts will edit the same remote application, verify storage-side concurrency before promising cross-process revision protection.

## Original implementation plan and acceptance criteria

### 1. Preserve the last committed document on a failed local write

**High priority.** `ApplicationDataManager.SaveApplicationCore` and `SaveControlToDisk` delete the destination before serializing its replacement. A serialization or disk failure can destroy the last good copy. Concurrent MCP queries enumerate and deserialize these files outside that write gate. A reader can therefore skip a temporarily absent application or see an incomplete document.

In the persistence client, serialize to a unique sibling temporary file, close it, then publish it with a same-volume atomic replacement or move appropriate to the platform. Preserve first-write behavior, known-type handling and return paths. Use a temporary extension that inventory readers ignore. Handle publication failure and clean up only the temporary file owned by that operation. Keep the existing remote reconciliation path.

**Acceptance.** In the persistence fixture, inject a serializer that writes some bytes and then throws. Cover an existing application, an existing control revision, and a first save. The original bytes must survive a failed replacement. A failed first save must leave no discoverable document. Pause serialization before publication and issue a read to verify it still sees the old committed value. Then verify successful publication, including on Windows.

### 2. Make exact-ID queries independent of unrelated applications

**High priority.** `ApplicationRepositoryQueryService.GetApplication` and `GetControl` start with `LoadApplications()`. The data manager deserializes every application before the requested ID is selected. One damaged file or an unavailable plugin for another application can break a healthy exact-ID query. It also makes an exact lookup grow with inventory size.

Reuse or introduce a narrow committed-local lookup in the persistence layer. Inspect the existing direct-read and reconciliation methods first. Preserve the current local read semantics, safe path handling, deleted-item behavior and public error codes. Keep cross-application screen ownership checks on paths that actually need them.

**Acceptance.** Put a healthy application and an unrelated unreadable application in a temporary inventory. Exact application and control reads for the healthy one succeed. Missing and deleted IDs keep their existing errors. A malformed target produces a meaningful failure. Test an invalid path-like ID without reading outside the inventory. Leave list ordering, paging and duplicate-membership detection intact.

### 3. Make identity error mapping independent of exception text

`ApplicationMcpTools.AddControl` classifies `ArgumentException` using message fragments. Changing diagnostic wording can change the public tool error. The root identity reader also groups a present non-string discriminator with a missing one.

Give identity selection a small typed failure reason in Applications and map it once in MCP. Preserve the documented codes for omitted and unknown kinds and invalid payloads. Specify the desired result for a supplied null, number or object in a focused test. Keep single-kind omission and Android multi-kind selection working.

**Acceptance.** Exercise omitted, unknown, malformed and valid kinds through the SDK. Assert the public code and zero control writes for failures. Existing diagnostic wording can change without affecting classification. Keep plugin names out of the mapper.

### 4. Align plugin string validation with the advertised schema

`BuildObjectSchema` copies `RegularExpressionAttribute.Pattern` verbatim. DataAnnotations requires a full-string match for nonempty values. JSON Schema normally searches for a matching substring. For example, a plugin pattern of `[0-9]+` can accept `item42` through schema validation. The bundled strategy patterns contain their own anchors and do not expose this particular mismatch.

Define how supported DataAnnotations patterns map to JSON Schema and validate the same semantics during materialization. Account for optional empty strings, required nonblank strings and converter-supplied constraints. Cover the supported pattern subset explicitly if a .NET construct cannot be represented faithfully. Avoid a plugin-name switch.

**Acceptance.** Add synthetic plugin cases for `42`, `item42`, a trailing newline, null and empty strings. Compare the generated schema and creation result with the intended attribute behavior. Keep the existing Playwright, Selenium and Android fixtures green.

### 5. Simplify the schema code and endpoint fixture

**Maintainability, after the behavior fixes.** `ApplicationSchemaService` currently looks up the same property and constructs nullability metadata more than once. Keep one clearly named input-nullability decision with the existing precedence for CLR value types, explicit JSON requirements, setter annotations and nullable-disabled plugins. Start with this method-level change. A new project or interface for every helper would add navigation without simplifying this decision.

In `DesignerMcpEndpointFixture`, the plugin scenarios repeat service overrides, endpoint startup, transport construction and client disposal. Extract the common fixture setup with deterministic disposal on assertion failure. Keep each plugin's input and expected readback in its own test. Replace exception-driven recursive searches through example schemas with direct checks of the property and branches under test.

**Acceptance.** Deliver the service cleanup and fixture cleanup as separate diffs. Keep the tool JSON, discovery defaults, revisions, callback outcomes and partial-save behavior covered. Reviewers should be able to read one plugin scenario without following a chain of test helpers.

## Coding style for Luna

- Follow the file being edited. The established Explorer view models use explicit constructor dependencies, descriptive field names and ordinary method bodies for operations with several steps. The newer service projects use file-scoped namespaces and small immutable result records. Preserve each project's conventions.
- Use guard clauses and a named local when nullability, identity selection or recovery requires several decisions. Prefer a small method with a domain name to nested conditional expressions. Keep short projections and trivial properties concise.
- Use XML summaries on public operations. Explain what is persisted, what an omitted input means, or why recovery reuses an ID. Use an example for plugin settings or identity payloads when it clarifies the contract. Skip comments that restate assignments.
- Keep WPF dispatch and selection in Designer. Keep SDK error formatting in MCP. Keep persistence failure handling beside the write. Introduce an interface when a caller needs a distinct contract or a substitute implementation. Follow the existing injected service pattern in `ApplicationExplorerViewModel`.

## Verification

Run the fixture for the task first. At each behavior checkpoint run Applications, Persistence Services Client, AppExplorer and headless MCP tests under `src/Unit.Tests`, then build `src/Pixel.Automation.Designer.Views/Pixel.Automation.Designer.Views.csproj` and run `git -c core.whitespace=cr-at-eol diff --check`. Use a separate build configuration if an active Designer locks its output. Live service-backed acceptance still requires a disposable persistence service.

Final review passed all 148 focused tests across Applications (64), Persistence Services Client (25), AppExplorer (58), and headless MCP (1). Designer built in the separate `Task10Review` configuration with seven package warnings and zero errors. The CRLF-aware diff check passed.
