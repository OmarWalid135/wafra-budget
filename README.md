# Wafra | وفرة: Household Money Manager

**The household money manager that's as quick to use as your phone's calculator.** It is an offline PWA for families in Jordan and the region. When you open it, the Today briefing shows what can be spent safely, which bills and installments are due, and which friends owe you money. You add an expense in 3 taps on a calculator keypad (`2.5+1.25`). The app tracks wallets, gold, property, loans and goals as one net worth figure, and spouses can share one picture. It is Arabic-first (RTL) with English, and the default currency is JOD.

- **Cost:** $0. It is static files only, with no backend, no accounts and no runtime dependencies.
- **Offline-first:** it is an installable PWA, and all data stays on the device in `localStorage`. The home-screen shortcut "Add expense / أضف مصروف" opens straight to the keypad.
- **Free, ad-supported:** every feature is free and unlimited (wallets, goals, recurring items, debts, household members, assets, CSV export). The app shows one Google banner ad at the bottom; there are no in-app purchases. No financial data is ever sent to the ad SDK, and ads stay non-personalized until the user consents (Google UMP).

> Screenshots: _placeholder, add `docs/img/home-ar.png`, `docs/img/quick-add.png`, `docs/img/goals-en.png`._

## Run locally

```bash
cd app
python -m http.server 8080
# open http://localhost:8080
```

Use `http://localhost` and not `file://`. Service workers need a secure context, and localhost counts as one.

## Test

```bash
node tests/core.test.js
```

The tests need no dependencies. CI runs the same command on every push and PR (`.github/workflows/test.yml`).

## Project structure

```
app/                 the deployable app (static files only)
  index.html         UI shell: screens and bottom tab bar
  styles.css         mobile-first, RTL-aware styles
  i18n.js            window.I18N = { en, ar }
  core.js            pure domain logic (UMD, no DOM)
  app.js             UI controller
  sw.js              service worker (cache-first, versioned)
  manifest.webmanifest
  icon.svg, icon-192.png, icon-512.png, apple-touch-icon.png
tests/core.test.js   zero-dependency node tests
tools/gen-pro-code.js  legacy prototype code generator (Pro is retired)
scripts/deploy-aws.ps1 S3 + CloudFront deploy
package.json         dev-only: Capacitor CLI for the Android APK (Node 24+)
capacitor.config.json  com.wafra.app, webDir: app (android/ is generated in CI)
.github/workflows/   test.yml (core tests), android.yml (debug APK artifact)
docs/                PRD, user guide, demo script, deploy, architecture, code review
SPEC.md              product spec (source of truth)
```

## Docs

| Doc | For |
|---|---|
| [SPEC.md](SPEC.md) | The product and API contract (source of truth) |
| [docs/PRD.md](docs/PRD.md) | Problem, persona, stories, metrics, business case |
| [docs/USER-GUIDE.md](docs/USER-GUIDE.md) | End users (Arabic, then English) |
| [docs/DEMO-SCRIPT.md](docs/DEMO-SCRIPT.md) | 3-minute live demo |
| [docs/MOBILE.md](docs/MOBILE.md) | Install on Android (PWA/APK), iOS and the web; store options |
| [docs/DEPLOY-AWS.md](docs/DEPLOY-AWS.md) | Hosting on S3 + CloudFront at $0 |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Modules, data flow, offline strategy |
| [docs/CODE-REVIEW.md](docs/CODE-REVIEW.md) | External review findings log |

## Releasing

1. Bump `CACHE_VERSION` in `app/sw.js` (for example `wafra-v1` to `wafra-v2`). If you skip this, installed users keep the old version.
2. Make sure `node tests/core.test.js` passes.
3. Run `.\scripts\deploy-aws.ps1 -Bucket <bucket> -DistributionId <id>`.
