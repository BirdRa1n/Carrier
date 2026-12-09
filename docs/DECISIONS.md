# Decision log

Architecture decisions, in order. To change one, add a new entry that supersedes it; do not delete
or rewrite the old ones.

---

## D-001 · Native apps, one per platform
**Date:** 2026-12-08 · **Status:** accepted

Each platform gets its own native app: Windows in WinUI 3/C#, Android in Kotlin/Compose and
Apple in Swift/SwiftUI.

- **Alternatives considered:** Tauri 2 (Rust + web) and Flutter, with a single codebase.
- **Reason:** native look and integration (BLE, secure storage, notifications).
- **Consequence:** the protocol, the cryptography and the fragmentation will be implemented three
  times. This is mitigated by D-005.

## D-002 · Windows: WinUI 3 (Windows App SDK) + C# / .NET 10
**Date:** 2026-12-08 · **Status:** accepted

| Need | Solution |
|---|---|
| USB serial and Bluetooth SPP | `System.IO.Ports.SerialPort` (SPP shows up as a COM port) |
| BLE | `Windows.Devices.Bluetooth` (WinRT) |
| Cryptography | NSec (libsodium) |
| Local database | `Microsoft.Data.Sqlite` |
| Keys | DPAPI / Windows Credential Manager |

WPF was considered and passed over: WinUI 3 provides Mica and Fluent out of the box. Accepted
limitation: WinUI 3 has no visual designer, only XAML with Hot Reload.

## D-003 · Fluent look by default, with switchable themes (Windows only)
**Date:** 2026-12-08 · **Status:** accepted

The default theme is **Fluent**. In the Settings screen, the user can switch to **Rádio** or
**Mesh**. All three themes work in **light and dark** mode (System, Light or Dark). The details are
in [design/THEMES.md](design/THEMES.md).

Theme switching exists only in the Windows app. The mobile apps follow each system's native look.

## D-004 · The device is a "modem + relay"; cryptography stays in the app
**Date:** 2026-12-08 · **Status:** accepted

The device stores no keys and reads only the cleartext header. The mesh runs in the firmware, so
it works with no app connected. Details in [ARCHITECTURE.md](ARCHITECTURE.md).

## D-005 · Specification + test vectors as the contract between platforms
**Date:** 2026-12-08 · **Status:** accepted

`protocol/PROTOCOL.md` is the source of truth, and `protocol/test-vectors/` holds the cases that
every app and the firmware must pass. Every protocol change updates both in the same commit.

- **Deferred alternative:** a single Rust core with bindings (UniFFI) for C#, Kotlin and Swift.
  Reconsider if the shared logic grows a lot.

## D-006 · Cryptography: libsodium and standard primitives
**Date:** 2026-12-08 · **Status:** accepted (v0)

The primitives are X25519, Ed25519, HKDF-SHA256, ChaCha20-Poly1305 (IETF) and SHA-256/512.
**No home-made cryptography.** The per-platform libraries are NSec (C#), Lazysodium (Kotlin) and
CryptoKit (Swift). v0 limitation: there is no *forward secrecy*. See [SECURITY.md](SECURITY.md).

## D-007 · Firmware: PlatformIO + Arduino + RadioLib
**Date:** 2026-12-08 · **Status:** accepted

- **PlatformIO** handles the build, several boards in a single project, unit tests on the PC
  (`pio test -e native`), the CLI and continuous integration. It is the professional standard for
  projects with more than one board.
- On the ESP32, the **pioarduino** platform, a community fork with Arduino core 3.x, because the
  official PlatformIO platform stopped at core 2.x.
- **RadioLib** is more complete and better maintained than Sandeep Mistry's "LoRa" library. It
  supports the SX127x as well as newer radios (SX126x) for the future.
- **Alternative:** plain ESP-IDF. It is the most "professional" option on the ESP32, but it does
  not cover the ESP8266. Reconsider if the ESP8266 is dropped from the project.
- **Note:** the ESP8266 has no Bluetooth, so it only does serial. For new devices, prefer the ESP32.

## D-008 · App ⇄ device link over serial/BLE (not Wi-Fi)
**Date:** 2026-12-08 · **Status:** accepted

Replaces the initial idea of having the ESP serve a web page over Wi-Fi. Serial and BLE allow a
truly native app, keep the keys in the app and save power.

## D-009 · Documentation in Portuguese; code in English
**Date:** 2026-12-08 · **Status:** accepted · *superseded by D-017*

Documents, high-level comments and UI text are in pt-BR. Identifiers, code file names and commit
messages are in English.

## D-010 · Windows app without MSIX packaging, for now
**Date:** 2026-12-08 · **Status:** accepted

The app runs as a plain executable (`WindowsPackageType=None`, self-contained Windows App SDK).
This makes it possible to build and run with just the .NET SDK, with no certificate and no
installation. The TFM is `net10.0-windows10.0.26100.0`, required by CommunityToolkit.WinUI, but
the minimum remains Windows 10 19041. Reconsider MSIX once there is distribution (store, automatic
updates).

## D-011 · JSON history and profiles in the Windows app (v0)
**Date:** 2026-12-08 · **Status:** accepted

Contacts and messages are kept in `chats.json`, rewritten on every change, until `Carrier.Storage`
with SQLite exists; with few conversations this is enough and avoids a dependency for now. The
identity is kept in `identity.json`, protected with DPAPI, and not in Credential Manager, which
limits the size and complicates backups. The `--profile <name>` option keeps each instance's data
separate, to test two identities with two boards on the same PC.
- **Reconsider** when the history grows beyond a few thousand messages or when images arrive.

## D-012 · Serial reads on a dedicated thread
**Date:** 2026-12-08 · **Status:** accepted

`SerialStream.ReadAsync` does not work with the CH340 driver (every read comes back aborted), so
`SerialPortLink` reads with blocking calls on its own thread and hands the bytes over through a
channel. This applies to every adapter, so there is only one code path.

## D-013 · Retransmission after a lost ACK: the device delivers duplicates to the app
**Date:** 2026-12-08 · **Status:** accepted

With the deduplication of §4.3, the destination device discarded retransmitted fragments when the
ACK was lost. As a result the app never re-acknowledged, and the sender ended up with "no
confirmation". Now a duplicate addressed to the connected user is delivered to the app (and never
relayed). The app already ignores duplicates when displaying, and limits repeated ACKs to one per
message per airtime of a 255-byte packet + 1 s.
- **Rejected alternatives:** a `retry` field in the header (changes the packet format and the
  nonce) and a re-acknowledgement request (one more packet type for the same effect).
- **Cost:** copies that arrive over several paths also go up the serial link; with messages of up
  to 255 bytes and few hops, this is negligible.

## D-014 · Photos: small JPEG, re-encoded in the app, with a cost confirmation
**Date:** 2026-12-08 · **Status:** accepted

Windows shrinks the photo with the Windows Imaging Component, trying from largest to smallest: a
side of 192, 160, 128 and 96 px, with JPEG quality from 60% down to 20%. It uses the first result
of at most 3 KB (about 14 packets, around 18 s of airtime at SF9). It always sends JPEG, because
Windows cannot encode WebP without extensions and every app can display JPEG. Before sending, a
dialog shows the preview, the size, the packets and the seconds of airtime, since a photo occupies
the channel of every node nearby.
- **Rejected alternatives:** sending the original file (tens of KB, minutes of airtime and exposed
  metadata) and WebP (better compression, but no native encoder on Windows).

## D-015 · HD photos (proposal): AVIF, a guaranteed preview and an HD layer with a fountain code
**Date:** 2026-12-08 · **Status:** proposal (prototype in `tools/image-lab`, nothing in the app yet)

The prototype compared JPEG, JPEG 2000, JPEG XL and AVIF at the same number of bytes for each mode
and measured quality with SSIMULACRA2 (average of 4 images):

| Format | Guaranteed (3 KB, 320 px) | HD 720p (17 KB) | Full HD (31 KB) |
|---|---|---|---|
| JPEG | 37 | −5 | −10 |
| JPEG 2000 | 49 | 46 | 44 |
| JPEG XL | 46 | 51 | 49 |
| **AVIF** | **57** | **62** | **63** |

- **Format:** AVIF (libavif with dav1d for decoding, BSD licences), instead of the JPEG XL that had
  been considered earlier. At these sizes AVIF wins by 11 to 13 points. JPEG is not usable for HD.
- **Transport:** a ~2 KB preview with 50% repair symbols goes first. Then comes the HD layer as a
  single block with a fountain code (RaptorQ) and 25% repair, with no per-packet ACK. At the end,
  the destination asks for all the missing symbols at once (NACK), and any new symbol will do.
  - At 20% loss, the preview arrives 94% of the time and the HD layer completes without a request
    85% of the time.
  - At 30% loss, the HD layer costs ~160 packets, against 208 packets and 5 ACK rounds with
    today's scheme.
- **Cost of the preview:** ~10% of the airtime, and the HD score drops from 63 to 54.
- **Rejected alternatives:**
  - Splitting the HD layer into stripes, each with its own repair: small blocks need more headroom,
    and the score dropped.
  - One FEC block with no request at the end: fails 99% of the time at 30% loss.
  - Truncated progressive JPEG XL: the available libjxl cannot decode a cut file, and AVIF won
    anyway.
- **Before implementing:**
  - Repeat the test with camera photos, which compress worse.
  - Define the STREAM packet type and the NACK in `protocol/PROTOCOL.md`.
  - Measure real burst loss on the boards.

## D-016 · STREAM: Cauchy Reed-Solomon, bursts with their own `msg_id`, and a count-based NACK
**Date:** 2026-12-08 · **Status:** accepted (specified in `PROTOCOL.md` §5.7; not implemented yet)

Details the transport of D-015.
- **Code:** systematic Reed-Solomon with a Cauchy matrix over GF(2⁸), not RaptorQ. With up to 256
  symbols per layer (~54 KB), it fits the photos of every mode and is optimal: it decodes with
  exactly `K` arbitrary symbols. It is simple to implement identically in C#, Kotlin and Swift, and
  to check with vectors. RaptorQ (RFC 6330) would only pay off with much larger blocks, and there is
  no mature library for .NET.
- **Bursts:** each burst uses a new `msg_id`, and the `frag_idx`/`frag_count` fields number its
  packets. This way the nonce never repeats, and the firmware deduplicates and forwards without
  any change.
- **NACK:** an ACK with `status = 2` carrying only the number of symbols still missing per layer.
  Since any new symbol will do, there is no need to say which ones were lost. For the same reason
  the sending order does not matter, and the interleaving proposed earlier is no longer needed.
- **Rejected alternatives:**
  - RaptorQ: more complex, with no gain at this size.
  - A separate NACK packet type: the ACK already has the `status` field.
  - A 16-bit `esi`: the limit of 256 symbols per layer is enough for the modes.

## D-017 · Documentation in English; UI in Portuguese; code in English
**Date:** 2026-12-08 · **Status:** accepted · *supersedes D-009*

Carrier is a public project in beta, and English documentation reaches far more contributors and
users. From now on:

- **Documentation** (every Markdown file in the repository) is written in **English**.
- **UI text** stays in **Brazilian Portuguese (pt-BR)**. Docs that quote a UI string keep it in
  Portuguese, with an English gloss where it helps (for example "Verificar chave" — *Verify key*).
- **Code, identifiers, code comments and commit messages** stay in **English**.

- **Rejected alternative:** keeping both languages side by side. Two copies drift apart quickly,
  and the protocol specification must have exactly one source of truth.
- **Consequence:** `AGENTS.md` golden rule 7 was updated to match.

## D-018 · App updates with Velopack from GitHub Releases; firmware on the website
**Date:** 2026-12-08 · **Status:** accepted · details in [UPDATES.md](UPDATES.md)

- **Where things are published:** app installers and update packages for every platform go into
  one GitHub release per version (`v0.2.0-beta.1`), marked as a pre-release during the beta.
  Device firmware is published on the project website, because it is flashed by hand and is
  versioned on its own.
- **Updater:** [Velopack](https://velopack.io) (MIT). It reads its feed directly from GitHub
  Releases, downloads delta packages (a few hundred KB instead of ~110 MB), verifies them with
  SHA-256, and applies them on restart or at the next start. The same library covers macOS later.
- **Behaviour:** check 20 s after start and every 6 h, download in the background, then show a
  banner with "Reiniciar e atualizar" (*Restart and update*). The app never restarts on its own,
  because a radio transfer can take minutes. A failed check is silent: no internet is normal.
- **Package id `CarrierMessenger`:** Velopack installs to `%LOCALAPPDATA%\<packId>` and deletes it
  on uninstall, so the id must differ from the data folder `%LOCALAPPDATA%\Carrier`.
- **Rejected alternatives:**
  - MSIX with App Installer: needs a signing certificate from day one and a hosted
    `.appinstaller` file, and the app runs unpackaged today.
  - Inno Setup plus a homemade updater: we would have to write download, verification, delta and
    restart logic ourselves.
  - Updating the firmware from the app: the device has no update path over the host link yet;
    this can be revisited with its own decision.

## D-019 · macOS app: SwiftUI, universal binary, macOS 14+, Liquid Glass on macOS 26+
**Date:** 2026-12-08 · **Status:** accepted · design in [design/MACOS.md](design/MACOS.md)

| Need | Solution |
|---|---|
| UI | SwiftUI (`NavigationSplitView`, `.inspector`, `MenuBarExtra`, `Settings` scene) |
| Processors | One universal binary (`arm64` + `x86_64`) |
| Minimum system | macOS 14 Sonoma (Intel Macs from 2018/2019 onwards) |
| Look | Liquid Glass (`glassEffect`) on macOS 26+; translucent materials on macOS 14–15 |
| USB serial | POSIX `termios` on `/dev/cu.*` |
| BLE | CoreBluetooth, GATT service of PROTOCOL.md §3.1 |
| Cryptography | CryptoKit (Curve25519, HKDF-SHA256, SHA-256/512, ChaCha20-Poly1305 IETF) |
| Keys | Keychain (generic password, this device only) |
| Code layout | `apps/apple/` Swift package: `CarrierCore` (no UI, reusable by iOS), `CarrierTransport`, the `Carrier` app |

- **Liquid Glass depends on the system, not the processor.** It appears from macOS 26 Tahoe onwards;
  older systems get the same layout with the classic materials. macOS 26 is the last version for
  Intel Macs, so in practice Apple silicon Macs on current systems get the glass look.
- **CryptoKit instead of libsodium:** D-006 allows CryptoKit, and every primitive Carrier v0 uses
  is in it, so the app has no third-party crypto dependency. Interoperability is proven by the
  shared test vectors (D-005).
- **Layout:** proposal A (native three columns, "Detalhes" inspector) plus a menu bar extra was
  chosen over proposal B (Rádio). There is no theme switcher on macOS (D-003 still applies).
- **Bluetooth:** BLE only. Classic SPP stays reserved: the firmware uses NimBLE, which has no SPP,
  and macOS support for SPP is poor.
- **Build:** SwiftPM, packaged into `Carrier.app` by `apps/apple/build/make-app.sh`, so the app
  builds from the command line without a checked-in Xcode project. The package also opens in Xcode.

## D-020 · macOS releases: Velopack feed, small Swift client, DMG, no signing during development
**Date:** 2026-12-08 · **Status:** accepted · details in [UPDATES.md](UPDATES.md#how-the-macos-app-updates-itself)

- **Same feed as Windows (D-018).** `vpk pack` packs the universal `Carrier.app` into the `osx`
  channel of the same GitHub release: `releases.osx.json`, full and delta `.nupkg`, a portable zip.
  It adds `UpdateMac` (which swaps the bundle atomically) and `sq.version` to the bundle.
- **Client written in Swift.** Velopack has no Swift SDK, and its C library would add a prebuilt
  Rust binary to the package. The app-side work is small, so `Updater.swift` does it: read
  `releases.osx.json` from the latest releases, download the newest **full** package, check its
  SHA-256, and run `UpdateMac apply --waitPid <pid> --package <file>`. Deltas are not used: the
  macOS package is a few MB. The `UpdateMac` command line is pinned by `VPK_VERSION` in the
  workflow; recheck it when upgrading.
- **Behaviour as on Windows:** check 20 s after start and every 6 h, download in the background,
  banner **Atualização pronta** with **Reiniciar e atualizar**. Without a restart, the update is
  installed when the user quits the app (the Velopack SDK on Windows does it at the next start).
- **Distribution:** a drag-to-Applications DMG built from the packed app, so a copy installed from it
  updates itself. No `.pkg` installer (`--noInst`).
- **No code signing or notarization while the app is in development.** The app is signed ad hoc
  (`--signAppIdentity -`). Gatekeeper blocks the first launch; the user allows it once in **System
  Settings → Privacy & Security → Open Anyway**. Updates are downloaded by the app, which does not
  quarantine them, so they open without asking again. Developer ID signing and notarization come
  before the stable release.
- **Rejected:** Sparkle (a second update system, an EdDSA key to manage, and its own appcast to
  host); an App Store release (sandbox restrictions on serial ports, review cycle during the beta).

## D-021 · Voice messages with Codec 2
**Date:** 2026-12-09 · **Status:** accepted · format in [PROTOCOL.md §5.5](../protocol/PROTOCOL.md#55-decrypted-content-of-a-data-message)

- **Codec:** [Codec 2](https://github.com/drowe67/codec2) (LGPL-2.1), the speech codec of digital
  voice radio. At 1200 bit/s, 10 s of voice is 1,505 bytes (7 packets); at 700 bit/s (700C),
  1,005 bytes (5 packets). Voice sounds like a radio, not a phone call, but stays intelligible.
- **Rejected:** Opus (its useful minimum, ~6 kbit/s, makes 10 s about 34 packets and minutes of
  airtime) and a homemade vocoder (golden rule 3 in spirit: use a proven codec).
- **Format:** `content_type = 0x05` with `codec`, `mode` and `frame_count`, sent as ordinary
  fragments with ACK (§5.4, §5.6). It is small enough not to need STREAM.
- **Limits:** mode 1200 and at most 30 s at SF7–SF10; mode 700C and at most 15 s at SF11–SF12.
  Every app decodes both modes. The recording screen shows the length and the packet count.
- **Library in the apps:** only the speech codec part of Codec 2 1.2.0 (no FreeDV modems), built
  from source. In the macOS app it is the `CCodec2` C target, vendored by
  `apps/apple/Sources/CCodec2/vendor.py`, which also writes the codebook tables that upstream
  generates at build time. The Windows app will need the same sources compiled as a native DLL
  (x64 and Arm64). The licence text ships in `Sources/CCodec2/COPYING`, and the app's About screen
  credits it. Because Carrier's source is public, anyone can rebuild the app with a modified
  Codec 2, which is what the LGPL asks of a statically linked library.
- **Interoperability:** the `content` vectors fix the byte layout. Codec 2 uses floating point, so
  two platforms may produce slightly different frames for the same audio; that is fine, because each
  side only has to decode what the other sent.

## D-022 · STREAM photos are sent in short bursts with a listen window between them
**Date:** 2026-12-09 · **Status:** accepted · details in [PROTOCOL.md §5.7](../protocol/PROTOCOL.md)

- **Problem.** A photo went out as one burst of up to 255 packets, back to back. LoRa is
  half-duplex, so for minutes the sender heard nothing: texts and ACKs from the other side were
  lost, their retries ran out, and messages failed while a photo was being sent.
- **Decision.** Senders split each STREAM round into bursts of at most **16** packets and stay
  silent for a *listen window* (2 × a 255-byte packet's airtime + 1 s, extended while packets keep
  arriving) between bursts. Every node that hears a fragment holds its own transmissions until the
  burst should be over, so its text or ACK goes out in the window instead of colliding. A NACK
  heard mid-round is stale and ignored; a complete ACK ends the transfer early.
- **Status per app:** Windows follows it. The macOS app does not yet (pending, see
  `apps/apple/README.md`).
- **Cost.** One listen window (a few seconds at SF9) every 16 packets, a small share of a transfer
  that takes minutes. No change to the packet format, so older apps still decode the photo.
- **Rejected:** stopping the photo while a message is pending (the sender cannot know a message is
  pending without hearing it), and a separate channel for control traffic (one radio, one channel).

## D-023 · Windows app: BLE transport, notification area and notifications
**Date:** 2026-12-08 · **Status:** accepted

- **BLE** uses the WinRT `Windows.Devices.Bluetooth` APIs in `Carrier.Transport` (which now
  targets `net10.0-windows10.0.19041.0`): an advertisement watcher filtered by the Carrier service
  UUID, and `BleLink : IByteLink` that writes to RX without response in chunks of the negotiated
  ATT payload and reads TX notifications. The same `HostLinkClient` runs on top, as with USB, and
  the last device (port or Bluetooth address) is reconnected at startup.
- **Notification area.** Closing the window hides it and Carrier keeps running, so messages keep
  arriving; **Sair** (*Quit*) in the icon's menu ends it. A setting turns this off. The icon uses
  `H.NotifyIcon.WinUI`, since WinUI 3 has no tray API.
- **One instance per profile,** with a named mutex and event: a second launch shows the running
  window. The Windows App SDK redirection (`AppInstance.RedirectActivationToAsync`) did not raise
  `Activated` in the unpackaged app, so it is not used.
- **Notifications** use `AppNotificationManager` (Windows App SDK): new messages, failed
  deliveries, a lost device connection and a downloaded update. Nothing is shown for the
  conversation the user is looking at. Clicking a message notification opens its conversation.


## D-024 · The macOS app follows the STREAM channel-sharing rule
**Date:** 2026-12-09 · **Status:** accepted · updates the per-app status of D-022

- The Swift `Messenger` now sends STREAM rounds in bursts of at most 16 packets, listens between
  bursts, holds its own transmissions while it hears a burst, ignores a NACK that arrives mid-round
  and stops early on a complete ACK, as PROTOCOL.md §5.7 and D-022 describe. Both apps follow the
  rule.
- Its tests use the same half-duplex channel model as the Windows tests (a packet is lost if any
  other transmission overlaps it), and the reply-during-a-photo test fails without the rule.

## D-025 · Windows app: Codec 2 built with clang or gcc, audio through NAudio
**Date:** 2026-12-09 · **Status:** accepted

- **Codec.** The Windows app uses the same Codec 2 1.2.0 sources the macOS app vendors
  (`apps/apple/Sources/CCodec2`), so both apps encode identically (D-021). MSVC cannot compile
  them (C99 variable-length arrays), so `apps/windows/native/codec2/Codec2.targets` builds
  `codec2.dll` with LLVM clang (x64 and Arm64, static CRT) or, without clang, MinGW gcc (x64). The
  DLL exports only the seven functions the app calls (`codec2.def`) and is called through
  `LibraryImport` in `Carrier.Voice`.
- **Audio.** `NAudio.WinMM` (WaveIn/WaveOut) records and plays 8 kHz, 16-bit mono directly, with
  no resampling code of our own.
- **Rejected:** porting the codec to C# (large, and a second implementation that could drift), a
  prebuilt binary in the repository (not reproducible), and CMake (a third tool for one DLL).

## D-026 · iOS app: SwiftUI on iOS 17+, Bluetooth only, services shared with macOS
**Date:** 2026-12-09 · **Status:** accepted · design in [design/IOS.md](design/IOS.md)

| Need | Solution |
|---|---|
| UI | SwiftUI: `TabView` with Conversas, Contatos, Dispositivo and Ajustes; `NavigationStack` per tab |
| Minimum system | iOS 17 (iPhone XS / XR and later); iPad runs the same app |
| Look | Liquid Glass (`glassEffect`) on iOS 26+; translucent materials on iOS 17–18 |
| Link to the device | BLE only (CoreBluetooth, `bluetooth-central` background mode), so an ESP32 board |
| Contacts | QR code shown and scanned (VisionKit `DataScannerViewController`), copy, paste and share |
| Photos | `PhotosPicker`; same re-encoding as macOS (`ImageCodec`) |
| Keys | Keychain, `AfterFirstUnlockThisDeviceOnly` (not in backups, not synced) |
| Code layout | `apps/apple/iOS/Carrier.xcodeproj`, scheme `Carrier iOS`, linking `CarrierCore`, `CarrierVoice` and `CarrierTransport` from the local package |

- **Shared services, separate views.** `AppModel`, storage, `ImageCodec`, voice recording and
  playback, formatting and the voice bubble moved from `Sources/CarrierMac` to
  `Sources/CarrierShared`. The macOS executable target compiles that folder through `sources:` in
  `Package.swift`; the iOS project compiles it as a synchronized folder. Platform differences stay
  behind `#if os(macOS)` / `#if os(iOS)`: USB serial, app activation, the audio session and the
  icon badge. The views are written per platform, because the layouts differ (split view and
  inspector on the Mac, tabs and sheets on the iPhone).
- **Why not a library target with public API:** every type and method the views use would need
  `public`, for no gain while there are two apps in one repository.
- **No USB on iPhone.** iOS cannot open a USB serial adapter without MFi hardware, so ESP8266
  boards are reached from Windows or macOS only. The "Dispositivo" tab says so.
- **Background.** With `bluetooth-central` the system keeps the BLE link and wakes the app for
  notifications from the device, so messages arrive and raise a local notification while the app is
  in the background. Retransmission timers can run late while the app is suspended.
- **Distribution:** for now the app is installed from Xcode with the developer's own Apple ID. No
  in-app updater (D-020 is macOS and Windows only); TestFlight and the App Store come later and need
  a paid developer account.
- **Rejected:** Mac Catalyst or a single multiplatform target (the macOS app already exists and
  uses AppKit-only pieces), and a separate Swift port of the services (two copies that would drift).

## D-027 · Multiple devices share one identity and sync only when near each other
**Date:** 2026-12-09 · **Status:** proposed · design in [MULTI-DEVICE.md](MULTI-DEVICE.md)

- **Problem.** A user with a phone, a laptop and a desktop wants one address and the same
  conversations on all of them, without the internet. With a shared identity, two devices could
  also pick the same `msg_id` and reuse a nonce (SECURITY.md left this "to be defined").
- **Decision.** The identity key pair is **copied** to up to 8 linked devices. Each device owns a
  `msg_id` range (top 3 bits = `device_index`). Devices link with a one-time QR secret and sync,
  only when near each other, over the **same Wi-Fi network** or **ESP-NOW** between the LoRa
  modules, using an append-only operation log merged with version vectors. On LoRa they never
  transmit to each other: they only listen to a sibling's own packets (echo) and suppress
  duplicate ACKs.
- **Privacy first.** Discovery sends 32 random-looking bytes on a port that changes every 10
  minutes; no mDNS, names or fixed identifiers. Sessions use ephemeral X25519 + a shared
  `sync_key` (forward secrecy). ESP-NOW is off by default and uses a random MAC. Contacts cannot
  tell how many devices a person has.
- **Rejected:** a key pair per device (every message sent once per device on LoRa, and the device
  count becomes visible); sync over LoRa (slow, shared airtime under Anatel limits, and a cleartext
  `src = dst` header shows the user owns several devices); mDNS discovery (publishes a service and
  host name on every network); any cloud or internet relay.
- **Cost.** One lost device cannot be revoked on its own; after a theft the user needs a new
  identity. The backup restore jump changes from 2³⁰ to 2²⁴ within the device's range.
- **Next.** Formats move into PROTOCOL.md with test vectors as each part is implemented, in the
  order listed in MULTI-DEVICE.md, starting with the `msg_id` ranges.

## D-028 · `msg_id` ranges per device
**Date:** 2026-12-09 · **Status:** accepted · first step of D-027 · rule in [PROTOCOL.md §5.4](../protocol/PROTOCOL.md#54-cipher)

- **Rule.** `msg_id = device_index << 29 | counter`, with `device_index` 0–7. Counters run from 1
  to 2²⁹ − 2; 2²⁹ − 1 marks the range as exhausted. Restoring a backup jumps 2²⁴ inside the range
  (it was 2³⁰, which would land in another device's range). Vector `msg-id`.
- **No migration step.** The stored counter is already a full `msg_id`, so an existing identity
  simply becomes the device its top 3 bits name: device 0 in practice, since no app ever applied
  the old 2³⁰ jump. A new identity starts at device 0.
- **Apps.** The allocation rules (block reservation of 64, never crossing the range, restore jump)
  moved into `MessageIdAllocator` in `Carrier.Core` and in `CarrierCore`, so both are checked
  against the vector; the app stores only read and write the file. The Windows store keeps
  throwing when the range is exhausted; the macOS one stops with a fatal error, as it already did
  when the counter could not be persisted.
- **Contacts need no change:** receivers use `msg_id` only in the nonce and in deduplication.

## D-029 · Device linking over the local network
**Date:** 2026-12-09 · **Status:** accepted · step 3 of D-027 · format in [PROTOCOL.md §7](../protocol/PROTOCOL.md#7-device-linking-app--app-local-network)

- **What.** A device with the identity shows a one-time code (16 random bytes, 26 base32
  characters, 5 minutes); the new device, which has no identity, takes the code and receives the
  identity, `sync_key`, a free `device_index`, the linked devices, the contacts, the history and
  the media. Vector `link`.
- **Network.** The device with the identity listens for TCP and broadcasts 32 random-looking UDP
  bytes every 2 s, both on a port derived from the code; the new device connects to the source of
  the first valid datagram. No mDNS, names or fixed ports, and nothing reaches LoRa or the
  internet.
- **Session.** Ephemeral X25519, HKDF-SHA256 salted with the code, ChaCha20-Poly1305 frames with
  counter nonces (the shape of Noise `NNpsk0`). Only primitives already in SECURITY.md, checked
  against vectors made with Python's `cryptography`. libsodium's `secretstream`, which the D-027
  proposal named, was dropped: it has no independent implementation for the vectors and is not
  needed for a single ordered TCP stream. A connection without the code is dropped silently and
  does not use up the code.
- **Device index.** Taken before the keys leave, so a failed link never lets an index be given
  twice; the device then shows as "Dispositivo sem nome" (*Unnamed device*).
- **Windows.** `Carrier.Core.Linking` (protocol, testable over the loopback network) and
  `MessagingService.Linking` (snapshot, storage); `devices.json` keeps the sync key with DPAPI and
  the linked devices. UI in **Configurações → Conta e segurança**. Windows asks once to allow
  Carrier on private networks. The macOS and iOS apps do not link yet.
- **Rejected:** a QR code on Windows (most PCs have no camera; the 26 characters are typed), the
  code in the clipboard (clipboard history would keep it), and keeping the history out of the link
  until the operation log exists (an empty new device is not useful).

## D-030 · Device linking on macOS and iOS
**Date:** 2026-12-09 · **Status:** accepted · implements D-029 on the Apple apps

- **What.** `CarrierCore/Linking` ports `Carrier.Core.Linking`: link code, UDP discovery, the
  session and the messages of [PROTOCOL.md §7](../protocol/PROTOCOL.md), checked against the
  `link` vector and over the loopback network, so a Mac or iPhone links with Windows in either
  direction. Sockets are BSD sockets on a thread of their own, cancelled with the calling task.
- **BLAKE2b.** CryptoKit has no BLAKE2b, which §7.2 uses for the discovery key, the port and the
  announcement tag. Rather than add libsodium to the package (and to the Xcode project) for these
  three values, `Blake2b.swift` implements RFC 7693 (keyed, 1–64 bytes out), checked against RFC
  7693 Appendix A, Python's `hashlib` and the `link` vector. It is not used for any secret beyond
  discovery: the session keys still come from CryptoKit (X25519, HKDF-SHA256, ChaCha20-Poly1305).
- **Storage.** The sync key lives in the Keychain next to the identity
  (`app.carrier.sync-key`, this device only); `devices.json` keeps the linked devices.
- **UI.** macOS: **Ajustes → Conta → Dispositivos vinculados** and **Usar código de vínculo…**
  in the same tab and in the main window without an identity. iOS: **Ajustes → Dispositivos
  vinculados** and **Já uso o Carrier em outro dispositivo** on the welcome screen. Both show the
  code as text and as a QR code; the iPhone also reads the QR code with the camera.
- **iOS limitation.** iOS lets an app send or receive UDP broadcast only with the
  `com.apple.developer.networking.multicast` entitlement, which Apple grants on request and which a
  free Apple ID cannot have. Without it an iPhone cannot discover or announce, so linking works on
  the simulator and on Macs but not on a phone until the entitlement is granted and added to the
  target. Unicast (the TCP session) needs only the local network permission
  (`NSLocalNetworkUsageDescription`), which both apps now declare.
- **Not ported:** the Windows `crash.log`. macOS and iOS already keep crash reports
  (Console → Crash Reports, or Settings → Privacy → Analytics on iPhone).
