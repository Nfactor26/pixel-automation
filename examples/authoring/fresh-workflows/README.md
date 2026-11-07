# Workshop Desk fresh workflow fixture

A deterministic local browser page for a new evaluation set. It binds only to `127.0.0.1:4174`, stores records in page memory, and uses no external services or credentials. Reload the page to reset all records.

## Serve

From the repository root, run in PowerShell:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File examples\authoring\fresh-workflows\serve.ps1
```

Keep the server open and open the precreated `Workshop Desk Evaluation` application in Designer (target URI `http://127.0.0.1:4174/`). The application and 19 selector controls are copied from the existing Playwright fixture and stored in `.builds/Debug/Designer/net8.0-windows/Applications/b4da2d5e-5275-475c-9431-88e7cd9303a1`. The controls use the selectors below and have no screenshots. The page is separate from the earlier `:4173` matching fixture.

## Controls to capture

| Suggested name | Selector | Purpose |
|---|---|---|
| Customer Name | `#customer-name` | Request form name |
| Contact Email | `#contact-email` | Email input and duplicate detection |
| Workshop | `#workshop` | Native select options: Screen Printing, Woodworking, Clay Basics |
| Seat Count | `#seat-count` | Number input, valid range 1–8 |
| Terms Checkbox | `#terms` | Required agreement |
| Submit Request | `#submit-request` | Disabled until fields are valid |
| Request Error | `#request-error` | Duplicate email error |
| Request Success | `#request-success` | Successful submission status |
| Queue Search | `#queue-search` | Filters visible request rows by any cell |
| Visible Request Count | `#visible-count` | Number of currently visible rows |
| Request Rows | `#request-rows tr` | Find All row collection; row text contains email and state |
| Review Request | `button[aria-label^='Review ']` | Nested under Request Rows; match the row by email before clicking |
| Selected Request | `#selected-request` | Chosen email in review form |
| Decision | `#decision` | Approve or Waitlist |
| Save Decision | `#save-decision` | Disabled until a request and decision are selected |
| Decision Result | `#decision-result` | Result after save |
| Availability Loading | `#availability-loading` | Initially visible, then hidden |
| Availability Ready | `#availability-ready` | Appears after 900 ms |
| Empty Queue | `#empty-queue` | Visible when search has zero matches |

Use visible option text for the workshop and decision selects. The Review Request selector is relative to its Request Rows parent; filter the parent rows by email, then click the nested button. Reloading resets the fixture.

## Candidate evaluation workflows

These are task ideas, not frozen prompts or golds:

1. Enter an incomplete request and confirm Submit remains disabled; complete valid fields and agreement, then submit and assert the confirmation.
2. Submit one email, attempt it again with a different name, and assert the duplicate error while the queue retains one matching request.
3. Create one request for each row in a typed two-row data source and assert the confirmation contains that row name.
4. Search for a missing email and verify zero rows plus the empty-state message.
5. Find a request by email, open its nested Review button, choose Approve or Waitlist from row data, save, and verify the matching row's state.
6. Wait for availability to finish without a fixed sleep, then verify the ready message and hidden loading message.

The six cases intentionally exercise different workflows against a page built for this evaluation. Before scoring, audit these task formulations against all previously exposed prompts, generated plans, repairs, and support changes. Any workflow that reuses exposed behavior should be labeled development-only and replaced. The page itself can remain the fixed environment; freeze its content hash and captured-control catalogue with the evaluation.

## Stop

Press Ctrl+C in the server window.





