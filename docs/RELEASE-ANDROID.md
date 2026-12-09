# Releasing Wafra on Google Play (Android)

The Android app is `src/Wafra.App` (.NET 10 MAUI Blazor Hybrid), package id **`com.wafra.app`**,
min SDK **24** (Android 7.0), portrait only. Version numbers live in `src/Wafra.App/Wafra.App.csproj`:

| Property | Play meaning | Rule |
|---|---|---|
| `ApplicationDisplayVersion` (e.g. `1.0.0`) | `versionName`, shown to users | Bump for each public release |
| `ApplicationVersion` (e.g. `1`) | `versionCode` | **Must increase on every upload**, even for internal testing |

You can override either at build time: `-p:ApplicationVersion=7 -p:ApplicationDisplayVersion=1.0.3`.

> **Golden rule: the keystore and its passwords never go into the repo, a chat, an email or a doc.**
> `.gitignore` blocks `*.keystore`, `*.jks`, `*.p12`, but the real protection is keeping the file outside the repo folder.

## 0. One-time prerequisites (owner's PC)

- .NET 10 SDK + workload: `dotnet workload install maui-android` (already installed on the dev PC).
- JDK 17 or 21 (the Microsoft OpenJDK installed with Visual Studio is fine; `keytool` comes with it).
- Google Play Console account (already owned).

## 1. Create the upload keystore (once, on the owner's machine)

Play App Signing is used: Google holds the real *app signing key*; you only keep an **upload key**.
If the upload key is ever lost, Google support can reset it, so this is recoverable, but keep a backup anyway.

```powershell
# Store it OUTSIDE the repository, e.g. in a private folder:
mkdir "$env:USERPROFILE\keys" -Force
keytool -genkeypair -v `
  -keystore "$env:USERPROFILE\keys\wafra-upload.keystore" `
  -alias wafra-upload -keyalg RSA -keysize 2048 -validity 10000
```

`keytool` asks for a store password, a key password (you may press Enter to reuse the store password) and a
name/organization (shown in the certificate only). Then:

1. Save both passwords in a password manager.
2. Back up `wafra-upload.keystore` to a second safe place (encrypted USB / password-manager attachment).
3. Never copy it into `wafra-budget/`.

## 2. Build a signed AAB locally

Pass the passwords through **environment variables** (`env:` prefix) so they do not land in your shell history or in build logs:

```powershell
cd "C:\Users\Admin\Desktop\100$ To 1000$ in 10 days\wafra-budget"
$env:WAFRA_KS_PASS  = Read-Host "Keystore password"  # typed, not saved
$env:WAFRA_KEY_PASS = Read-Host "Key password"

dotnet publish src/Wafra.App/Wafra.App.csproj -f net10.0-android -c Release `
  -p:AndroidPackageFormats=aab `
  -p:AndroidKeyStore=true `
  -p:AndroidSigningKeyStore="$env:USERPROFILE\keys\wafra-upload.keystore" `
  -p:AndroidSigningKeyAlias=wafra-upload `
  -p:AndroidSigningStorePass=env:WAFRA_KS_PASS `
  -p:AndroidSigningKeyPass=env:WAFRA_KEY_PASS `
  -p:ApplicationVersion=2 `
  -o publish/android

Remove-Item Env:WAFRA_KS_PASS, Env:WAFRA_KEY_PASS
```

Output: `publish/android/com.wafra.app-Signed.aab` (upload this to Play). `publish/` is git-ignored.

Optional local sanity check of an APK on a phone (USB debugging on):
`dotnet publish ... -p:AndroidPackageFormats=apk` then `adb install -r publish/android/com.wafra.app-Signed.apk`.

## 3. Play Console: first upload to the Internal testing track

1. **Create app**: name "Wafra | وفرة", default language Arabic (ar) (add English later as a translation), App, Free.
2. **Setup → App integrity → Play App Signing**: keep "Use Google-generated key" (recommended). Your keystore from step 1 becomes the upload key with the first upload.
3. **Testing → Internal testing → Create new release** → upload `com.wafra.app-Signed.aab` → release name `1.0.0 (2)` → notes in AR/EN → **Save → Review → Start rollout**.
4. **Testers**: create an email list (owner + family, up to 100) and share the opt-in link. Internal testing has no review delay.
5. Before **Closed/Open testing or Production**, finish the "App content" tasks below. New personal developer accounts must run a closed test with at least 12 testers for 14 days before applying for production access.

## 4. App content / Data safety form (what to answer)

Wafra keeps **all data on the device** (SQLite in the app's private storage). There is no server, no account, no analytics, no ads, no third-party SDK that collects data.

| Question | Answer |
|---|---|
| Does your app collect or share any of the required user data types? | **No** |
| Is all of the user data collected by your app encrypted in transit? | Not applicable (nothing is transmitted) |
| Do you provide a way for users to request that their data is deleted? | Data never leaves the device; the user deletes it in-app (More → Settings → Reset all) or by uninstalling |
| Ads | **No ads** |
| Target audience | 18+ (finance) |
| Content rating questionnaire | Category "Utility/Productivity", no violence, no user-generated content shared publicly, no gambling → rating "Everyone / 3+" |
| Financial features declaration | "Budgeting / personal finance management" only; no loans offered, no payments processed |
| Privacy policy URL | Required even for no-data apps. Host a short page (for example `https://<your-domain>/wafra/privacy.html`) saying: "Wafra stores your data only on your device. We do not collect, transmit, or share any personal data. Files you export are shared only where you choose." |

Notes:
- "Share with partner" exports a JSON file through the Android share sheet. The **user** chooses where it goes (for example WhatsApp); the app itself transmits nothing, so this is not "data sharing" in Play's definition.
- WhatsApp reminders open a `https://wa.me/...` link in another app; again no data is collected by Wafra.
- `android:allowBackup="true"` lets Android's own device backup (the user's Google account) include the database. That is user-controlled OS backup, not developer collection.

### Ads (free app, AdMob banner): this changes the answers above
Wafra now shows one AdMob banner, so the "No" answers in the table above no longer hold for builds with ads. Before
the first release with ads:
- **App content → Ads:** "Yes, contains ads".
- **Advertising ID:** "Yes", purpose Advertising.
- **Data safety:** device or other IDs (and approximate location) are collected and shared with Google for
  advertising. Financial info, messages and personal info are still not collected.
- The full list and the AdMob setup are in [ADS.md](ADS.md).
- **Release builds:**
  - Pass `-p:AdMobAndroidAppId=… -p:AdMobAndroidBannerId=…` (CI secrets `ADMOB_ANDROID_APP_ID` and
    `ADMOB_ANDROID_BANNER_ID`).
  - If the IDs are missing, the build uses Google's **test** IDs and prints warning `WAFRA_ADS`. Never upload such a
    build.
- **Domain:** publish `app-ads.txt` on the developer website set in the store listing.
- **Privacy policy:** also update it. It must mention the AdMob SDK, the advertising ID, and that no budget data is
  shared.

### v4 changes (notifications, bank SMS)
- The table above holds for a build **without** Firebase. A build with FCM (`google-services.json` present) must
  declare **Device or other IDs → collected, not shared, optional, purpose App functionality**. See
  [NOTIFICATIONS.md](NOTIFICATIONS.md#google-play-data-safety).
- `POST_NOTIFICATIONS` (Android 13+) is declared for reminders. No exact-alarm permission is used.
- The **default** build is the Play build: it has **no SMS permission** (W30), so the commands in this guide produce
  it unchanged. The direct/sideload APK with automatic bank-SMS capture is built with `-p:WafraSms=true`, which adds
  `RECEIVE_SMS`. Upload that variant to Play only after the **Permissions Declaration Form** ("SMS-based money
  management", see [SMS-CAPTURE.md](SMS-CAPTURE.md)) is approved. SMS content is processed on the device only, so
  "Messages" stays not collected. CI builds both variants and asserts their permissions.

## 5. Store listing checklist

- App icon 512×512 PNG: `app/icon-512.png`.
- Feature graphic 1024×500 (teal `#0f766e` background, logo + "وفرة").
- At least 2 phone screenshots (portrait), Arabic first.
- Short description (≤80 chars) and full description in Arabic and English.
- Category: Finance. Contact email.

## 6. Signing in CI (optional, later)

`.github/workflows/dotnet.yml` currently builds a **debug-key signed APK** with no secrets. To make CI produce a Play-ready AAB:

1. On your PC, base64-encode the keystore (output stays outside the repo):
   ```powershell
   [Convert]::ToBase64String([IO.File]::ReadAllBytes("$env:USERPROFILE\keys\wafra-upload.keystore")) | Set-Clipboard
   ```
2. GitHub → repo → **Settings → Secrets and variables → Actions → New repository secret**:
   - `ANDROID_KEYSTORE_BASE64` (paste the clipboard)
   - `ANDROID_KEYSTORE_PASSWORD`
   - `ANDROID_KEY_ALIAS` (`wafra-upload`)
   - `ANDROID_KEY_PASSWORD`
3. Add this job step after "Build APK" in `dotnet.yml` (it runs only on `main` pushes, never on pull requests, and
   the keystore is written to the runner's temp folder and deleted at the end):

```yaml
      - name: Build signed AAB (main only)
        if: github.event_name == 'push' && github.ref == 'refs/heads/main'
        env:
          KS_B64: ${{ secrets.ANDROID_KEYSTORE_BASE64 }}
          KS_PASS: ${{ secrets.ANDROID_KEYSTORE_PASSWORD }}
          KEY_ALIAS: ${{ secrets.ANDROID_KEY_ALIAS }}
          KEY_PASS: ${{ secrets.ANDROID_KEY_PASSWORD }}
        run: |
          echo "$KS_B64" | base64 -d > "$RUNNER_TEMP/upload.keystore"
          dotnet publish src/Wafra.App/Wafra.App.csproj -f net10.0-android -c Release \
            -p:AndroidPackageFormats=aab \
            -p:ApplicationVersion=${{ github.run_number }} \
            -p:AndroidKeyStore=true \
            -p:AndroidSigningKeyStore="$RUNNER_TEMP/upload.keystore" \
            -p:AndroidSigningKeyAlias="$KEY_ALIAS" \
            -p:AndroidSigningStorePass=env:KS_PASS \
            -p:AndroidSigningKeyPass=env:KEY_PASS \
            -p:AndroidSdkDirectory="$ANDROID_HOME" \
            -o artifacts/aab
          rm -f "$RUNNER_TEMP/upload.keystore"

      - name: Upload AAB
        if: github.event_name == 'push' && github.ref == 'refs/heads/main'
        uses: actions/upload-artifact@v4
        with:
          name: wafra-android-aab
          path: artifacts/aab/*-Signed.aab
          retention-days: 30
```

Download the `wafra-android-aab` artifact and upload it to Play Console manually (automated Play uploads need a
Google Cloud service account JSON as one more secret; do that only when releases become frequent).

GitHub masks secret values in logs; still, never `echo` a password variable.
