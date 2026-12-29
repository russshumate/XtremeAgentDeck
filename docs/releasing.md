# Release builds

`.github/workflows/release.yml` makes Release builds of the app for every platform, and of the Hub, and keeps them as workflow artifacts for 30 days. It runs only when started by hand: **Actions > Release builds > Run workflow**, with an optional version (such as `1.0.0`) stamped on the builds. It never makes a GitHub release, pushes a tag or publishes to a store; attaching the artifacts to a release is a separate, deliberate step.

The tests run first; each platform builds only if they pass.

| Artifact | What it is | Signed when |
|---|---|---|
| `XtremeAgentDeck-win-x64`, `-win-arm64` | The app and the Hub, self-contained, in a folder (`XtremeAgentDeck.exe`, `XtremeAgentDeck.Hub.exe`) | `WINDOWS_CERTIFICATE` is set |
| `XtremeAgentDeck-linux-x64`, `-linux-arm64` | The app and the Hub, self-contained, as a `.tar.gz` (run `./XtremeAgentDeck`) | Linux builds aren't signed |
| `XtremeAgentDeck-osx-arm64`, `-osx-x64` | `XtremeAgentDeck.app` zipped, and the Hub as a `.tar.gz` | `MACOS_CERTIFICATE` and `MACOS_SIGNING_IDENTITY` are set |
| `XtremeAgentDeck-android` | An `.apk` to install directly and an `.aab` for Google Play | `ANDROID_KEYSTORE` is set (otherwise the SDK's debug key) |
| `XtremeAgentDeck-ios-simulator` | The app for the iOS simulator | Simulator builds need no signing |
| `XtremeAgentDeck-web` | The WebAssembly site, ready to serve from the root of a web server | Not applicable |

The web companion for GitHub Pages is built by its own workflow, `pages.yml` (see [Hosting the web companion](hosting.md)).

## Secrets for signing

All are optional. Set them under **Settings > Secrets and variables > Actions**. Certificates and key stores go in as base64 (`base64 -i file` on macOS, `[Convert]::ToBase64String([IO.File]::ReadAllBytes("file"))` in PowerShell).

| Secret | What |
|---|---|
| `WINDOWS_CERTIFICATE` | A code-signing certificate (`.pfx`), base64 |
| `WINDOWS_CERTIFICATE_PASSWORD` | Its password |
| `MACOS_CERTIFICATE` | A Developer ID Application certificate (`.p12`), base64 |
| `MACOS_CERTIFICATE_PASSWORD` | Its password |
| `MACOS_SIGNING_IDENTITY` | The identity's name, such as `Developer ID Application: Your Name (TEAMID)` |
| `ANDROID_KEYSTORE` | An upload or release key store (`.keystore` or `.jks`), base64 |
| `ANDROID_KEYSTORE_PASSWORD` | Its password (used for the key as well) |
| `ANDROID_KEY_ALIAS` | The key's alias in it |

## Not covered yet

- **A signed iOS app (`.ipa`)** needs an Apple Developer account, a distribution certificate and a provisioning profile for the app's identifier (`io.github.russshumate.agentdeck`). Once those exist, the iOS job can publish for `ios-arm64` with `-p:CodesignKey` and `-p:CodesignProvision`, like the macOS job.
- **macOS notarization** (so Gatekeeper opens the app without a warning) needs an App Store Connect API key or app-specific password; Uno Platform's `-p:PackageFormat=dmg` with `-p:UnoMacOSNotarizeKeychainProfile` does it once that is set up.
- **Other installers**: the Windows installer, with updates from GitHub releases, has its own workflow, `windows-installer.yml` (see [Make a release](../README.md#make-a-release)). MSIX for Windows and a snap for Linux are possible with `-p:PackageFormat=msix` and `-p:PackageFormat=snap` (each needs its own signing or tooling); the builds above are plain folders and archives.

## Building one locally

```shell
# Windows, self-contained
dotnet publish XtremeAgentDeck/XtremeAgentDeck.csproj -c Release -f net10.0-desktop -p:AppTargets=net10.0-desktop -r win-x64 --self-contained -o out/win-x64

# Android
dotnet publish XtremeAgentDeck/XtremeAgentDeck.csproj -c Release -f net10.0-android -p:AppTargets=net10.0-android -o out/android
```
