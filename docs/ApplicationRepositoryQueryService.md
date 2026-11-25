# Application repository query service

`ApplicationRepositoryQueryService` reads committed applications, screens, control memberships and control revisions through the configured `IApplicationDataManager`. Each call reads current saved data, so a committed rename, screen change, deletion or control move is visible on the next query. Application and control details are returned as detached projections.

The registry, query service, schema service and application creation service live in the cross-platform `Pixel.Automation.Applications` project. The query API keeps IDs, names, revisions, paging and errors strongly typed, and exposes detached plugin-defined settings and identities as `System.Text.Json.JsonElement`. The library depends on Core and Persistence.Services.Client and does not reference Designer, WPF or Windows Forms.

## Queries

- `ListApplications(nameFilter, page, pageSize)` returns compact summaries of non-deleted applications, ordered by name and then ID. The optional name filter is a case-insensitive substring.
- `GetApplication(applicationId)` returns application metadata, detached persisted settings, an opaque `SettingsRevision`, and each screen with its active control count.
- `ListControls(applicationId, screenId, nameFilter, page, pageSize)` returns compact summaries for an application or one of its screens. The optional name filter is a case-insensitive substring. Each control result includes its single owning `ScreenId` and `ScreenName`.
- `GetControl(applicationId, controlId, exactVersion)` returns one control revision and a detached identity projection. Omit `exactVersion` to read the latest active revision; supply a `Version` to select that exact revision.

`GetApplication` and `GetControl` use `IApplicationDataManager.GetSavedApplication`. The lookup prefers `<id>.app` and can read a single legacy `.app` file in that application's directory when the embedded ID matches. Unrelated application files are outside the lookup. A malformed target or multiple legacy candidates produce a read failure. Exact queries read local committed state. The persistence reconciliation path handles remote fallback and local repair.

## Ownership and memberships

A control belongs to one screen at a time. Repeating a control ID inside one screen's membership list is treated as one membership. If the same ID appears on two distinct screens, the repository is inconsistent; `ListControls` and `GetControl` throw `RepositoryQueryException` with code `InconsistentControlMembership`. The message includes the application ID, control ID and all conflicting screen IDs and names. The service does not choose an owner. A committed move removes the ID from the source screen and adds it to the destination, after which the next query reports only the destination.

## Revisions, deleted controls and counts

Application settings revisions are opaque SHA-256 tokens derived from the saved application settings and screen membership. Read `SettingsRevision` from `GetApplication`, then supply it to `IApplicationUpdateService.UpdateAsync` with an optional name and partial JSON settings patch. Designer property-grid editing uses `GetDraft` and `SaveDraftAsync`: the grid edits a detached application copy, and save submits that copy with the revision captured when editing began. The update service projects its settings through the schema service and runs both entry points through the same revision check and persistence path. A stale value raises `ApplicationRevisionConflict`; callers should query the latest application and reconcile the desired change.

Updates and Designer application-document writes share a host-scoped `IApplicationWriteCoordinator`, keyed by application ID. It covers the whole read-modify-write operation so a screen or control membership change cannot save an older application snapshot over a settings update. Screen creation and rename, application deletion, and control registration, move and deletion reload the current local application document inside that operation before changing and saving it. The coordinator is reentrant so the update service can call the configured data manager while retaining the same application lock. The lock is in-memory and applies only within one running Designer host; remote repository concurrency between separate hosts is governed by the repository service.

Control revisions are selected by numeric `Version` ordering, so `1.10` follows `1.9`. A requested exact version is matched against that version; a missing version produces `VersionNotFound`. A deleted latest revision makes the control inactive, so the control is omitted from listings and its detail query returns `UnknownControl`. Memberships with no saved revisions are also omitted. Application screen counts use the same active-control rule and count distinct IDs once.

Revision reads are cached within one query only. Multiple parts of a single query reuse the same loaded revisions, including versioned controls and screen counts. The next query reloads them so newly saved changes are visible.

## Filtering and paging

List methods use zero-based pages. `page` must be zero or greater; `pageSize` must be from one through `ApplicationRepositoryQueryService.MaximumPageSize` (100). Ordering is deterministic, and the result reports total count and whether another page exists. Invalid values produce `InvalidPage` or `InvalidPageSize`.

## Errors

Expected query failures use `RepositoryQueryException`, with a stable `RepositoryQueryErrorCode` and a `TargetId`:

- `UnknownApplication` for a missing or deleted application, or an invalid application ID passed to an exact query.
- `UnsupportedApplicationType` when the saved type is not installed or the requested control has no supported identity.
- `UnknownScreen` for a missing screen; `ScreenBelongsToAnotherApplication` for a screen ID owned elsewhere.
- `UnknownControl` for an absent membership, missing revision, or deleted latest control.
- `VersionNotFound` when an explicitly requested revision is unavailable.
- `InconsistentControlMembership` when one control ID has multiple distinct screen owners.
- `InvalidPage` and `InvalidPageSize` for invalid paging arguments.

## Examples

```csharp
RepositoryPage<ApplicationSummary> applications = queries.ListApplications(
    nameFilter: "Store", page: 0, pageSize: 20);

ApplicationDetail application = queries.GetApplication(applicationId);
string revision = application.SettingsRevision;
ApplicationUpdateResult update = await updates.UpdateAsync(applicationId, revision,
    settingsPatch: JsonDocument.Parse("{\"TargetUri\":\"https://store.example\"}").RootElement);

RepositoryPage<ControlSummary> controls = queries.ListControls(
    applicationId, screenId: checkoutScreenId, page: 0, pageSize: 50);

ControlDetail savedRevision = queries.GetControl(
    applicationId, controlId, exactVersion: new Version(1, 9));
```

A `ControlSummary` has one screen owner:

```json
{
  "applicationId": "app-123",
  "controlId": "control-456",
  "name": "Submit",
  "groupName": "Default",
  "version": "1.10",
  "identityTypeKey": "Pixel.Automation.Web.Playwright.Components:Pixel.Automation.Web.Playwright.Components.WebControlIdentity",
  "screenId": "screen-789",
  "screenName": "Checkout"
}
```
