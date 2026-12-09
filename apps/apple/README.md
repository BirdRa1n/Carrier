# Carrier for macOS and iOS

The Carrier messaging app for macOS 14 Sonoma or later, on Apple silicon and Intel Macs, and for
iPhone and iPad on iOS 17 or later (see [iOS](#ios) below).

> **Status (beta):** connects to the device over USB serial or Bluetooth LE and exchanges
> end-to-end encrypted text, photos (JPEG, and HD AVIF over STREAM) and voice messages (Codec 2) with the Windows app. It
> passes every vector in `protocol/test-vectors/` and updates itself from GitHub Releases. Not yet:
> groups, Developer ID signing and notarization.
>
> The UI is in Brazilian Portuguese (pt-BR). Design: [docs/design/MACOS.md](../../docs/design/MACOS.md).

## Stack

| Item | Choice |
|---|---|
| UI | SwiftUI: `NavigationSplitView`, `.inspector`, `MenuBarExtra`, `Settings` |
| Look | Liquid Glass on macOS 26+, translucent materials on macOS 14–15 |
| Binary | Universal (`arm64` + `x86_64`), deployment target macOS 14 |
| Cryptography | CryptoKit (Curve25519, HKDF-SHA256, SHA-2, ChaCha20-Poly1305); BLAKE2b (RFC 7693) for link discovery only, D-030 |
| USB serial | POSIX `termios` on `/dev/cu.*`, device names from IOKit |
| BLE | CoreBluetooth, GATT service of PROTOCOL.md §3.1 |
| Keys | Keychain (this device only): the identity and, once linked, the sync key |
| History | JSON in `~/Library/Application Support/Carrier` (as Windows v0, D-011): `contacts.json`, `chats.json`, `msgid`, `devices.json` (linked devices), `media/` |
| Tests | XCTest with the shared vectors |

See D-019 in [docs/DECISIONS.md](../../docs/DECISIONS.md).

## Layout

```
apps/apple/
├── Package.swift
├── Sources/
│   ├── CarrierCore/        no UI, no platform I/O; meant to be shared with iOS
│   │   ├── Protocol/       COBS, CRC-16, host frames and payloads, radio header, airtime
│   │   ├── Crypto/         identity, base32, safety number, conversation key, packet cipher
│   │   ├── Messaging/      content, ACK, Cauchy Reed-Solomon, Messenger (fragments, ACKs, STREAM in
│   │   │                   bursts of 16 with listen windows, D-022)
│   │   ├── Link/           ByteLink, HostLinkClient
│   │   └── Linking/        device linking (PROTOCOL.md §7): BLAKE2b, link code, sockets,
│   │                       SecureChannel, messages, DeviceLinker
│   ├── CCodec2/            Codec 2 1.2.0 speech codec (LGPL-2.1), vendored by vendor.py
│   ├── CarrierVoice/       Codec 2 encode/decode of voice content, WAV, waveform levels
│   ├── CarrierTransport/   SerialPortLink + SerialPortCatalog (macOS), BleCentral + BleLink
│   ├── CarrierShared/      AppModel, storage, image codec, voice audio, formats: compiled into
│   │                       both the macOS and the iOS app (D-026)
│   └── CarrierMac/         the macOS app: Updater and Views
├── Tests/CarrierCoreTests/ vectors + simulated radio (loss, retransmission, STREAM) + linking
│                           over the loopback network
├── Tests/CarrierVoiceTests/ Codec 2 frame sizes, round trip, limits
├── build/                  Info.plist, AppIcon.icns (make-icon.swift), make-app.sh, pack.sh
└── iOS/                    Carrier.xcodeproj (scheme "Carrier iOS"), the iOS views, Info.plist,
                            make-icon.swift
```

`CarrierCore` is a port of the Windows `Carrier.Core`; keep the two in step.

## Build and run

```sh
cd apps/apple
swift test                          # protocol vectors and messaging tests
build/make-app.sh 0.1.0-beta.1      # universal .build/Carrier.app, signed ad hoc
open .build/Carrier.app
open -n .build/Carrier.app --args --demo   # sample data in memory, nothing saved
```

`Package.swift` also opens in Xcode (File › Open…), which runs the `Carrier` scheme directly; the
Bluetooth permission and notifications need the bundle from `make-app.sh`.

## Connecting to the device

- **USB:** Settings › Dispositivo › USB lists the ports; CH340/CP210x/FTDI adapters come first. The
  port is opened at 115200 8N1 with DTR/RTS cleared, and `HELLO` is retried because the ESP may
  reset. Close any serial monitor first: the port is opened exclusively.
- **Bluetooth:** ESP32 only. The app scans for the Carrier service, connects, subscribes to TX and
  writes frames to RX without response, split to the negotiated MTU. macOS asks for Bluetooth
  permission the first time.
- The last device is remembered and reconnected at startup and after an unexpected disconnection.

## Releases and updates

Releases come from the [Release workflow](../../.github/workflows/release.yml) when a `v*` tag is
pushed; see [docs/UPDATES.md](../../docs/UPDATES.md). `build/pack.sh <version>` does the same
locally (needs `vpk`): it runs `make-app.sh`, packs the app with Velopack into the `osx` channel and
builds `Carrier-<version>-macOS.dmg`. The app updates itself with `Services/Updater.swift` (D-020).

During development the app is signed ad hoc and not notarized, so the first launch must be allowed
in **System Settings → Privacy & Security → Open Anyway**. Before the stable release it needs a
Developer ID Application certificate and notarization: pass `--signAppIdentity` and
`--notaryProfile` to `vpk pack` in `pack.sh`.

To redraw the icon, edit and run `swift build/make-icon.swift`.

## Voice messages

`CarrierVoice` turns 8 kHz mono audio into Codec 2 frames and back (PROTOCOL.md §5.5, D-021);
`Services/VoiceAudio.swift` records with AVAudioEngine and plays with AVAudioPlayer. The microphone
needs `NSMicrophoneUsageDescription` in `Info.plist` and, because of the hardened runtime, the
`com.apple.security.device.audio-input` entitlement in `build/Carrier.entitlements` (used by both
`make-app.sh` and `pack.sh`).

## Linking another device

**Ajustes → Conta → Vincular novo dispositivo…** shows a one-time code (text and QR code, 5
minutes); on a Mac or iPhone without an identity, **Usar código de vínculo…** takes it and receives
the identity, contacts, history and media over the local network (PROTOCOL.md §7, D-029, D-030).
It links with the Windows app in either direction. The first time, macOS and iOS ask to allow
Carrier on the local network (`NSLocalNetworkUsageDescription`).

On a real iPhone, discovery needs the `com.apple.developer.networking.multicast` entitlement, which
Apple grants on request (developer.apple.com/contact/request/networking-multicast) and which a free
Apple ID cannot have. Until it is added to the CarrierIOS target, an iPhone cannot find or announce
a link; the simulator and Macs are not affected.

To update Codec 2, extract the new upstream source and run
`python3 Sources/CCodec2/vendor.py <codec2 source folder>`, then `swift test`.

## iOS

The iOS app is `iOS/Carrier.xcodeproj` (D-026, design in
[docs/design/IOS.md](../../docs/design/IOS.md)). It links `CarrierCore`, `CarrierVoice` and
`CarrierTransport` from this package and compiles `Sources/CarrierShared`, so it speaks the same
protocol and keeps the same history format as the Mac. Differences from macOS:

- **Bluetooth only.** An iPhone cannot open a USB serial adapter, so the device must be an ESP32
  board. The app keeps the BLE link in the background (`bluetooth-central`) and notifies new
  messages.
- **Linking reads QR codes too,** but needs Apple's multicast entitlement on a real phone (see
  [Linking another device](#linking-another-device)).
- **Contacts by QR code:** the "Contatos" tab shows your code as a QR code and reads a contact's QR
  code with the camera.
- **No updater:** install new builds from Xcode (later TestFlight).

### Installing on your iPhone

1. Open `apps/apple/iOS/Carrier.xcodeproj` in Xcode and pick the **Carrier iOS** scheme.
2. Select the **CarrierIOS** target › **Signing & Capabilities** and choose your team (a free
   Apple ID works; add it in Xcode › Settings › Accounts). If Xcode says the bundle identifier
   `app.carrier.ios` is unavailable, change it to something of your own, such as
   `app.carrier.ios.<yourname>`.
3. Connect the iPhone by cable (or on the same Wi-Fi after pairing), turn on **Developer Mode**
   (Settings › Privacy & Security), select the phone as the destination and press **Run** (⌘R).
4. The first time, trust the developer on the phone: Settings › General › VPN & Device
   Management. With a free Apple ID the app must be reinstalled from Xcode every 7 days.

From the command line, for a simulator build: `xcodebuild -project iOS/Carrier.xcodeproj -scheme
"Carrier iOS" -destination 'generic/platform=iOS Simulator' build`. Launch with `--demo` (edit the
scheme's arguments) for the sample data used in screenshots.

To redraw the icon: `swift iOS/make-icon.swift`.
