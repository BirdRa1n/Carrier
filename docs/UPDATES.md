# Updates and releases

How Carrier ships new versions, and how the apps keep themselves up to date.

> **Carrier is in beta.** Every release is published as a GitHub *pre-release*, and the apps follow
> pre-releases. When a stable line starts, the apps will get a channel choice; see
> [Channels](#channels).

## At a glance

| What | Where it is published | How it reaches the user |
|---|---|---|
| **Windows app** | [GitHub Releases](https://github.com/BirdRa1n/Carrier/releases) | The installed app finds, downloads and installs new versions by itself |
| **macOS app** | Same GitHub release (DMG) | Same Velopack feed; the app finds, downloads and installs new versions by itself |
| **Android app** *(planned)* | Same GitHub release (APK), and later an app store | To be defined with the Android app |
| **Device firmware** | The project website <!-- TODO: website URL --> | Downloaded and flashed by the user (see [firmware/README.md](../firmware/README.md)) |

One version number is shared by every platform of a release: the tag `v0.2.0-beta.1` holds the
Windows, macOS and Android builds of `0.2.0-beta.1`. Firmware is versioned on its own, because a
device keeps working with several app versions as long as both speak the same protocol version
(`protocol/PROTOCOL.md`).

## How the Windows app updates itself

The app uses [Velopack](https://velopack.io) (MIT), a .NET installer and update framework that
reads its feed straight from GitHub Releases.

```mermaid
sequenceDiagram
    participant App as Carrier (installed)
    participant GH as GitHub Releases
    App->>GH: 20 s after start, then every 6 h: releases.win-x64.json
    GH-->>App: newest version and its packages
    App->>GH: download the delta package (or the full one)
    Note over App: staged in %LOCALAPPDATA%\CarrierMessenger\packages
    App-->>App: banner "Atualização pronta" + "Reiniciar e atualizar"
    alt user clicks "Reiniciar e atualizar"
        App->>App: close, apply, reopen with the same arguments
    else user keeps working
        App->>App: applied automatically the next time Carrier starts
    end
```

1. **Check.** 20 seconds after start, and then every 6 hours, the app reads
   `releases.win-<arch>.json` from the newest GitHub release, including pre-releases.
2. **Download.** When a newer version exists, it downloads it in the background. Velopack prefers
   **delta packages**, which only carry the files that changed: a typical update is a few hundred
   KB instead of the full ~110 MB package.
3. **Stage.** The package is verified (SHA-256) and staged. A banner at the top of the window says
   that the version is ready, with a **Reiniciar e atualizar** (*Restart and update*) button, and
   **Configurações → Atualizações** shows the same state.
4. **Install.** The update is applied when the user restarts from the banner, or automatically
   the next time Carrier opens. Nothing restarts the app on its own, because a photo may be
   halfway through a multi-minute radio transfer.

**No internet is normal.** Carrier is an internet-free messenger, so a failed check is silent: the
Settings card says the check could not be done and the app tries again later.

**Settings.** *Atualizar automaticamente* (on by default) controls the background check and
download. With it off, *Procurar atualizações* (*Check for updates*) still works on demand.

**Development builds** (run from `bin\` or with `dotnet run`) are not installed copies, so the
updater stays off and the Settings card says so.

### Install location and user data

| Path | Contents | On uninstall |
|---|---|---|
| `%LOCALAPPDATA%\CarrierMessenger\` | The app itself (`current\`), `Update.exe`, staged packages | Removed |
| `%LOCALAPPDATA%\Carrier\` | Keys, chats, photos and settings ([apps/windows/README.md](../apps/windows/README.md#app-data-and-profiles)) | **Kept** |

The Velopack package id is `CarrierMessenger`, not `Carrier`, on purpose: Velopack installs to
`%LOCALAPPDATA%\<packId>` and deletes that folder on uninstall, and the user's identity must never
go with it.

The installer is per-user and needs no administrator rights. It creates Start menu and desktop
shortcuts.

## How the macOS app updates itself

The macOS app reads the same kind of feed, `releases.osx.json`, with a small Swift client
(`apps/apple/Sources/CarrierMac/Services/Updater.swift`, D-020), because Velopack has no Swift SDK.

1. **Check.** 20 seconds after start, and then every 6 hours, it lists the 10 newest GitHub
   releases (pre-releases included) and reads `releases.osx.json` from each.
2. **Download.** When a newer version exists, it downloads that version's **full** package to
   `~/Library/Caches/velopack/CarrierMessenger/packages/` and checks its SHA-256.
3. **Stage.** A banner **Atualização pronta** (*Update ready*) appears above the conversation, with
   **Reiniciar e atualizar** (*Restart and update*), **Novidades** (*What's new*) and **Depois**
   (*Later*). **Ajustes → Atualizações** (*Settings → Updates*) shows the same state, the
   **Atualizar automaticamente** switch and **Procurar atualizações** (*Check for updates*), which
   is also in the Carrier menu.
4. **Install.** The app runs `UpdateMac apply`, which waits for Carrier to exit, swaps the bundle
   atomically and, from the banner, reopens it. If the user just quits, the update is installed
   without reopening. Nothing restarts the app on its own.

Copies run from `swift run`, Xcode or `make-app.sh` alone have no `UpdateMac`, so the updater stays
off and Settings says so. Only a copy packed by `pack.sh` (the DMG or the zip) updates itself.

**First launch.** The app is signed ad hoc and not notarized while it is in development (D-020).
macOS blocks the first launch; open **System Settings → Privacy & Security** and choose **Open
Anyway**. Updates do not ask again.

Data stays in `~/Library/Application Support/Carrier` and the keys in the Keychain; updating or
deleting the app does not touch them.

## Release assets

`vpk` (the Velopack CLI) produces these files for each Windows architecture:

| File | Purpose |
|---|---|
| `CarrierMessenger-win-x64-Setup.exe` | Installer for new users (one per architecture) |
| `CarrierMessenger-win-x64-Portable.zip` | Portable copy, runs without installing (does not self-update) |
| `CarrierMessenger-<version>-win-x64-full.nupkg` | Full update package |
| `CarrierMessenger-<version>-win-x64-delta.nupkg` | Delta from the previous release |
| `releases.win-x64.json`, `assets.win-x64.json`, `RELEASES-win-x64` | The update feed the installed app reads |

Replace `x64` with `arm64` for Windows on Arm. The channel names (`win-x64`, `win-arm64`) keep each
architecture on its own feed, so an x64 install never downloads an Arm package. The Android
build will add its own files to the same release.

The macOS build adds, in the `osx` channel (one universal package for Apple silicon and Intel):

| File | Purpose |
|---|---|
| `Carrier-<version>-macOS.dmg` | Disk image for new users: drag Carrier to Applications |
| `CarrierMessenger-osx-Portable.zip` | The same app as a zip |
| `CarrierMessenger-<version>-osx-full.nupkg` | Full update package (the one the app downloads) |
| `CarrierMessenger-<version>-osx-delta.nupkg` | Delta from the previous release (not used by the macOS app yet) |
| `releases.osx.json`, `assets.osx.json` | The update feed the installed app reads |

## Publishing a release

1. Make sure `main` builds and the tests pass. The version comes from the tag, so no file needs a
   version bump.
2. Write the release notes **in English** in `docs/release-notes/<tag>.md` (see
   [the template](release-notes/README.md)) and commit them. The workflow fails without them.
3. Tag and push:

   ```powershell
   git tag v0.2.0-beta.1
   ```

   ```powershell
   git push origin v0.2.0-beta.1
   ```

4. The [Release workflow](../.github/workflows/release.yml) then:
   - creates the GitHub release (a pre-release when the tag has a suffix such as `-beta.1`), with
     your notes followed by GitHub's generated list of changes;
   - on macOS: runs the tests on an Intel runner too, then builds the universal app, packs it with
     `apps/apple/build/pack.sh` and uploads the feed, packages and DMG;
   - for each of `x64` and `arm64`: runs the tests, downloads the previous release so it can build a
     delta, runs [`apps/windows/build/pack.ps1`](../apps/windows/build/pack.ps1) and uploads the
     result with `vpk upload github --merge`.
5. **One platform only.** The apps are released on their own schedules, so a release may carry
   only some platforms. Do not push the tag; run the workflow by hand instead, and it creates the
   tag on the branch's head:

   ```bash
   gh workflow run release.yml --ref main -f tag=v0.2.0-beta.4 -f platforms=macos
   ```

   `platforms` is `all`, `macos` or `windows`. Running it again for an existing tag builds that
   tag's commit and adds the other platform's assets to the same release. Both updaters skip a
   release that has no feed for their platform, so a macOS-only release leaves Windows on its
   current version.
6. Edit the release notes on GitHub if needed (in English). The app's **Novidades** (*What's new*) link opens
   the release page of the installed or available version.

Version numbers follow [SemVer 2](https://semver.org): `MAJOR.MINOR.PATCH[-beta.N]`. Never reuse or
move a tag once it is published: installed apps may already have downloaded it.

### Building a release locally

```powershell
dotnet tool install -g vpk --version 1.2.161
```

```powershell
./apps/windows/build/pack.ps1 -Version 0.2.0-beta.1 -Arch x64
```

The output goes to `apps/windows/artifacts/releases/` (ignored by git).

### Building a macOS release locally

```sh
dotnet tool install -g vpk --version 1.2.161
```

```sh
apps/apple/build/pack.sh 0.2.0-beta.1
```

The output (feed, packages, zip and DMG) goes to `apps/apple/.build/releases/` (ignored by git).

### Testing the updater without publishing

The `CARRIER_UPDATE_URL` environment variable points an installed app at another feed: a local
folder or an `http(s)` URL that contains `releases.win-<arch>.json`.

1. Pack version A into a folder and install it with its `Setup.exe`.
2. Pack version B into the same folder (this also builds the A → B delta).
3. Start the installed app with the variable set, preferably on a throwaway profile:

   ```powershell
   $env:CARRIER_UPDATE_URL = "$PWD\apps\windows\artifacts\releases"; & "$env:LOCALAPPDATA\CarrierMessenger\Carrier.exe" --profile updtest
   ```

4. Within about 20 seconds the banner appears. Restart from it, or close and reopen the app, and
   **Configurações → Sobre** shows version B.
5. Uninstall with `& "$env:LOCALAPPDATA\CarrierMessenger\Update.exe" --uninstall`.

Velopack writes its log to `%LOCALAPPDATA%\velopack\velopack_CarrierMessenger.log`.

On macOS the same variable works: pack version A, copy its app from the zip to a folder, pack
version B into the same output folder, then run
`CARRIER_UPDATE_URL="$PWD/apps/apple/.build/releases" /path/to/Carrier.app/Contents/MacOS/Carrier`.

## Channels

Today there is one channel per architecture, and it follows pre-releases (`beta`). When the first
stable version ships, the plan is:

- stable tags (`v1.0.0`) become normal releases, and pre-release tags stay pre-releases;
- Settings gets a choice between **Estável** (*Stable*) and **Beta**, and the app passes
  `prerelease: false` to the GitHub source when the user picks Stable.

## Security notes

- Packages are downloaded over HTTPS from GitHub, and Velopack checks each package's SHA-256
  against the feed before applying it.
- The installers and binaries are **not code-signed yet**, so Windows SmartScreen warns on the
  first install, and macOS asks to allow the app once in Privacy & Security. Signing (for example with Azure Trusted Signing, which `vpk pack` supports) is
  planned before the stable release.
- The updater only reads the public release feed and downloads packages from it. It sends nothing
  about the user, and never touches keys or messages. See also [SECURITY.md](SECURITY.md).
