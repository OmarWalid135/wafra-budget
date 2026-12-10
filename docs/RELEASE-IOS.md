# Releasing Wafra on the App Store (iOS)

The iOS app is `src/Wafra.App` (.NET 10 MAUI Blazor Hybrid), bundle id **`com.firstsolution.wafra`**, display name
**Wafra**, iOS **15.0+**, **iPhone only** (`UIDeviceFamily` 1; iPads run it in compatibility mode), portrait only. Version numbers come from
`src/Wafra.App/Wafra.App.csproj`: `ApplicationDisplayVersion` → `CFBundleShortVersionString` (1.0.0),
`ApplicationVersion` → `CFBundleVersion` (**must increase on every upload**).

iOS builds **only run on a Mac**. Everything below happens on the owner's Mac. No certificate, `.p12`,
or `.mobileprovision` ever goes into the repo (`.gitignore` blocks them).

## 0. One-time Mac setup

1. **Xcode**: install the Xcode version required by the installed .NET iOS workload from the Mac App Store
   (for .NET 10 / iOS 26 SDK this is Xcode 26.x). Open it once, accept the license, let it install components:
   ```bash
   sudo xcode-select -s /Applications/Xcode.app
   xcodebuild -runFirstLaunch
   ```
2. **.NET 10 SDK**: install from https://dotnet.microsoft.com/download (macOS Arm64 installer), then:
   ```bash
   dotnet --version            # 10.0.x
   sudo dotnet workload install maui ios maccatalyst
   ```
3. **Apple account in Xcode**: Xcode → Settings → Accounts → **+** → Apple ID (the Apple Developer account).
   Select the team → **Manage Certificates… → + → Apple Distribution**. This creates the distribution
   certificate and stores its private key in the Mac's Keychain (back it up: Keychain Access → export as
   `.p12` to a safe place **outside** the repo).
4. Clone the repo on the Mac and check it builds for the simulator:
   ```bash
   dotnet build src/Wafra.App -f net10.0-ios
   ```

## 1. App ID and App Store Connect record (once)

1. https://developer.apple.com/account → Certificates, IDs & Profiles → **Identifiers → +** → App IDs → App →
   Bundle ID **explicit** `com.firstsolution.wafra`, description "Wafra". No extra capabilities are needed.
2. https://appstoreconnect.apple.com → **Apps → + → New App**: platform iOS, name "Wafra | وفرة" (or "Wafra - وفرة"
   if the `|` is rejected), primary language Arabic, bundle id `com.firstsolution.wafra`, SKU `wafra-ios`.

## 2. Provisioning: "automatic" from the command line

`dotnet` cannot click Xcode's "Automatically manage signing" box, but it gets the same result:

- **Easiest (recommended):** in Xcode → Settings → Accounts → select team → **Download Manual Profiles**,
  and create an **App Store** provisioning profile for `com.firstsolution.wafra` once at
  developer.apple.com → Profiles → **+** → *App Store Connect* → App ID `com.firstsolution.wafra` → your Apple Distribution
  certificate → name it `Wafra App Store`. Xcode downloads it to `~/Library/Developer/Xcode/UserData/Provisioning Profiles`.
- The .NET iOS build then **automatically picks** the matching identity and profile: the csproj sets
  `CodesignKey=Apple Distribution` for Release iOS builds, and the build selects the profile whose App ID matches
  `com.firstsolution.wafra`. To be explicit you can add `-p:CodesignProvision="Wafra App Store"`.

## 3. Build the IPA

```bash
cd wafra-budget
dotnet publish src/Wafra.App/Wafra.App.csproj -f net10.0-ios -c Release \
  -p:RuntimeIdentifier=ios-arm64 \
  -p:ArchiveOnBuild=true \
  -p:ApplicationVersion=2 \
  -o publish/ios
```

- Output: `publish/ios/Wafra.App.ipa` (plus an `.xcarchive` visible in Xcode → Window → Organizer,
  because of `ArchiveOnBuild`).
- If signing fails with "No valid iOS code signing keys found": the Apple Distribution certificate is not in the
  login keychain (step 0.3), or the profile was not downloaded (step 2).
- Bump `-p:ApplicationVersion` (CFBundleVersion) for every upload, e.g. 2, 3, 4 …

## 4. Upload: Transporter or Xcode Organizer

- **Transporter** (free, Mac App Store): sign in with the Apple ID → drag `Wafra.App.ipa` → **Deliver**.
- or **Xcode → Window → Organizer → Archives** → select the archive → **Distribute App → App Store Connect → Upload**.
- or CLI: `xcrun altool --upload-app -f publish/ios/Wafra.App.ipa -t ios --apiKey <KEY_ID> --apiIssuer <ISSUER_ID>`
  (App Store Connect API key `.p8` stays in `~/.appstoreconnect/private_keys/`, never in the repo).

Processing takes 5–30 minutes. Info.plist already declares `ITSAppUsesNonExemptEncryption = false`, so no export
compliance question appears.

## 5. TestFlight

1. App Store Connect → the app → **TestFlight**. The build appears after processing.
2. **Internal testing**: add up to 100 App Store Connect users (owner, family) → they install the **TestFlight** app
   and get the build immediately (no review).
3. **External testing** (up to 10,000 by email or public link): needs a short Beta App Review (~1 day).
   Fill "What to test" in Arabic and English.

## 6. App Privacy ("nutrition label")

Every App Store build contains the Google Mobile Ads SDK and UMP, so **"Data Not Collected" is wrong**. Fill App Store
Connect → **App Privacy** from the single authoritative table in [ADS.md → Store disclosures](ADS.md#store-disclosures-authoritative) (checked against the SDKs'
`PrivacyInfo.xcprivacy` files). It covers Device ID (used for tracking, because ATT is requested), Advertising Data,
Product Interaction, Coarse Location and Diagnostics, plus the extra App Functionality purpose for builds with
Firebase. Financial info and everything from the ledger stays not collected.

Still true and worth knowing:
- Budget data is stored locally in SQLite (`FileSystem.AppDataDirectory/wafra.db3`); there is no server or account.
  Exports go through the iOS share sheet to a destination the **user** picks.
- `Platforms/iOS/Resources/PrivacyInfo.xcprivacy` covers Wafra's own code (no tracking, no collected types, the
  required-reason APIs used by .NET). The SDKs ship their own manifests, merged into Xcode's privacy report.
- Firebase builds (`Platforms/iOS/GoogleService-Info.plist` present) also need Push Notifications enabled on the App
  ID and the APNs key in Firebase ([NOTIFICATIONS.md](NOTIFICATIONS.md)). Bank SMS via Shortcuts stays on the device
  ([SMS-CAPTURE.md](SMS-CAPTURE.md)).
- Build with `-c Release -p:WafraPublicRelease=true -p:AdMobIosAppId=… -p:AdMobIosBannerId=…`. With
  `WafraPublicRelease` a missing or malformed ID fails the build (`WAFRA_ADS`) instead of silently using Google's
  test pair.

A **Privacy Policy URL** is still mandatory: use the same page as for Google Play
(for example `https://<your-domain>/wafra/privacy.html`), with the text of [PRIVACY.md](PRIVACY.md).

## 7. Submit for review

App Store tab → version 1.0.0 → screenshots (6.9" iPhone in `store/ios/screenshots`; no iPad set, the app is iPhone-only),
description/keywords in Arabic and English, category **Finance**, age rating 4+, select the TestFlight build →
**Add for Review → Submit**.

Review tips for a finance app: say in the review notes that the app is a personal budget tracker, has no login, no
real-money transactions, and that "Wafra Pro" unlock codes are not sold in-app (if any digital unlock is sold
inside the iOS app, Apple requires In-App Purchase; do not show the CliQ/cash Pro flow on iOS without discussing it first).

## Remote build from Windows (how build 1 shipped, 2026-12-10)

The owner's Mac Mini (`macmini@<LAN IP>`, Remote Login on, Xcode signed in to team QSSR7224M9) builds from Windows:

1. The Mac's .NET SDK band and iOS workload must equal the PC's (`dotnet workload list`; PC 10.0.401 means the Mac needs
   SDK 10.0.401 + `sudo dotnet workload install ios maccatalyst maui --version 10.0.401`). If `dotnet-install.sh`
   overwrites `/usr/local/share/dotnet/dotnet` and it then dies with exit 137, re-copy it (`cp dotnet x && mv x dotnet`).
2. Build from a path **without `$` or spaces** (this repo's folder breaks the remote app-bundle path), e.g. a worktree
   `git worktree add --detach C:/w/wafra HEAD`, then in it (no `-o`):
   ```
   dotnet publish src/Wafra.App/Wafra.App.csproj -f net10.0-ios -c Release -p:RuntimeIdentifier=ios-arm64
     -p:ArchiveOnBuild=true -p:ApplicationVersion=<N> -p:ServerAddress=<ip> -p:ServerUser=macmini
     -p:ServerPassword=<pw> -p:CodesignKey="Apple Development"
     -p:CodesignProvision="iOS Team Provisioning Profile: *" -p:ValidateXcodeVersion=false
   ```
   Add `-p:WafraPublicRelease=true -p:AdMobIosAppId=... -p:AdMobIosBannerId=...` once AdMob is reactivated.
3. On the Mac over SSH (after `security unlock-keychain`): `xcodebuild -exportArchive -archivePath <newest
   Wafra.App*.xcarchive> -exportOptionsPlist ~/wafra-export/ExportOptions.plist -exportPath ~/wafra-export/out
   -allowProvisioningUpdates`. ExportOptions: method `app-store-connect`, destination `upload`, signingStyle
   `automatic`, teamID `QSSR7224M9`. Xcode re-signs for distribution and uploads.

From April 2027 uploads need the iOS 27 SDK (Xcode 27 + a matching .NET iOS workload).

## Summary of what only the owner can do (on the Mac)

1. Install Xcode + .NET 10 + `maui ios maccatalyst` workloads.
2. Sign in to Xcode with the Apple Developer account, create the Apple Distribution certificate.
3. Register `com.firstsolution.wafra`, create the App Store profile and the App Store Connect app record.
4. Run the `dotnet publish` above, upload with Transporter, test via TestFlight, fill App Privacy, submit.
