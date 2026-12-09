# Carrier architecture

## Goal

An **internet-free** messenger that works over LoRa radio. Each person has:

- an **app** (Windows first; Android and Apple platforms later), which holds the conversations,
  the keys and the user interface;
- a **LoRa device** (an ESP32 or ESP8266 with a Ra-01/SX1278 module at 433 MHz), connected to the
  app over USB serial or BLE.

Messages are **end-to-end encrypted**. The devices form a **mesh**: anyone nearby helps carry
other people's messages, without being able to read them.

## Components

```
┌──────────────────────┐   serial / BLE   ┌───────────────────────┐   LoRa   ┌───────────────┐
│ App (native)         │ ◄──────────────► │ LoRa device           │ ◄──────► │ Other nodes   │
│ • chat interface     │    host link     │ • radio modem         │   mesh   │ (relays)      │
│ • identity, keys     │  (PROTOCOL §3)   │ • mesh relay          │  (§4)    └───────────────┘
│ • E2E encryption (§5)│                  │ • no keys             │
│ • history            │                  │ • queue and airtime   │
│ • fragmentation, ACKs│                  │                       │
└──────────────────────┘                  └───────────────────────┘
```

### App (the "brain")

- Creates and stores the identity (Ed25519 + X25519) and the contacts.
- Derives the key for each conversation, encrypts and decrypts.
- Splits images and long texts into fragments, tracks ACKs and retransmits whatever is missing.
- Stores the history locally.
- Configures the device's radio and shows the state of the network.

### Device (the "modem + relay")

- Transmits the packets the app hands it, and delivers to the app the packets addressed to it.
- Relays other people's packets (managed flooding with TTL and deduplication).
- **Never** holds keys and **never** decrypts. It reads only the cleartext header.
- Works as a relay even with no app connected.

### Why this split

| Decision | Reason |
|---|---|
| Cryptography in the app | If the device is lost or stolen, there is nothing to extract. Keys live in the operating system's secure storage |
| Mesh in the firmware | The network keeps working with the phone switched off. A lone ESP on a high spot becomes a relay |
| Cleartext header | Relays need the destination, the ID and the TTL to route. The cost is that metadata is visible (see [SECURITY.md](SECURITY.md)) |

## Repository

```
carrier/
├── apps/
│   ├── windows/        WinUI 3 / C# (.NET): the first app
│   ├── android/        Kotlin / Jetpack Compose (planned)
│   └── apple/          Swift / SwiftUI: macOS (beta) and iOS (beta, Bluetooth only)
├── firmware/
│   ├── common/         shared PlatformIO library (framing, header, mesh)
│   ├── esp32/          serial + BLE
│   └── esp8266/        serial only (WeMos D1 R1 or R2)
├── protocol/
│   ├── PROTOCOL.md     source of truth for every wire format
│   └── test-vectors/   vectors that every app and the firmware must pass
├── hardware/           wiring, pinouts, photos
└── docs/               architecture, decisions, security, design
```

## Main flows

**Sending text:**

1. The app encrypts the text with the conversation key and builds the packet (§4 and §5).
2. The app sends `TX` to the device, which transmits it.
3. Relays forward it until the TTL runs out.
4. The destination device delivers it to its app with `RX`, and that app decrypts it.
5. The destination app replies with an encrypted ACK, and the sender marks the message as
   "Entregue" (*Delivered*).

**Sending a photo:**

1. The app shrinks the photo (longest side of at most 192 px, JPEG re-encoded without metadata,
   3 KB target) and shows the cost (packets and seconds of airtime) before sending.
2. It splits the result into fragments of up to 222 bytes, all with the same `msg_id`, and
   encrypts each one.
3. The destination acknowledges with a bitmap of the fragments it received.
4. The sender retransmits only the missing ones.
5. The UI shows progress on both sides ("Enviando pedaço 8 de 15…" — *Sending piece 8 of 15…*;
   "Recebendo de Ana: pedaço 5 de 15…" — *Receiving from Ana: piece 5 of 15…*).

Larger photos are sent as layered HD images over the STREAM packet type: a small preview first,
then the HD layer, both protected by an erasure code (see [PROTOCOL.md §5.7](../protocol/PROTOCOL.md#57-stream-layered-image-with-error-correction)
and decisions D-015/D-016 in [DECISIONS.md](DECISIONS.md)).

**First contact:**

1. The two people exchange public keys by QR code or text code, in person or over another channel.
2. Both compare the safety number.
3. The conversation key is derived locally. None of this goes over the radio.

## Physical limits (to set expectations)

| Setting | Typical range | ~3 KB photo |
|---|---|---|
| SF7 | hundreds of metres | ~10 s |
| SF9 (default) | medium | ~30 s |
| SF12 | kilometres | 2 to 3 min |

Text arrives practically instantly. The 433 MHz band has power and airtime limits. Check the
Anatel regulations (or your local regulator's).
