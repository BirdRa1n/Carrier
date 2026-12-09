# Carrier for macOS

The Carrier messaging app for macOS 14 Sonoma or later, on Apple silicon and Intel Macs.

> **Status (beta):** connects to the device over USB serial or Bluetooth LE and exchanges
> end-to-end encrypted text and photos (JPEG, and HD AVIF over STREAM) with the Windows app. It
> passes every vector in `protocol/test-vectors/`. Not yet: groups, notarized releases, automatic
> updates.
>
> The UI is in Brazilian Portuguese (pt-BR). Design: [docs/design/MACOS.md](../../docs/design/MACOS.md).

## Stack

| Item | Choice |
|---|---|
| UI | SwiftUI: `NavigationSplitView`, `.inspector`, `MenuBarExtra`, `Settings` |
| Look | Liquid Glass on macOS 26+, translucent materials on macOS 14–15 |
| Binary | Universal (`arm64` + `x86_64`), deployment target macOS 14 |
| Cryptography | CryptoKit (Curve25519, HKDF-SHA256, SHA-2, ChaCha20-Poly1305) |
| USB serial | POSIX `termios` on `/dev/cu.*`, device names from IOKit |
| BLE | CoreBluetooth, GATT service of PROTOCOL.md §3.1 |
| Keys | Keychain (this device only) |
| History | JSON in `~/Library/Application Support/Carrier` (as Windows v0, D-011) |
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
│   │   ├── Messaging/      content, ACK, Cauchy Reed-Solomon, Messenger (fragments, ACKs, STREAM)
│   │   └── Link/           ByteLink, HostLinkClient
│   ├── CarrierTransport/   SerialPortLink + SerialPortCatalog (macOS), BleCentral + BleLink
│   └── CarrierMac/         the app: Services (AppModel, storage, image codec) and Views
├── Tests/CarrierCoreTests/ vectors + simulated radio (loss, retransmission, STREAM)
└── build/                  Info.plist and make-app.sh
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

## Releasing (not done yet)

A release build needs a Developer ID Application certificate, `codesign --options runtime` with
that identity, and notarization (`xcrun notarytool submit … --wait`, then `xcrun stapler staple`).
Velopack also supports macOS (D-018), so updates can follow the Windows flow later.
