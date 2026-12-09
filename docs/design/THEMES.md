# Windows app themes

The visual proposals live on the design canvas
[Carrier — Propostas de design](https://claude.ai/artifact/DLbeSNyJvjiRkwxd5PiK7q) (*design proposals*):

- **A · Native Fluent** (default)
- **B · Rádio** (*Radio*)
- **C · Visible mesh** (the **Mesh** theme)
- **Settings**: the theme-switching screen, in dark mode
- **Contacts**: my code, adding a contact and safety numbers (Fluent, with a light/dark toggle)
- **Photos**: photo bubbles, send and receive progress and the cost dialog (Fluent, with
  light/dark, sending and dialog toggles)
- **Conversations · states**: no device, delivery captions, key verification and empty screens
  (Fluent, with light/dark, state, verified and dialog toggles)

> UI text is in Brazilian Portuguese. Strings quoted below are shown exactly as they appear in the
> app, followed by an English gloss in *italics* where it helps.

## Rules

1. **Fluent is the default.** On first run, the app uses Fluent in "Sistema" (*System*) mode.
2. In **Configurações › Aparência** (*Settings › Appearance*), the user chooses:
   - **Visual theme:** Fluent, Rádio or Mesh;
   - **Mode:** Sistema (follows Windows), Claro (*Light*) or Escuro (*Dark*).
3. **Every theme has a light and a dark variant.** No screen may be stuck in a single mode.
4. **High contrast:** when Windows is in high-contrast mode, the app ignores the theme and uses the
   system colours.
5. Switching takes effect **immediately**, without restarting the app, and is saved in the local
   preferences.
6. Theme switching exists **only on Windows**. The mobile apps follow each system's native look.

## What a theme changes and what it does not

| Changes | Does not change |
|---|---|
| Colours, fonts, corner radii, density | Page structure and navigation |
| Window background (Mica or solid) | Available features |
| Initial state of the optional panels | Text and the order of controls |

The panels seen in the proposals exist in **every** theme; they are only open or closed by default:

| Panel / option | Fluent | Rádio | Mesh |
|---|---|---|---|
| "Detalhes" (*Details*) panel on the right (path, security, network) | Closed | Open, Network section | Open, Path and Security sections |
| Radio metrics under each message (RSSI, SNR, route) | No | Yes | No |
| Image progress | Bar | Grid of pieces | Ring |

## Tokens

Each theme defines these tokens in `Light` and `Dark` variants. UI code uses **only the tokens**,
never hard-coded colours.

| Token | Use |
|---|---|
| `CarrierBackground` | Background of the window or the main panel |
| `CarrierSurface` | Cards, conversation area |
| `CarrierSurfaceAlt` | Side list, search and message fields |
| `CarrierBorder` | Dividers and outlines |
| `CarrierTextPrimary` / `CarrierTextSecondary` | Primary / secondary text |
| `CarrierAccent` / `CarrierOnAccent` | Accent / text on the accent |
| `CarrierBubbleOut` / `CarrierBubbleOutText` | Sent bubble |
| `CarrierBubbleIn` / `CarrierBubbleInText` | Received bubble |
| `CarrierSuccess` / `CarrierWarning` / `CarrierDanger` | States (connected, weak signal, error) |
| `CarrierScrim` / `CarrierOnScrim` | Photo viewer background / text and icons on it |

### Fluent (default)

Uses WinUI's own resources, which already come with light and dark variants and follow the Windows
accent colour.

| Token | Maps to |
|---|---|
| Background | `Mica` (backdrop) + `SolidBackgroundFillColorBaseBrush` |
| Surface | `LayerFillColorDefaultBrush` |
| SurfaceAlt | `CardBackgroundFillColorDefaultBrush` |
| Border | `CardStrokeColorDefaultBrush` |
| TextPrimary / Secondary | `TextFillColorPrimaryBrush` / `TextFillColorSecondaryBrush` |
| Accent / OnAccent | `AccentFillColorDefaultBrush` / `TextOnAccentFillColorPrimaryBrush` |
| BubbleOut | `AccentFillColorDefaultBrush` |
| BubbleIn | `CardBackgroundFillColorDefaultBrush` |
| Success / Warning / Danger | `SystemFillColorSuccessBrush` / `…CautionBrush` / `…CriticalBrush` |
| Scrim / OnScrim | `#0A0A0A` / `#FFFFFF` in both variants (high contrast: `SystemColorWindowColor` / `…WindowTextColor`) |

- **Font:** Segoe UI Variable.
- **Corners:** 4 px on controls and 8 px on panels (the WinUI defaults).
- **Option:** "Usar a cor de destaque do Windows" (*Use the Windows accent colour*), on by default.
  When off, the accent is `#005FB8`.

### Rádio

- **Fonts:** Inter (text) and JetBrains Mono (metrics and IDs). Both OFL, bundled with the app.
- **Corners:** 4–6 px.
- **Background:** solid, no Mica.

| Token | Dark (original) | Light |
|---|---|---|
| Background | `#0D1012` | `#F4F5F4` |
| Surface | `#12171A` | `#FFFFFF` |
| SurfaceAlt | `#161B1E` | `#EBEDEC` |
| Border | `#2A3034` | `#CDD2D4` |
| TextPrimary | `#E7E9E8` | `#111518` |
| TextSecondary | `#8D9599` | `#545C60` |
| Accent | `#F5A524` | `#9A5B00` |
| OnAccent | `#1A1204` | `#FFFFFF` |
| BubbleOut / Text | `#1E2529` / `#E7E9E8` | `#E3E7E6` / `#111518` |
| BubbleIn / Text | transparent with border / `#E7E9E8` | `#FFFFFF` with border / `#111518` |
| Success | `#5FD08A` | `#1E7A45` |
| Warning | `#F5A524` | `#9A5B00` |
| Danger | `#FF7A59` | `#B3361A` |
| Scrim / OnScrim | `#0A0A0A` / `#FFFFFF` | `#0A0A0A` / `#FFFFFF` |

### Mesh

- **Font:** Manrope (OFL), bundled with the app.
- **Corners:** 14 px on cards and 18 px on bubbles.
- **Background:** solid. The dark variant may use Mica Alt.

| Token | Light (original) | Dark |
|---|---|---|
| Background | `#FFFFFF` | `#0F1716` |
| Surface | `#FAFBFB` | `#131D1C` |
| SurfaceAlt | `#F2F5F4` | `#1C2A28` |
| Border | `#E6EAEC` | `#2A3B38` |
| TextPrimary | `#17202A` | `#E8F0EE` |
| TextSecondary | `#56616B` | `#9DB0AC` |
| Accent | `#0E7C72` | `#2BB3A3` |
| OnAccent | `#FFFFFF` | `#06201D` |
| AccentSoft (selection, "Protegida" — *Protected* — badge) | `#E3F4F1` | `#173B37` |
| BubbleOut / Text | `#0E7C72` / `#FFFFFF` | `#2BB3A3` / `#06201D` |
| BubbleIn / Text | `#FFFFFF` with border / `#17202A` | `#1C2A28` / `#E8F0EE` |
| Success | `#1E9E5A` | `#4CC38A` |
| Warning | `#B45309` | `#F0A04B` |
| Danger | `#C62828` | `#FF7B72` |
| Scrim / OnScrim | `#0A0A0A` / `#FFFFFF` | `#0A0A0A` / `#FFFFFF` |

> Every text-on-background combination needs a contrast of ≥ 4.5:1 (≥ 3:1 for text of 24 px or
> larger). When you create or change a token, check the contrast in both variants.

## Settings screen (summary)

| Section | Items |
|---|---|
| **Aparência** (*Appearance*) | Visual theme (cards with a thumbnail: Fluent · Rádio · Mesh), Mode (Sistema/Claro/Escuro), Use the Windows accent colour (Fluent only), Show radio metrics on messages |
| **Dispositivo** (*Device*) | **Conexão** (*Connection*): an expander whose header shows the connection status and a *Desconectar* (*Disconnect*) button; its items are **USB** (COM port list, refresh, *Conectar*) and **Bluetooth** (Carrier devices nearby with their signal, *Conectar*; the description says when Bluetooth is off or missing). Then radio parameters (frequency, SF, BW, power, with the warning "todos os nós precisam usar a mesma configuração" — *all nodes must use the same configuration*), relay on/off, airtime limit |
| **Notificações** (*Notifications*) | *Mostrar notificações* (*Show notifications*) and *Continuar na bandeja* (*Keep in the tray*: closing the window keeps Carrier running in the notification area), both on by default |
| **Conta e segurança** (*Account and security*) | **Minha identidade** (*My identity*): without an identity, *Usar código de vínculo* (*Use link code*) and the accent *Criar identidade*. **Dispositivos vinculados** (*Linked devices*): an expander whose description names this device and its number ("nº 1 de 8"), with *Vincular novo dispositivo* (*Link new device*) and one card per linked device (name, number, date). Later: export an identity backup, delete the identity |
| **Sobre** (*About*) | App, firmware and protocol versions, with a **Novidades** (*What's new*) link; **Atualizações** (*Updates*): status line, *Procurar atualizações* or *Reiniciar e atualizar*, the *Atualizar automaticamente* switch and the channel (Beta) |

**Linking dialogs.** *Vincular novo dispositivo* (*Link new device*) shows the 26-character code
in four-character groups (monospaced, 24 px, selectable but with no copy button, so it never
reaches the clipboard), a progress ring with the countdown ("O código vale por mais 4:59" — *the
code is valid for another 4:59*) and a caption warning that whoever has the code gets the identity.
When the other device links, the code disappears and the dialog names the new device. *Usar código
de vínculo* (*Use link code*) has a monospaced code field, *Vincular* (*Link*, primary) and a
status line with a progress ring. Both use standard ContentDialog styles and theme text, so they
follow light, dark and high contrast.

When an update has been downloaded, an `InfoBar` (Informational) opens under the title bar:
**Atualização pronta** (*Update ready*), "A versão 0.2.0-beta.2 do Carrier foi baixada…", with an
accent **Reiniciar e atualizar** button and a close button. It uses the standard WinUI InfoBar
colours, so it follows light, dark and high contrast.

## Contacts screen (summary)

| Section | Items |
|---|---|
| Introduction | Explains that codes are exchanged over a trusted channel and that the safety number must be the same on both devices |
| **Meu código** (*My code*) | No identity: a card with "Criar identidade" (*Create identity*, accent button). With an identity: the address (8 hex digits, monospaced font), the read-only `carrier:v0:…` code and a "Copiar" (*Copy*) button |
| **Adicionar contato** (*Add contact*) | Nome (*Name*) and Código (*Code*) fields, an "Adicionar" (*Add*) button (disabled without an identity) and a result line (success or error) |
| **Meus contatos** (*My contacts*) | One card per contact: avatar with initials, name, address, safety number (8 groups of 5 digits, monospaced) and the verification state. Empty list: "Nenhum contato ainda." (*No contacts yet.*) |

## Conversations screen states

- **No device:** a warning InfoBar ("Nenhum dispositivo conectado" — *No device connected*) sits at
  the top of the conversation, and the device card in the list shows "Nenhum dispositivo"
  (*No device*) with a warning dot.
- **Verification:** the conversation header shows a padlock (`CarrierSuccess`) and "Criptografado
  de ponta a ponta" (*End-to-end encrypted*) when the contact has been verified; otherwise a warning
  (`CarrierWarning`) and "Chave não verificada" (*Key not verified*). The "Verificar chave"
  (*Verify key*) button opens a dialog with the safety number on two lines of 4 groups, monospaced,
  and the button "Os números são iguais" (*The numbers match*) — or "Remover verificação"
  (*Remove verification*).
- **Empty screens:** with no conversation open, the right-hand area shows an icon, a title and a
  sentence, depending on the case: "Crie sua identidade" (*Create your identity*), "Nenhum contato
  ainda" (*No contacts yet*) or "Escolha uma conversa" (*Pick a conversation*).
- **Caption under each bubble** (`CarrierTextSecondary`; failures in `CarrierDanger`):

| Bubble | Caption |
|---|---|
| Received | `HH:mm · direto` (*direct*) or `via N saltos` (*via N hops*), plus `· −NN dBm` when RSSI is available |
| Sending | `Enviando…` (*Sending…*); on a retransmission, `Reenviando (tentativa N)…` (*Resending (attempt N)…*) |
| Handed to the radio | `Enviada · aguardando confirmação` (*Sent · awaiting confirmation*) |
| Acknowledged | `Entregue` (*Delivered*) |
| No ACK after every attempt | `Sem confirmação de entrega` (*No delivery confirmation*) |
| Local failure | `Não enviada: <motivo>` (*Not sent: <reason>*) |

## Photos in a conversation

- **Photo bubble:** the image fills the bubble (`CarrierBubbleIn` or `CarrierBubbleOut` background,
  with a 4 px margin), shown at up to 2× its real size and at most 288 px wide. The caption
  includes the size: `14:02 · 2,6 KB · via 2 saltos · −108 dBm`.
- **Sending:** a thin progress bar inside the sent bubble, in `CarrierBubbleOutText`, and the
  caption `Enviando pedaço 8 de 14…` (*Sending piece 8 of 14…*) — or `Reenviando pedaço 1 de 2…`
  (*Resending piece 1 of 2…*) when fragments are missing. When it finishes, it goes back to the
  delivery caption.
- **Receiving:** below the message field, on the left, `Recebendo de Ana: pedaço 5 de 14…`
  (*Receiving from Ana: piece 5 of 14…*, `CarrierTextSecondary`) is shown while a long message
  arrives.
- **Confirmation:** the paper-clip button opens the file picker and then a dialog, "Enviar foto
  para Ana?" (*Send photo to Ana?*), with the reduced preview, the dimensions, the size, the packets
  and the seconds of airtime, and the buttons Enviar (*Send*, accent) and Cancelar (*Cancel*). The
  "Qualidade" (*Quality*) choice offers Garantida (*Guaranteed*: small JPEG, confirmed delivery),
  HD 720p and Full HD (layered AVIF, with a preview), each with its size, packets and airtime; the
  HD options are disabled at SF12.
- **Preview arriving:** for an HD photo, the received bubble first shows the preview, with the
  caption `prévia, a foto em HD ainda está chegando` (*preview, the HD photo is still arriving*),
  and swaps it for the full photo when it completes.

## Voice messages

- **Voice bubble:** the usual bubble colours, sized to its content: a play/pause button (icon in
  the bubble's text colour; accessible name "Ouvir mensagem de voz" — *Play voice message* — or
  "Pausar" — *Pause*), the waveform (12–40 rounded 3 px bars at 60 % opacity, 4–24 px tall, from the
  decoded audio) and the duration (`0:07`). While playing, a thin progress bar runs along the
  bottom. The accessible name of the bubble is "Mensagem de voz de 0:07" (*Voice message of 0:07*);
  the caption is the usual one. In the conversation list, "Mensagem de voz · 0:07".
- **Composer:** with the message field empty, the accent send button becomes a microphone, with
  the tooltip "Gravar mensagem de voz" (*Record a voice message*).
- **Recording bar:** replaces the composer while recording, on `CarrierSurfaceAlt` with a
  `CarrierBorder` outline and 8 px corners: Discard (✕, subtle, Esc), a 10 px dot in
  `CarrierDanger`, the time against the limit (`0:04 / 0:30`), a 120 px microphone-level bar, the
  cost on the right (`617 B · 3 pacotes`, `CarrierTextSecondary`; `CarrierWarning` above 7 packets;
  the tooltip names the codec) and the accent send button (Enter).

### Photo viewer

Clicking a photo (or pressing Enter/Space while it has focus; accessible name "Foto de 1280 × 800
pixels, 18,8 KB" — *Photo of 1280 × 800 pixels, 18.8 KB*) opens the photo on top of the
Conversations screen:

- **Background:** `CarrierScrim`, opaque and dark in both modes, because photos are best judged
  against a dark background. Text and icons in `CarrierOnScrim`. In high contrast, the system
  colours.
- **Top bar:** on the left, the sender ("Você" — *You* — or the contact's name) and the position
  (`3 de 4` — *3 of 4*), with the date, dimensions and size below
  (`08/12 20:27 · 1280 × 800 · 18,8 KB`). On the right, icon-only buttons with tooltips: Zoom out,
  the percentage, Zoom in, Save as… and Close.
- **Image:** opens fitted to the window, never above 100 % (small photos are not blurred).
  Ctrl + mouse wheel, pinch and the buttons zoom from 10 % to 800 %; a double-click toggles between
  fit-to-window and 100 % at the clicked point.
- **Navigation:** side arrows (Previous photo / Next photo) step through the conversation's photos
  and disappear at either end.
- **Keyboard:** Esc closes, ← → change photo, Ctrl + + / Ctrl + − zoom, Ctrl + 0 returns to
  fit-to-window and Ctrl + S saves. Focus starts on Close and returns to the message field.
