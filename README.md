# Carrier

**Private messaging with no internet, no SIM and no servers — just LoRa radio.**

![Status: beta](https://img.shields.io/badge/status-beta-orange)
![Protocol: v0 draft](https://img.shields.io/badge/protocol-v0%20draft-lightgrey)
![Platform: Windows](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4)

Carrier is an internet-free, end-to-end encrypted messenger that runs over LoRa radio. Each person
pairs a native app with a small, inexpensive LoRa board (an ESP32 or ESP8266 with a Ra-01 module).
The app holds the keys and encrypts everything; the board is just a radio modem that also relays
other people's packets, so every device nearby makes the network reach further. There is no
account, no phone number and no infrastructure to depend on: if two boards can hear each other,
directly or through other Carrier nodes, their owners can talk.

> [!WARNING]
> **Carrier is in beta.** The wire protocol is a **v0 draft** and may change without backward
> compatibility, so every device in a mesh should run the same version. The cryptography uses
> standard, well-reviewed primitives, but Carrier itself **has not been independently audited**.
> Read the [security model and its known limitations](docs/SECURITY.md) before you rely on it.

## Contents

- [How it works](#how-it-works)
- [Features](#features)
- [Supported platforms](#supported-platforms)
- [Hardware you need](#hardware-you-need)
- [Download](#download)
- [Quick start](#quick-start)
- [Building from source](#building-from-source)
- [Documentation](#documentation)
- [Repository map](#repository-map)
- [Contributing](#contributing)
- [Reporting security issues](#reporting-security-issues)
- [Radio regulations](#radio-regulations)
- [License](#license)

## How it works

Carrier deliberately splits the work between two pieces:

- **The app is the brain.** It creates your identity, stores your contacts and history, derives a
  key for each conversation, encrypts and decrypts, splits long messages and photos into packets,
  and handles acknowledgements and retransmissions.
- **The device is only a modem and a mesh relay.** It transmits what the app gives it, hands back
  the packets addressed to you, and forwards everyone else's packets. It **never holds keys and
  never decrypts anything**: it reads only a small cleartext header (destination, message ID,
  hop count) to route. A lost or stolen board has nothing to give away, and a board left alone
  on a rooftop keeps relaying with no app connected.

```mermaid
flowchart LR
    A["Alice's app<br/>keys · encryption · history"] -- "USB serial / BLE" --> DA["Alice's device<br/>modem + relay, no keys"]
    DA -. "LoRa radio" .-> R["Any Carrier node<br/>relays, cannot read"]
    R -. "LoRa radio" .-> DB["Bob's device<br/>modem + relay, no keys"]
    DA -. "direct, if in range" .-> DB
    DB -- "USB serial / BLE" --> B["Bob's app<br/>keys · encryption · history"]
```

Messages are encrypted end to end with ChaCha20-Poly1305, using a key derived from X25519 that
never leaves the two apps. Relays forward packets with managed flooding (a TTL plus duplicate
suppression), so a message can hop across several nodes to reach someone out of direct range.
The full details are in the [architecture overview](docs/ARCHITECTURE.md) and the
[protocol specification](protocol/PROTOCOL.md).

## Features

| Feature | What you get |
|---|---|
| **End-to-end encryption** | ChaCha20-Poly1305 with one key per conversation, derived with X25519 + HKDF. Relays and radio listeners see only routing metadata, never content |
| **No internet, no servers** | Messages travel board to board over LoRa at 433 MHz. Nothing is ever sent to a cloud service |
| **Mesh relay** | Every board forwards packets for others, extending the network's range hop by hop, even with no app attached |
| **Text messages** | Delivered almost instantly, with delivery confirmation and automatic retransmission of lost fragments |
| **Photos** | Re-encoded from the pixels before sending (no EXIF, GPS or file name), with the airtime cost shown before you send |
| **Layered HD photos** | HD 720p and Full HD photos are sent as AVIF over the STREAM packet type: a small preview arrives first, then the HD layer, protected by Reed-Solomon erasure coding so lost packets do not need to be resent one by one |
| **Safety numbers** | Compare a 40-digit safety number in person to make sure nobody swapped keys when you exchanged contacts |
| **Contact exchange without a network** | Share your contact by QR code or a short `carrier:v0:…` text code |
| **Themes (Windows)** | Fluent by default, plus the Rádio and Mesh themes, all in light, dark and high-contrast modes |

> The app's user interface is currently in **Brazilian Portuguese (pt-BR)**. The documentation is
> in English and glosses UI strings where they appear.

## Supported platforms

| Platform | Status |
|---|---|
| **Windows** 10 (19041+) and 11 | Available in beta — native WinUI 3 / C# app ([apps/windows](apps/windows/README.md)) |
| **macOS** 14+ | Beta — native SwiftUI app, USB or Bluetooth ([apps/apple](apps/apple/README.md)) |
| **iOS / iPadOS** 17+ | Beta — native SwiftUI app, Bluetooth only (ESP32), installed from Xcode ([apps/apple](apps/apple/README.md#ios)) |
| **Android** | Planned (native Kotlin / Jetpack Compose) |

Every app is native to its platform and implements the same [protocol](protocol/PROTOCOL.md). Shared
[test vectors](protocol/test-vectors/README.md) guarantee that apps on different platforms can talk
to each other.

## Hardware you need

Each person needs one LoRa board connected to their computer:

| Part | Notes |
|---|---|
| **ESP32 DevKit** (recommended) *or* **WeMos D1 R1/R2** (ESP8266) | The ESP32 supports USB serial and BLE; the ESP8266 has no Bluetooth, so it is USB serial only |
| **Ra-01 LoRa module** (Semtech SX1278, 433 MHz) | **3.3 V only** — 5 V destroys it |
| **433 MHz antenna** | Always attach it **before** powering the board: transmitting without an antenna can damage the radio |
| Jumper wires and a USB cable | |

Wiring guides: [ESP32](hardware/ESP32-WIRING.md) · [WeMos D1 (ESP8266)](hardware/WIRING.md).

## Download

| What | Where |
|---|---|
| **App installers** (Windows) | [GitHub Releases](https://github.com/BirdRa1n/Carrier/releases) |
| **Device firmware** (ESP32, ESP8266) | The Carrier project website <!-- TODO: add the project website URL once it exists. --> *(link coming soon)*; until then, [build and flash it from source](firmware/README.md) |

The Windows app **updates itself**: once installed, it downloads new versions in the background and
installs them when you restart it (see [docs/UPDATES.md](docs/UPDATES.md)).

Pre-release builds are marked as such on the Releases page. Always use matching app and firmware
versions while the protocol is still a draft.

## Quick start

1. **Build two devices.** Wire a Ra-01 to each board following the
   [ESP32](hardware/ESP32-WIRING.md) or [WeMos D1](hardware/WIRING.md) guide, and screw on the
   antennas.
2. **Flash the firmware** onto both boards (from the project website, or from source with
   `pio run -e esp32 -t upload` / `pio run -e d1_r1 -t upload` — see the
   [firmware guide](firmware/README.md)).
3. **Install the app** on each computer from [GitHub Releases](https://github.com/BirdRa1n/Carrier/releases).
4. **Create your identity:** open *Contatos → Criar identidade* (*Contacts → Create identity*).
5. **Connect the device:** in *Configurações* (*Settings*), pick the board's COM port. The app
   remembers it and reconnects automatically next time.
6. **Exchange contacts** in person or over another trusted channel, by QR code or by copying the
   `carrier:v0:…` code.
7. **Verify the safety number:** open the conversation, click *Verificar chave* (*Verify key*) and
   check that both screens show the same 8 groups of 5 digits.
8. **Start talking.** Messages show *Entregue* (*Delivered*) once the other side acknowledges them.

> Only have one PC? You can run two identities side by side with `--profile`, each connected to
> its own board. See [App data and profiles](apps/windows/README.md#app-data-and-profiles).

## Building from source

| Component | Requirements | Build | Test |
|---|---|---|---|
| Windows app | .NET SDK 10 | `dotnet build apps/windows/Carrier.sln` | `dotnet test apps/windows/Carrier.sln` |
| Firmware | PlatformIO Core (Python 3.10+) | `pio run -d firmware` | `pio test -d firmware -e native` |

Run the Windows app with `dotnet run --project apps/windows/src/Carrier.App`. The
[Windows app README](apps/windows/README.md) and the [firmware README](firmware/README.md) cover
setup, flashing, troubleshooting and a serial test tool that exercises two boards without the app.

## Documentation

| Document | What it covers |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Components, responsibilities, main flows and physical limits |
| [protocol/PROTOCOL.md](protocol/PROTOCOL.md) | The source of truth: host link framing, radio packets, cryptography, STREAM |
| [protocol/test-vectors/](protocol/test-vectors/README.md) | Cross-platform test vectors every implementation must pass |
| [docs/SECURITY.md](docs/SECURITY.md) | Security model, what is and is not protected, known limitations |
| [docs/DECISIONS.md](docs/DECISIONS.md) | Architecture decision log, with the reasons behind each choice |
| [docs/MULTI-DEVICE.md](docs/MULTI-DEVICE.md) | Proposal: one identity on several devices, synced locally without the internet |
| [docs/UPDATES.md](docs/UPDATES.md) | Releases, the app's automatic updates and how to publish a version |
| [docs/design/THEMES.md](docs/design/THEMES.md) | Windows app themes, design tokens and screen states |
| [apps/windows/README.md](apps/windows/README.md) | Windows app: stack, layout, building, data and profiles |
| [firmware/README.md](firmware/README.md) | Firmware: boards, tools, flashing, how a node works, tests |
| [hardware/ESP32-WIRING.md](hardware/ESP32-WIRING.md) · [hardware/WIRING.md](hardware/WIRING.md) | Ra-01 wiring for the ESP32 and the WeMos D1 |
| [tools/image-lab/](tools/image-lab/README.md) | Offline lab that compared image codecs and lossy transfer for HD photos |
| [AGENTS.md](AGENTS.md) | Rules for AI coding agents (and a handy summary for human contributors) |

## Repository map

```
apps/
  windows/        WinUI 3 / C# app (available)
  android/        Kotlin / Jetpack Compose app (planned)
  apple/          Swift / SwiftUI: macOS and iOS apps (beta)
firmware/         ESP32 and ESP8266 firmware (PlatformIO + Arduino + RadioLib)
protocol/         Protocol specification and test vectors
hardware/         Wiring and pinouts
docs/             Architecture, decisions, security, design
tools/            Prototypes and lab tools (not shipped in the app)
```

## Contributing

Contributions are welcome — bug reports, hardware test results, documentation and code alike.
Before opening a pull request, please read [AGENTS.md](AGENTS.md); its golden rules apply to humans
too. In short:

- **The protocol rules.** A change to any frame, packet or cryptographic format starts in
  [`protocol/PROTOCOL.md`](protocol/PROTOCOL.md), updates the [test vectors](protocol/test-vectors/README.md)
  and the protocol history, all in the same commit.
- **The device never holds keys.** Nothing that stores keys, decrypts or signs goes into the firmware.
- **No home-made cryptography.** Use libsodium/NSec, Lazysodium or CryptoKit, and only the
  primitives listed in [SECURITY.md](docs/SECURITY.md).
- **Language.** Documentation, code, identifiers and commit messages are in English; the app's UI
  text is in Brazilian Portuguese.
- **New decisions** get an entry in [DECISIONS.md](docs/DECISIONS.md).

## Reporting security issues

Please **do not** report vulnerabilities in public issues. Use GitHub's private vulnerability
reporting on this repository instead (the **Security** tab → **Report a vulnerability**).
<!-- TODO: confirm private vulnerability reporting is enabled, or add a dedicated security contact. -->
See [docs/SECURITY.md](docs/SECURITY.md) for the security model.

## Radio regulations

The 433 MHz band has limits on transmit power and airtime (duty cycle). Carrier's defaults are
conservative — 14 dBm and a 10% airtime cap — but **you are responsible for complying with the
rules where you operate**. In Brazil, check the Anatel regulations before using the project at
higher power; elsewhere, check your national regulator.

## License

<!-- TODO: no LICENSE file exists yet. Add one and replace this section with the license name and a link to it. -->
No license has been chosen yet. Until a `LICENSE` file is added, all rights are reserved by the
authors.
