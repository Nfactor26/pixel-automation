# Verify stock search

<!-- pixel-spec v1 case verify-stock-search -->

Fixture: Stock Search (`stock-search`, illustrative native ID: `11111111-1111-4111-8111-111111111111`)

Data source: Stock Search Rows (`22222222-2222-4222-8222-222222222222`)

## Steps

1. Enter the row's `Ticker` in the stock search box.
2. Submit the search.
3. Check that the ticker displayed in the first result equals the row's `Ticker`.
4. Open the first result.

## Agent step map

Fingerprints are SHA-256 of the exact step text plus the `case` scope. Numbers are display hints only.

| Step key | Source | Fingerprint |
| --- | --- | --- |
| enter-ticker | case, step 1 | `sha256:f2531335b4eb6d515a6203fcf2bfdad81b46394ccc977abc7908354e5884e9c8` |
| submit-search | case, step 2 | `sha256:4528a2b12b3949e152f4105dada898966502c3b43cb85193e85c1e5d33a18874` |
| check-ticker | case, step 3 | `sha256:e66478636d809824eb26f36ff9f50870889be57c504caec9db3f20e6c6565a8b` |
| open-result | case, step 4 | `sha256:180b9a3d989e3ad1201fde4890adc69cc2f02179f55f3dcb00e14ad62950835c` |

## Review details

| Step key | Observe | Compare | Expected |
| --- | --- | --- | --- |
| check-ticker | Text of `first-result-ticker` | equals | Row field `Ticker` |

The check remains between `submit-search` and `open-result`, matching the QA-authored execution order. The row-field expectation is not a literal string.

## Controls and prefabs

### Application: Stock Portal

Application ID: `33333333-3333-4333-8333-333333333333`

#### Controls

| Logical key | Label | Used by step keys | Native control ID |
| --- | --- | --- | --- |
| stock-search-box | Stock search box | enter-ticker | `44444444-4444-4444-8444-444444444444` |
| submit-button | Search button | submit-search | `55555555-5555-4555-8555-555555555555` |
| first-result-ticker | Ticker in the first result | check-ticker | `66666666-6666-4666-8666-666666666666` |
| first-result-link | First result link | open-result | `77777777-7777-4777-8777-777777777777` |

Control versions are intentionally omitted. Sign-off resolves each control's version from the selected project's references.
