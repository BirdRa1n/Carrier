# macOS app design

The proposals live on the design canvas
[Carrier — Propostas de design (macOS)](https://claude.ai/artifact/3nbiccgBKX1SVDA6A5AvwR)
(*design proposals*). Each artboard has two tweaks: **Estilo** (*Style*: Liquid Glass on macOS 26+
or Classic on macOS 14–15) and **Modo escuro** (*Dark mode*).

| Artboard | Status |
|---|---|
| **A · Nativo Liquid Glass** (*native, three columns*) | **Chosen** (D-019) |
| **B · Rádio** (inspector always open, dense metrics) | Not chosen |
| **Extra · Barra de menus** (*menu bar*) | **Chosen**, together with A |
| **Extra · Ajustes › Dispositivo** (*Settings › Device*: USB or Bluetooth) | Implemented |

> UI text is in Brazilian Portuguese. Strings quoted below are shown exactly as they appear in the
> app, followed by an English gloss in *italics* where it helps.

## Rules

1. **Native look, no theme switcher.** The app follows the system's light/dark mode, accent colour
   and Increase Contrast setting. D-003 (themes only on Windows) still applies.
2. **Liquid Glass on macOS 26+.** Floating controls (composer, device card, banners, menu bar tiles)
   use `glassEffect`; prominent buttons use `.glassProminent`. On macOS 14–15 the same views use
   `.regularMaterial` with a hairline border and `.borderedProminent`. The helpers are
   `carrierGlass(in:)` and `carrierProminentButton()` in `Views/Components.swift`.
3. **System colours only.** Status colours are `systemGreen` (success), `systemOrange` (warning)
   and `systemRed` (danger); sent bubbles use the accent colour. No hard-coded hex values, so every
   screen works in light, dark and high contrast.
4. **Same captions and states as Windows.** Bubble captions, empty screens and the key
   verification dialog follow [THEMES.md](THEMES.md) ("Conversations screen states", "Photos").

## Main window (proposal A)

| Column | Contents |
|---|---|
| Sidebar | Search, "Conversas" (*Conversations*) with avatar, last message, time and an unread dot; at the bottom, the **device card** (status dot, "Carrier-ESP32", link · frequency · SF · neighbours, airtime bar). Clicking the card opens Settings |
| Conversation | Title = contact name; subtitle "Criptografado de ponta a ponta" (*End-to-end encrypted*) or "Chave não verificada" (*Key not verified*). Toolbar: verify key (shield), send photo, "Detalhes". Glass composer with a byte counter: `42/224 B` for one packet, `529 B · 3 pacotes` (*packets*) in orange when it needs more |
| "Detalhes" inspector | **Caminho** (*Path*: hops, RSSI, SNR of the last received message), **Segurança** (*Security*: address, safety number on two lines, verification), **Rede** (*Network*: radio summary, neighbours with signal, airtime). Closed by default; the toggle is remembered |

**Voice messages.** With an empty composer, a microphone button sits next to send. Recording turns
the composer into a recording bar: discard (✕), a blinking red dot, `0:07 / 0:30`, a level meter,
the cost (`1,1 KB · 6 pacotes`, orange above 7 packets) and send. Recording stops by itself at the
limit (30 s, or 15 s at SF11–SF12) and recordings under half a second are dropped. A voice bubble has
play/pause, a waveform that fills while playing, and the duration; lists show "Mensagem de voz ·
0:07" (*Voice message*).

Without a device, a glass banner "Nenhum dispositivo conectado" (*No device connected*) with a
"Conectar…" (*Connect…*) button sits at the top of the conversation.

When an update has been downloaded, a glass banner **Atualização pronta** (*Update ready*) sits at
the top of the conversation column, with **Novidades** (*What's new*), **Depois** (*Later*) and
**Reiniciar e atualizar** (*Restart and update*).

## App icon

The Windows mark (a dot and two arcs, white) on a blue gradient squircle, drawn on Apple's macOS icon
grid by `apps/apple/build/make-icon.swift`. No SF Symbols: Apple's licence does not allow them in
app icons.

## Menu bar extra

An antenna icon (filled when there are unread messages) opens a glass panel: device status and a
relay switch, three tiles ("Melhor sinal" — *Best signal*, "Tempo de ar" — *Airtime*, "Vizinhos" —
*Neighbours*), the three most recent messages, a quick reply to whoever wrote last, and
"Abrir Carrier" / "Ajustes…" / "Sair" (*Open Carrier / Settings… / Quit*). Closing the main window
keeps the app and the radio link running. Notifications carry a "Responder" (*Reply*) action.

## Settings

Tabs **Dispositivo** (*Device*), **Conta** (*Account*), **Atualizações** (*Updates*) and **Sobre**
(*About*):

- **Dispositivo:** USB/Bluetooth segmented control; USB lists `/dev/cu.*` ports (CH340, CP210x,
  FTDI first) with "Feche o monitor serial…" (*Close the serial monitor…*); Bluetooth scans for the
  Carrier GATT service and notes "Apenas placas ESP32 têm Bluetooth" (*Only ESP32 boards have
  Bluetooth*). Radio parameters with "Aplicar no dispositivo" (*Apply to device*) and the warning
  "Todos os nós precisam usar a mesma configuração." Relay switch and the fixed airtime limit.
- **Conta:** address, contact code with "Copiar" (*Copy*) and a QR code. **Dispositivos
  vinculados** (*Linked devices*): one row per linked device (name, "Dispositivo nº 2 · vinculado
  em …"), **Vincular novo dispositivo…** (*Link new device…*) and a footer naming this Mac and its
  number ("nº 1 de 8"). Without an identity: **Usar código de vínculo…** (*Use link code…*) beside
  the prominent **Criar identidade**; the main window's empty state offers both. Delete identity.
- **Linking sheets** (D-030), 460 pt wide: *Vincular novo dispositivo* shows the instructions, the
  QR code (168 pt) and the 26 characters in groups of four (24 pt monospaced, selectable, no copy
  button), a small spinner with the countdown ("O código vale por mais 4:59") and a caption warning
  that whoever has the code gets the identity; on success the code gives way to a green
  confirmation. *Usar código de vínculo* has a monospaced field, **Vincular** (*Link*, prominent)
  and a status line with a spinner.
- **Atualizações:** installed version, status line, **Procurar atualizações** (*Check for
  updates*) or **Reiniciar e atualizar** (*Restart and update*), and the **Atualizar
  automaticamente** (*Update automatically*) switch.
- **Sobre:** app, firmware and protocol versions, processor (Apple silicon or Intel) and visual
  style (Liquid Glass or Classic).
