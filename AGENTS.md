# AGENTS.md — instructions for AI agents

Read this whole file before touching the repository. It applies to every agent (Claude Code,
Codex, Copilot, etc.). `CLAUDE.md` simply imports this file. Human contributors will find it a
useful summary of the project's rules too.

## The project in 30 seconds

Carrier is an internet-free messenger over LoRa, made of:

- a **native app** per platform (Windows/WinUI 3 first), which holds the keys and does all the cryptography;
- a **LoRa device** (ESP32/ESP8266 + Ra-01), which is only a "modem + mesh relay" and **never** holds keys;
- a **protocol** specified in `protocol/PROTOCOL.md`, the source of truth.

Full context: `docs/ARCHITECTURE.md`. Why things are the way they are: `docs/DECISIONS.md`.

## Repository map

| Folder | Contents | Read first |
|---|---|---|
| `protocol/` | Specification and test vectors | `PROTOCOL.md` |
| `apps/windows/` | WinUI 3 / C# app | `apps/windows/README.md`, `docs/design/THEMES.md` |
| `apps/apple/` | macOS and iOS apps (SwiftUI) over the shared `CarrierCore` and `Sources/CarrierShared` | `apps/apple/README.md`, `docs/design/MACOS.md`, `docs/design/IOS.md` |
| `apps/android/` | Future native app | `protocol/PROTOCOL.md` |
| `firmware/` | PlatformIO: `common/`, `esp32/`, `esp8266/` | `firmware/README.md`, `hardware/` |
| `hardware/` | Wiring and pinouts | `WIRING.md`, `ESP32-WIRING.md` |
| `docs/` | Architecture, decisions, security, design | — |
| `tools/` | Prototypes and lab tools, not shipped in the app | the tool's own `README.md` |

## Golden rules

1. **The protocol rules.** A change to a frame, packet or cryptographic format starts in
   `protocol/PROTOCOL.md`, updates `protocol/test-vectors/` and is recorded in the protocol
   history, all in the same commit. Never let an app or the firmware "drift just a little".
2. **The device has no keys.** Do not add anything to the firmware that stores keys, decrypts or
   signs content.
3. **Do not invent cryptography.** Use libsodium/NSec (C#), Lazysodium (Kotlin) or CryptoKit
   (Swift), and only the primitives in `docs/SECURITY.md`. Never log keys, plaintext or nonces.
4. **`msg_id` never repeats:** it is part of the nonce. Persist the counter before transmitting.
5. **Themes (Windows):** views use only the `Carrier*` tokens through `{ThemeResource}`, never
   hard-coded colours. Every screen works in light, dark and high contrast. Fluent is the default.
6. **New decisions** get an entry in `docs/DECISIONS.md`. Do not alter old entries: add a new one
   that supersedes them.
7. **Language:** documentation (every Markdown file) is in **English**. UI text is in **Brazilian
   Portuguese (pt-BR)**; when a doc quotes a UI string, keep it in Portuguese and add an English
   gloss where it helps. Code, identifiers, code comments and commit messages are in **English**.
   See D-017 in `docs/DECISIONS.md`.
8. **Radio limits:** packets of at most 255 bytes, 224 of them usable. Think in bytes, not JSON.
   Respect the airtime limit and do not raise the default power without a reason, because of the
   Anatel rules.

## Parallel work

Sometimes more than one agent session works on the repository at the same time, each in its own
area:

- **Firmware session:** only `firmware/` and new files in `hardware/`.
- **Apps/docs session:** `apps/`, `docs/`, `protocol/` and the root files.

Do not edit another session's area. To change the protocol from the firmware session, ask the main
session. Do not commit or switch branches unless the user asks.

## Commands

| Area | Build | Test |
|---|---|---|
| Firmware | `pio run -d firmware` | `pio test -d firmware -e native` |
| Windows | `dotnet build apps/windows/Carrier.sln` (needs LLVM clang or MinGW gcc for `codec2.dll`) | `dotnet test apps/windows/Carrier.sln` |
| Windows release | `apps/windows/build/pack.ps1 -Version <x.y.z-beta.n> -Arch x64` (needs `vpk`) | see `docs/UPDATES.md` |
| macOS | `swift build --package-path apps/apple` | `swift test --package-path apps/apple` |
| macOS app bundle | `apps/apple/build/make-app.sh <x.y.z-beta.n>` (universal, ad hoc signed) | `open apps/apple/.build/Carrier.app --args --demo` |
| macOS release | `apps/apple/build/pack.sh <x.y.z-beta.n>` (needs `vpk`; feed + DMG) | see `docs/UPDATES.md` |
| iOS | `xcodebuild -project apps/apple/iOS/Carrier.xcodeproj -scheme "Carrier iOS" -destination 'generic/platform=iOS Simulator' build` | `swift test --package-path apps/apple` (shared core) |

Update this table when new projects appear or the commands change.

## Test hardware available

- WeMos D1 R2 (ESP8266, D1 mini-style labels) + Ra-01 (pinout in `hardware/WIRING.md`);
- ESP32 + Ra-01 (pinout in `hardware/ESP32-WIRING.md`).
