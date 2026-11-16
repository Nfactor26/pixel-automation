# Stock Search

<!-- pixel-spec v1 fixture stock-search -->

## Setup once

1. Launch Stock Portal.

## Setup for each data row

1. Open the Stock Search page.

## Teardown for each data row

1. Return to Stock Search and click Clear to reset the search form.

## Teardown once

1. Close Stock Portal.

## Agent step map

Fingerprints are SHA-256 of the exact step text plus its lifecycle scope. Numbers are display hints only.

| Step key | Source | Fingerprint |
| --- | --- | --- |
| launch-portal | setup once, step 1 | `sha256:dd342a0238783ed90a80f9fe1aab58bf9ee89c56a65c9e58aca8aebda75e5040` |
| open-search | setup for each data row, step 1 | `sha256:5db661490694369f759d39b96e506cf8312c96ad5808fc22794af501da69c804` |
| clear-search | teardown for each data row, step 1 | `sha256:b6a153fadfd4742e20ea77368e0a2c7da262c48e5ff4b9a7ea84ba7a69a890d8` |
| close-portal | teardown once, step 1 | `sha256:fb43b5fb38b75b4b309c138013394246e2fbd368bc94738d88bf8f9a295cc15d` |

## Review details

This fixture has action steps only, so it has no check interpretation rows. Lifecycle headings determine when each action runs: one-time setup, setup for each row, teardown for each row, then one-time teardown.

## Controls and prefabs

### Application: Stock Portal

Application ID: `33333333-3333-4333-8333-333333333333`

#### Controls

| Logical key | Label | Used by step keys | Native control ID |
| --- | --- | --- | --- |
| clear-button | Clear | clear-search | `88888888-8888-4888-8888-888888888888` |

Control versions are intentionally omitted. Sign-off resolves the current version from the selected project's references.
