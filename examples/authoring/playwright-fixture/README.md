# Local Playwright fixture

This static page provides captured controls for the first Playwright authoring batch. It does not submit data or contact external services.

## Run

From the repository root, start the local server in PowerShell 7:

```powershell
pwsh -NoProfile -File examples/authoring/playwright-fixture/serve.ps1
```

Keep that window open. Open `http://127.0.0.1:4173/` in the Pixel application browser and add the controls listed below to that application. The page resets on navigation. The busy indicator hides after 1.2 seconds and the ready message appears at the same time.

## Capture these controls

Capture each control using the browser's normal capture workflow, then save the application and controls in Pixel:

| Suggested control name | Element | Purpose |
|---|---|---|
| `ExactStatus` | `#status-exact` | Literal text `Order [42]`, including square brackets |
| `PatternStatus` | `#status-pattern` | Regex case `ORDER 9` |
| `EmailInput` | `#email-input` | Fill and then check input value |
| `DisabledSubmit` | `#disabled-submit` | Disabled state assertion |
| `Submit` | `#enabled-submit` | Enabled button for right-click options |
| `SubmitEvent` | `#submit-event` | Visible right-click result (`Button received right click`) |
| `BusyIndicator` | `#busy-indicator` | Wait for hidden, with a 2 second limit |
| `ReadyMessage` | `#ready-message` | Wait for visible after navigation |

The fixture also gives the model a small set of intentional distinctions to learn: literal text versus a regular expression, text content versus an input value, disabled state, and a condition that changes without a fixed sleep.

## Stop

Press Ctrl+C in the server window. The server only binds to loopback (`127.0.0.1`).


