# Look airy – before and after (Matgate 0.78.0, 13.12.2026)

The web app in MatUi's look `airy` (COLOR-12, "Heute++"): the built-in palette *Matgate* carries airy's values, the chrome lies on
the page, cards and tiles on their shadow, fields are filled, the logo is the app icon of the icon system. No control moved,
appeared or went.

- `before/` – Matgate 0.77.0 (dev e271c1a + MatPlatform 2.6.0), `after/` – this change.
- Every picture: `<page>-<desktop|tablet|phone>-<light|dark>.png`; desktop 1440×900, tablet 820×1180, phone 390×844 (touch).
- `compare-*.png`: before | after side by side for one width and scheme.

Taken against a Matgate run natively with an empty data directory and six invented connections (no session opened), with
Playwright's own headless shell.
