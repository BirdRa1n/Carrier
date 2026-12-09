# Carrier for Windows

The Carrier messaging app for Windows 10 (19041+) and Windows 11.

> **Status (beta):** connects to the device over USB or Bluetooth LE and exchanges end-to-end encrypted text
> messages, photos and voice messages with another app over the radio (identity, contacts by code,
> safety number verification, fragmentation and ACKs, HD photos over STREAM with AVIF, and voice
> with Codec 2). Still missing:
> groups and the SQLite database.
>
> The app's user interface is in Brazilian Portuguese (pt-BR). UI strings quoted below are shown as
> they appear in the app, with an English gloss in *italics*.

## Stack

| Item | Choice |
|---|---|
| UI | WinUI 3 (Windows App SDK 2.7), XAML, unpackaged app |
| Language | C# / .NET 10 (TFM `net10.0-windows10.0.26100.0`, minimum Windows 10 19041) |
| MVVM | CommunityToolkit.Mvvm |
| Extra controls | CommunityToolkit.WinUI (SettingsControls) |
| Serial | `System.IO.Ports` |
| BLE | `Windows.Devices.Bluetooth` (WinRT) |
| Cryptography | NSec.Cryptography (libsodium) |
| Voice | Codec 2 1.2.0 (`codec2.dll`, built from `apps/apple/Sources/CCodec2`), NAudio.WinMM for the microphone and playback |
| Database | `Microsoft.Data.Sqlite` |
| Keys | DPAPI (`ProtectedData`, user scope) |
| Tests | xUnit, with the vectors from `protocol/test-vectors/` |

## Layout

Folders marked *(planned)* do not exist yet.

```
apps/windows/
├── Carrier.sln
├── src/
│   ├── Carrier.App/            WinUI 3: Views (XAML), ViewModels, Themes, App.xaml
│   │   ├── Themes/             Fluent.xaml (Radio.xaml and Mesh.xaml: planned)
│   │   ├── Styles/             shared styles, using Carrier* tokens only
│   │   ├── Services/           AppPaths (profiles), SettingsStore, ThemeService, DeviceService,
│   │   │                       MessagingService, IdentityStore (DPAPI), MessageIdStore, ChatStore,
│   │   │                       VoiceAudio (recorder, player)
│   │   ├── ViewModels/         Conversations, Conversation, Message, Settings
│   │   └── Views/              Conversations, Settings, Network, Contacts
│   ├── Carrier.Core/           plain .NET, no UI: protocol, crypto, fragmentation, ACKs
│   │   ├── Protocol/           Cobs, Crc16, HostFrame(Reader), HostPayloads, RadioHeader, PacketBudget
│   │   ├── Link/               IByteLink, HostLinkClient (HELLO, commands, events)
│   │   ├── Crypto/             CarrierIdentity, PublicIdentity, Base32, ConversationKey,
│   │   │                       PacketCipher (AEAD), SafetyNumber
│   │   └── Messaging/          Messenger (fragments, acknowledges, retransmits), Reassembler,
│   │                           AckPayload, MessageContent
│   ├── Carrier.Transport/      SerialPortLink, SerialPortCatalog, BleLink, BleScanner
│   ├── Carrier.Voice/          VoiceCodec: Codec 2 encode/decode through codec2.dll
│   └── Carrier.Storage/        (planned) SQLite: contacts, conversations, messages
│                               (for now, chats.json in the profile)
├── native/codec2/             Codec2.targets and codec2.def: builds codec2.dll with clang or gcc
└── tests/
    └── Carrier.Core.Tests/     runs the test vectors
```

`Carrier.Core` does not depend on Windows, so it can be tested on any machine and serve as the
reference when porting to Kotlin and Swift.

## Screens

1. **First run:** create the identity, choose the device (COM/BLE) and test the connection (`HELLO`).
2. **Conversations:** list on the left, conversation in the centre and an optional "Detalhes"
   (*Details*) panel on the right.
3. **Add contact:** QR code or text code, and comparison of the safety number.
4. **Network:** neighbours, statistics and received packets (refreshes every 10 s while open).
5. **Settings:** see [docs/design/THEMES.md](../../docs/design/THEMES.md).

## Connecting to the device

- `Configurações → Conexão USB` (*Settings → USB connection*) lists the COM ports by their friendly
  name (WMI); CH340/CP210x/FTDI adapters are listed first. The chosen port is remembered, and the app
  tries to reconnect on its own at startup.
- Connecting opens the port at 115200 8N1 with DTR/RTS off and sends `HELLO` with a few retries,
  because the ESP may reset and emit boot garbage when the port is opened.
- Close any serial monitor (PlatformIO, Arduino IDE) first: a COM port accepts only one program.
- `Configurações → Conexão → Bluetooth` lists the ESP32 boards nearby that advertise the Carrier
  service (PROTOCOL.md §3.1); the ESP8266 has no Bluetooth. Frames travel over GATT exactly as over
  USB. The last device used, USB or Bluetooth, is the one reconnected at startup.

## Voice messages

- With the message field empty, the send button becomes a microphone ("Gravar mensagem de voz" —
  *Record a voice message*). The recording bar shows the time, the microphone level and the radio
  cost (`1,5 KB · 7 pacotes` — *packets*); Enter or the send button sends, Esc discards. Recordings
  under half a second are dropped.
- Voice is 8 kHz mono encoded with Codec 2 (PROTOCOL.md §5.5, D-021): 1200 bit/s up to SF10, 700C
  and a 15-second limit at SF11–SF12, otherwise 30 seconds. Recording stops and sends at the limit.
- `Carrier.Voice` wraps the codec (`VoiceCodec.Encode`/`Decode`); the app keeps the received voice
  content as `<id>.c2` in the profile's media folder and decodes it when played.

## Running in the background

- Closing the window keeps Carrier in the notification area, still receiving. Clicking the icon
  brings the window back; **Sair** (*Quit*) in its menu closes the app. `Configurações →
  Notificações → Continuar na bandeja` (*Keep in the tray*) turns this off.
- Windows notifications announce new messages, failed deliveries, a lost device connection and a
  downloaded update (`Mostrar notificações`, *Show notifications*). Nothing is shown for the
  conversation already on screen; clicking a message notification opens its conversation.
- One instance runs per profile: launching Carrier again shows the running window.

## Themes: how to implement them

- Each theme is a `ResourceDictionary` in `Themes/`, with `ThemeDictionaries` holding the `Light`,
  `Dark` and `HighContrast` keys. `HighContrast` points to the system colours.
- Views use only `{ThemeResource CarrierXxx}` (tokens in `docs/design/THEMES.md`), never
  hard-coded colours.
- **Switching themes:** replace the dictionary in `Application.Resources.MergedDictionaries` and
  force the `ThemeResource`s to be re-evaluated by toggling the root element's `RequestedTheme`.
- **System/Light/Dark mode:** `ElementTheme.Default/Light/Dark` on the window's root element.
- **Title bar:** `ExtendsContentIntoTitleBar = true`. Update the `AppWindow.TitleBar` button colours
  on every mode change.
- **Background:** `MicaBackdrop` in Fluent; a solid colour in Rádio and Mesh.
- **Persistence:** JSON in `%LOCALAPPDATA%\Carrier\settings.json` (the app runs without MSIX
  packaging, so `ApplicationData` is not available).
- **Fonts** (Inter, JetBrains Mono, Manrope): live in `Themes/Fonts/` and are referenced as
  `ms-appx:///Themes/Fonts/File.ttf#Name`.

## Building and running

Requirements: .NET SDK 10, and a C compiler for `codec2.dll` (Codec 2 uses C99 variable-length
arrays, which MSVC cannot compile): **LLVM clang** (Visual Studio's "C++ Clang tools" component or
llvm.org; needed for Arm64, and present on the GitHub Windows runners) or **MinGW gcc** on the PATH
(x64 only). `native/codec2/Codec2.targets` builds it before the app and the tests, and only again
when a source changes. Visual Studio 2022/2026 with the "Windows application development" workload
is optional, and useful for editing XAML with Hot Reload.

```powershell
dotnet build apps/windows/Carrier.sln
```

```powershell
dotnet test apps/windows/Carrier.sln
```

```powershell
dotnet run --project apps/windows/src/Carrier.App
```

## Updates and releases

Installed copies update themselves from [GitHub Releases](https://github.com/BirdRa1n/Carrier/releases)
with [Velopack](https://velopack.io): the app checks shortly after start and every 6 hours,
downloads the new version in the background and installs it on restart or at the next start.
`Program.cs` runs Velopack before WinUI starts, and `Services/UpdateService.cs` drives the check,
the download and the "Atualização pronta" (*Update ready*) banner.

Release builds come from [`build/pack.ps1`](build/pack.ps1), which publishes the app
self-contained and packs it with `vpk`. Pushing a tag such as `v0.2.0-beta.1` runs the
[release workflow](../../.github/workflows/release.yml). The whole process, including how to test
the updater locally, is in [docs/UPDATES.md](../../docs/UPDATES.md).

## App data and profiles

Everything lives in `%LOCALAPPDATA%\Carrier\`:

| File | Contents |
|---|---|
| `settings.json` | Appearance, the last port used and the automatic update switch |
| `identity.json` | Private keys, encrypted with DPAPI (only this Windows user can open them) |
| `msgid.txt` | Next `msg_id` to use, inside this device's range (PROTOCOL.md §5.4), reserved in blocks of 64 before use |
| `chats.json` | Contacts and message history |
| `devices.json` | Other devices of this identity and the sync key (DPAPI), see PROTOCOL.md §7 |
| `crash.log` | Unhandled exceptions (type, message, stack) when the app crashes; no app data. Cleared past 256 KiB |
| `media\` | Sent and received photos (JPEG; HD photos arrive as AVIF and are converted for display), with random names |

With `--profile <name>`, the app uses `%LOCALAPPDATA%\Carrier\profiles\<name>\` and shows the name
in the title bar. This lets you run two identities on the same PC, each with its own board:

```powershell
dotnet run --project apps/windows/src/Carrier.App -- --profile alice
```

```powershell
dotnet run --project apps/windows/src/Carrier.App -- --profile bob
```

In each window: Contatos → Criar identidade (*Contacts → Create identity*), copy the code and add it
in the other window; then, in Configurações (*Settings*), connect each one to a different COM port
and start chatting.

**Deleting `identity.json` destroys the identity:** your contacts will need your new code.
