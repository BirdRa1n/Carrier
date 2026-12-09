# iOS app design

The iOS app (D-026) follows the same rules as the macOS app ([MACOS.md](MACOS.md)): native look, no
theme switcher, system colours only, and the same captions and states as Windows
([THEMES.md](THEMES.md)). There is no design canvas for iOS yet; this page is the reference.

> UI text is in Brazilian Portuguese. Strings quoted below are shown exactly as they appear in the
> app, followed by an English gloss in *italics* where it helps.

## Structure

| Tab | Contents |
|---|---|
| **Conversas** (*Conversations*) | Device status row on top (tap → Dispositivo), then the conversations sorted by the latest message, with search, unread dot, swipe to delete or mark as read |
| **Contatos** (*Contacts*) | My code (QR, address, code, "Copiar", "Compartilhar"), "Adicionar contato" (*add contact*: "Ler QR code", paste, name), my contacts with safety numbers |
| **Dispositivo** (*Device*) | Connection status and airtime, nearby Carrier devices over Bluetooth, radio settings, relay, packet counters and neighbours |
| **Ajustes** (*Settings*) | Address, **Dispositivos vinculados** (*Linked devices*: the linked devices, "Vincular novo dispositivo" and a footer naming this iPhone and its number), notification and permission shortcuts, "Sobre" (*about*), "Apagar identidade…" |

Without an identity the app shows a welcome screen with **Criar identidade** (*create identity*)
and, below it, **Já uso o Carrier em outro dispositivo** (*I already use Carrier on another
device*), which opens *Usar código de vínculo*: a monospaced field, **Ler QR code** (*Scan QR code*)
and **Vincular** (*Link*). The sheet stays open while the tabs replace the welcome screen. The
linking sheets are shared with macOS (see MACOS.md, D-030).

## Conversation screen

- The title shows the contact's name and, below it, "Verificado" or "Chave não verificada"
  (*key not verified*); tapping it, or the ⓘ button, opens **Detalhes** (*details*: path, safety
  number, network) as a sheet.
- A capsule at the top of the history says the conversation is end-to-end encrypted; when the key
  is not verified, tapping it opens the key verification sheet.
- "Nenhum dispositivo conectado" (*no device connected*) appears as a glass capsule under the title
  with **Conectar**, which opens the Dispositivo tab.
- Composer, from left to right: photo button (`PhotosPicker`), text field, then the microphone when
  the field is empty or the send button when it is not. The byte and packet count floats above the
  composer while typing, orange when the text needs more than one packet.
- Recording replaces the composer: discard, blinking dot, elapsed / limit, level meter, bytes and
  packets with the Codec 2 rate, send.
- Photo quality is chosen in a sheet ("Garantida", "HD 720p", "Full HD") with size, packets and
  airtime, as on macOS. Tapping a photo opens it full screen (pinch or double tap to zoom, share).
- Text bubbles can be copied from the context menu.

## Look

- **Liquid Glass on iOS 26+.** The composer controls, the byte counter, the recording bar and the
  banners use `glassEffect`; prominent buttons use `.glassProminent`. On iOS 17–18 they use
  `.regularMaterial` with a hairline and `.borderedProminent`. The helpers are in
  `apps/apple/iOS/Carrier/Components.swift`.
- Sent bubbles use the accent colour, received bubbles `secondarySystemBackground`.
- The icon is the same mark as on macOS and Windows, full bleed for the iOS mask
  (`apps/apple/iOS/make-icon.swift`).

## Notifications

A message that arrives while its conversation is not on screen raises a notification with a
**Responder** (*reply*) action, and the app icon badge counts conversations with unread messages.
Tapping the notification opens the conversation.
