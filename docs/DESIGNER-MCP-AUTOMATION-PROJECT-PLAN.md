# Designer MCP phase 2 — Automation project management

## Goal

An MCP client can create an automation project, manage references, add fixtures and test definitions, add C# data-model files, create and assign data sources, save, reload, and publish. The same project can be edited in Designer. Fixture and case creation uses Designer's standard empty scaffolding. Workflow authoring, test execution, and prefab tools are out of scope.

## Architecture

- Add shared authoring services in `Pixel.Automation.Projects` with typed requests and results. Reuse existing project, reference, fixture, case, and data-source persistence, along with the existing serializers and compiler. Extract operations from Designer where both callers need them. Designer owns dialogs, UI dispatch, and editor session state.
- Add thin tool groups in `Pixel.Automation.Mcp` and reuse its runner and error conventions. Address version-specific operations by project ID and explicit version. Discovery returns available versions, publication state, and the latest active version.
- Reuse the editor session for the exact target version when open. For a closed version, resolve its own files and services without opening a tab. Metadata reads avoid loading the editor or compiling. Operations against another project preserve the user's active tab and pending edits.
- Persist each successful mutation and refresh the affected open view. Explicit save flushes pending edits through Designer's existing save sequence. Reload reads persisted state and rejects dirty target state. For a closed version, save verifies persisted state and reload refreshes the project context. Coordinate writes by project version, check revisions for updates, and report conflicts when a write would overwrite an unsaved buffer.
- Keep project file access, editor references, and compilation reusable for future prefab support. Preserve prefab references and usage records in all writes.

## Data-model compilation

Compile on every MCP C# add or update before accepting the change. Stage the proposed changes together and compile the target version's complete source set with its effective code-editor assembly references. A request can contain multiple interdependent files. Return compiler diagnostics with file and line information on failure. Keep the last saved sources and active assembly if compilation fails. If persistence fails after compilation, report the failure and keep the candidate assembly from becoming current.

After a successful save, refresh an open target's data-model assembly and type provider through Designer's reload path. For a closed target, use a project/version-scoped compiler and type resolver. A later type-dependent operation, such as creating a CSV data source, resolves against the saved sources and references. Reuse a successful build only while those inputs match. Rebuild when inputs change, a current build is unavailable, or Designer restarts. Type discovery for a closed project requires neither an open tab nor execution of initialization scripts or workflows.

Draft compilation supplies types for authoring. Publish uses the existing version-manager flow to build and store the versioned assembly and apply assembly-reference updates to persisted process files.

### Breaking data-model changes

A successful model build verifies the C# source set. Existing data sources, scripts, and saved workflows can still depend on a removed or renamed type, an accessible member, or its signature.

- Compare the candidate model with the current saved model. Report removed types and members and incompatible signature or accessibility changes. Resolve saved data-source target types against the candidate and include affected source IDs and assigned case IDs when known. Use the existing compiler to check dependent scripts where their project references and globals are available. Report which dependents could not be checked.
- Reject detected breaking changes by default before saving. Allow an explicit `allowBreakingChanges` request on an editable version if the candidate model compiles. Return the same impact report with the accepted revision so the caller can repair dependents separately. Apply the same policy to file deletion and to type or member changes made through file updates. Do not rewrite scripts, workflows, or source assignments automatically.
- Let a data-source update explicitly change its target type and update its backing script or CSV configuration in the same operation. Keep the source ID so existing case assignments remain valid. Workflow repairs use Designer in this phase.
- Recheck the saved project at publish. Block publication on definite unresolved data-source target types and dependent script compilation errors where compile-only validation is available. Report unchecked dependents separately. Compile-only checks do not certify runtime behavior or CSV mapping.

## Task breakdown for Luna

Assign one task at a time. Each task includes its contract, focused tests, and endpoint documentation where applicable.

### Architecture checkpoint before Task 3

- Move project creation, standard scaffolding, and initial asset recovery orchestration into `Pixel.Automation.Projects`. Use the existing serializer, file system, persistence, and cross-platform code-generator contracts. Keep initial asset selection and recovery marker ownership together. Designer's dialog and the MCP tool should reach the same creation service, including validation and same-name serialization.
- Use `IAutomationProjectWriteCoordinator` in consumers and bind one shared instance. Coordinate each public operation exactly once. Apply the same approach to project catalog and session lookup where consumers cross a service boundary. Keep pure models and internal implementation helpers concrete.
- Keep the Designer management adapter and editor lookup in Designer. The adapter resolves the active or inactive tab matching the exact ID and version, uses `IPlatformProvider` to run editor work, and refreshes the project list after shared creation. Resolve the session and begin editor work in the same dispatched callback.
- Use editor operation names that describe their behavior, such as `SaveProjectAsync` and `ReloadFromPersistedStateAsync`. Remove creation operations from `IHome` and `INewProject` that exist solely for MCP. Use typed project failures and translate them into the existing MCP error codes at the tool boundary. Keep dialog behavior, background creation, dirty reload safeguards, and partial-save recovery covered by regressions.

### Feature tasks

| Task | Deliverable | Acceptance criteria |
|---|---|---|
| 1. Discover projects and resolve versions | Add `list_automation_projects` and `get_automation_project`, typed read results, and project/version resolution. | Open and closed versions are discoverable. Unknown project and version errors are distinct. Reading a closed version creates no files, compiles no model, and opens no tab. |
| 2. Create, save, and reload | Add `create_automation_project`, `save_automation_project`, and `reload_automation_project`. Share Designer's create and save paths and establish write coordination and revision checks. | A created project has the standard initial version and opens after restart. Explicit save includes open fixture and case edits. Dirty reload and stale updates return conflicts. Persistence failures reach the caller. |
| 3. Manage references | Read and update the separate editor-reference collections for assemblies, imports, and the whitelist. Read control references and change the selected version of an existing control reference. | An edit preserves omitted reference collections, fixture and data-source membership, and prefab references. Invalid control/version pairs fail before writing. An open workspace sees the updated references. A change to effective code-editor references invalidates the draft build used for type resolution. |
| 4. Manage fixture definitions | List, get, create, update, and delete fixture definitions using Designer's metadata, defaults, validation, and empty scaffold. | A created fixture opens in Designer and appears once after reload. Metadata edits preserve setup, teardown, case membership, and usage records. Deletion follows Designer's ownership rules. |
| 5. Manage test case definitions | List, get, create, update, and delete definitions under a fixture. Use Designer's metadata and empty case scaffold. | Cases retain their ID and parent after reload. Creation works before a source is assigned. Metadata edits preserve existing workflows and source assignments. A case ID supplied under the wrong fixture is rejected. |
| 6. Manage C# data-model files | List, read, add, and update top-level `.cs` files. Extract the shared compilation path and expose project-scoped type resolution to authoring services. Support compiling a batch of interdependent files as one candidate. Add breaking-change reporting and draft opt-in. | Add rejects duplicate names. Update detects stale content and dirty open documents. Rooted paths, traversal, and other extensions are rejected. For a closed version, a successful write immediately makes the new types resolvable. A compile error preserves the saved model. A compilable type rename or incompatible member change is rejected by default and can be saved with explicit draft opt-in. |
| 7. Manage project data sources | List, get, create, update, rename, and delete coded and CSV sources. List, create, and rename groups and move sources between groups. Resolve target types through the project's current draft build. | Both source kinds round-trip through Designer with their files, settings, and group membership. With the project closed, add `OrderRow.cs` through MCP and immediately create a CSV source targeting `OrderRow`. Repeat after restarting Designer. After an opted-in rename, repair the source by selecting the new type and verify its case assignments still point to the same source ID. The standard Empty Data Source is available once. Failed writes leave no visible partial source, assigned sources report dependents on delete, and source authoring does not execute the code. |
| 8. Assign data sources | Add `assign_test_case_data_source` and route the Designer drop handler through the same awaitable operation. | Assign and reassign work, including the Empty Data Source. Both IDs belong to the target version. The existing restriction for open cases is preserved. Persist before updating the view so a failed write leaves the old assignment visible. |
| 9. Publish a project version | Share the complete Designer publish operation, including successor creation when publishing the latest active version. Return the published version and any successor. | Compile failures and definite unresolved dependents leave the target editable. Publishing succeeds after the detected dependency is repaired and produces a loadable versioned assembly. A retry after partial persistence or failed successor creation identifies completed work and creates at most one successor. Published versions reject MCP authoring writes. |
| 10. Verify the full flow | Add a headless MCP scenario, run Designer acceptance, and document offline and service-backed verification. | Create a project, edit references, add fixture and case definitions, add C# code, create and assign a source, save, reload, and publish. Inspect both versions after restart. Repeat a closed-project edit while a different project has unsaved work. Cover a pre-existing project with workflows and prefab references. |

## Existing Designer paths to reuse

- `AutomationEditorViewModel.DoSave` saves Test Explorer before the project manager and handles failures in the UI. Share the awaitable save sequence so MCP receives persistence failures.
- `ProjectManager.CompileAndCreateDataModel` currently compiles sources and creates the editor's data-model instance. Extract compilation and type discovery so a closed project can resolve types without constructing an editor or running its initialization.
- `TestDataSourceDropHandler` currently updates the view and starts persistence without awaiting it. Share an assignment operation that awaits persistence before updating the view.
- `ProjectVersionViewModel` builds and publishes the version. `ProjectVersionManagerViewModel` creates a successor when the published version was the latest active one. Preserve both steps in the shared operation.
