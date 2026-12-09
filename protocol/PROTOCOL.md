# Carrier Protocol — v0 (draft)

> **Status:** v0 draft. It may still change without backward compatibility. Every change to this
> file must also update `protocol/test-vectors/` and the history table at the end of this document.
>
> This document is the **source of truth**. The firmware (C++) and every native app
> (C#, Kotlin, Swift) implement exactly what is written here.

## 1. Overview

```
[Windows/Android/iOS app] ⇄ host link ⇄ [LoRa device] ~~ LoRa radio (mesh) ~~ [Device] ⇄ [App]
          (USB serial or BLE)          (ESP32/ESP8266 + Ra-01)
```

The protocol has independent layers:

| Layer | Between | Section |
|---|---|---|
| **Host link** | App ⇄ device | §3 |
| **Radio packet** | Device ⇄ device (across the mesh) | §4 |
| **Encrypted content** | App ⇄ app (end to end) | §5 |

Core principle: **the device never holds keys and never decrypts anything.** It only reads the
cleartext header of a radio packet in order to route it. All cryptography happens in the apps.

## 2. Conventions

- Multi-byte integers are **little-endian**.
- `u8/u16/u32` = unsigned; `i8/i16` = signed.
- Addresses are 4 bytes (`u32`). In the UI they are shown in uppercase hexadecimal (`A3F2091C`);
  the short form (`A3F2`) is for display only.
- Maximum radio packet size: **255 bytes** (the SX127x limit).

## 3. Host link (app ⇄ device)

### 3.1 Transport

| Transport | Boards | Details |
|---|---|---|
| USB serial | ESP32 and ESP8266 | 115200 baud, 8N1 |
| Classic Bluetooth SPP | — | Reserved. On Windows it shows up as a COM port; it uses the same serial framing |
| BLE | ESP32 only (the ESP8266 has no Bluetooth) | GATT service below |

**BLE (GATT):**

| Item | UUID |
|---|---|
| Carrier service | `264f7996-024e-435b-8627-302907c86e2a` |
| RX (app writes, *write without response*) | `cf05f6f3-8890-4985-b400-c980ed9f8ffb` |
| TX (device notifies) | `32ca8eb7-5f9c-4e0f-bd21-2814293b4520` |

BLE carries the same bytes as the serial link (COBS frames terminated by `0x00`). A frame may
arrive split across several writes or notifications: the receiver accumulates bytes until it
sees the `0x00`.

### 3.2 Framing

Each frame is **COBS**-encoded and terminated by the byte `0x00`. Once decoded:

| Offset | Size | Field |
|---|---|---|
| 0 | 1 | `cmd`: command or event code |
| 1 | 1 | `seq`: sequence number chosen by the app; the response echoes the same `seq`. Spontaneous events use `seq = 0` |
| 2 | n | `payload` |
| 2+n | 2 | `crc`: CRC-16/CCITT-FALSE (poly `0x1021`, init `0xFFFF`, no reflection, xorout `0x0000`) over `cmd..payload`, little-endian |

A decoded frame is at most **320 bytes**. A frame with an invalid CRC is discarded, and the
device replies with `ERROR` code `1`.

### 3.3 Commands and responses

App → device uses `0x01–0x3F`. The response uses `cmd | 0x80` with the same `seq`.

| Cmd | Name | App payload | Response | Response payload |
|---|---|---|---|---|
| `0x01` | HELLO | `proto_version u8` | `0x81` INFO | `proto_version u8`, `hw u8` (1 = ESP32, 2 = ESP8266), `node_id u32`, `caps u8` (bit0 = BLE, bit1 = relay), `max_packet u8`, `fw_version` (u8 length + UTF-8) |
| `0x02` | SET_ADDRESSES | `count u8`, `count × u32` | `0x82` OK | `status u8` |
| `0x03` | SET_RADIO | `RadioConfig` struct (§3.5) | `0x83` OK | `status u8` |
| `0x04` | GET_RADIO | — | `0x84` RADIO | `RadioConfig` |
| `0x05` | TX | complete radio packet (§4), ≤ 255 bytes | `0x85` TX_RESULT | `status u8`, `airtime_ms u16`. Sent **after** the transmission |
| `0x06` | GET_STATS | — | `0x86` STATS | `uptime_s u32`, `rx u32`, `tx u32`, `relayed u32`, `dup_dropped u32`, `airtime_ms_1h u32` |
| `0x07` | SET_RELAY | `enabled u8` | `0x87` OK | `status u8` |
| `0x08` | GET_NEIGHBORS | — | `0x88` NEIGHBORS | `count u8`, `count ×` {`node_id u32`, `rssi i16`, `snr_q i8`, `last_seen_s u16`} |

`SET_ADDRESSES` tells the device which addresses belong to the connected app. Packets addressed
to them are delivered to the app. The list is lost when the app disconnects.

- The **1st address** is always the **user's own address**. A packet for it is delivered and
  **not** relayed.
- The **others** are **group addresses**. A packet for one of them is delivered **and** relayed,
  because other members may be further along.
- `count = 0` clears the list.

### 3.4 Spontaneous events (device → app, `seq = 0`)

| Cmd | Name | Payload |
|---|---|---|
| `0xA0` | RX | `rssi i16` (dBm), `snr_q i8` (SNR × 4), complete radio packet |
| `0xA1` | LOG | `level u8` (0 = debug, 1 = info, 2 = warning, 3 = error), UTF-8 text |
| `0xBF` | ERROR | `code u8`, `ref_seq u8` |

`status` and `ERROR` codes: `0` ok, `1` invalid CRC, `2` unknown command,
`3` invalid parameter, `4` queue full, `5` airtime limit reached, `6` radio failure.

### 3.5 `RadioConfig`

| Field | Type | v0 default |
|---|---|---|
| `freq_hz` | u32 | 433000000 *(check Anatel regulations)* |
| `bw_hz` | u32 | 125000 |
| `sf` | u8 | 9 (7–12) |
| `cr` | u8 | 5 (4/5; ranges from 5 to 8) |
| `tx_power_dbm` | i8 | 14 |
| `sync_word` | u8 | `0x12` (private network) |
| `preamble` | u16 | 8 |

All nodes in a mesh must use the same `RadioConfig`.

## 4. Radio packet (device ⇄ device)

### 4.1 Header (always in cleartext, 15 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 1 | `ver_type`: high nibble = version (`0`); low nibble = type (§4.2) |
| 1 | 1 | `flags`: bit0 `ACK_REQ`, bit1 `FRAG`, bit2 `ENCRYPTED`, bits 3–7 reserved (0) |
| 2 | 1 | `ttl_hops`: high nibble = remaining TTL; low nibble = hops taken so far |
| 3 | 4 | `src`: source address (user) |
| 7 | 4 | `dst`: destination address (user or group); `0xFFFFFFFF` = broadcast |
| 11 | 4 | `msg_id`: the sender's counter, inside the sending device's range (§5.4) |

If `FRAG` is set, the header is immediately followed by `frag_idx u8` (starting at 0) and
`frag_count u8` (1–255). The body comes next.

**Only relays change `ttl_hops`.** No other byte of the packet changes along the way.

### 4.2 Types

| Type | Name | Body |
|---|---|---|
| `0x1` | DATA | Encrypted (§5). Text message, image, etc. |
| `0x2` | ACK | Encrypted (§5). End-to-end acknowledgement |
| `0x3` | BEACON | Cleartext: `node_id u32`, `caps u8`, `count u8`, `count × u32` with the addresses served |
| `0x4` | STREAM | Encrypted (§5). One symbol of a layered image (§5.7) |
| `0x5–0xF` | — | Reserved |

### 4.3 Relay rules (firmware)

1. Discard if the version ≠ 0 or if the packet is shorter than the header.
2. **Deduplicate** on the key `(src, msg_id, type, frag_idx)`, with a cache of at least 128 entries
   and a 10-minute lifetime. A duplicate packet counts towards `dup_dropped` and is discarded, with
   one exception: if `dst` is the connected user's address (the 1st one in `SET_ADDRESSES`, §3.3),
   the duplicate is **delivered to the app again** (and never relayed). This lets the destination
   app see a retransmission from a sender whose ACK was lost, and acknowledge it again (§5.6). The
   delivered copy does not count towards `dup_dropped`.
3. **Deliver to the app** (`RX` event) if `dst` is one of the app's addresses, if it is broadcast,
   or if the type is BEACON.
4. **Relay** if relaying is enabled, the TTL is greater than 0, and `dst` is not the connected
   user's address (the 1st address in `SET_ADDRESSES`, §3.3): TTL − 1, hops + 1, then transmit
   after a random delay. In v0 the delay is between 50 and 500 ms; the weaker the received signal,
   the shorter the delay, so that the most distant nodes forward first.
5. Respect the airtime limit. If the packet does not fit, discard it and log it. In v0 the limit is
   a **build-time constant**, defaulting to 10% (360 s per rolling hour). A command to configure it
   is left for a future version.
6. Send a BEACON every 15 min, with ±2 min of random jitter. In the node's own BEACON,
   `src = node_id`, `dst = 0xFFFFFFFF` and `msg_id` comes from a node counter. A BEACON does not
   request an ACK and is not encrypted.

The default TTL used by the apps is **3**, and the maximum is 15.

## 5. Encrypted content (app ⇄ app)

### 5.1 Identity

- Each user generates an **Ed25519** key pair (signing) and an **X25519** key pair (key exchange).
- **User address** = the first 4 bytes of `SHA-256("carrier/v0/addr" || ed25519_pub || x25519_pub)`,
  read as a little-endian `u32`.
- Private keys never leave the app and are kept in the operating system's secure storage
  (see `docs/SECURITY.md`).

### 5.2 Contact exchange

Out of band: by QR code, or as the text `carrier:v0:<base32(ed25519_pub || x25519_pub)>`.
The base32 is RFC 4648 (alphabet `A–Z2–7`), written in uppercase and **without** `=` padding
(103 characters). Readers accept lowercase and ignore spaces and line breaks.
The **safety number** is computed as follows:

1. For each person, build `ed25519_pub || x25519_pub`, and concatenate the two in lexicographic order.
2. Compute `SHA-512("carrier/v0/safety" || concatenated)` and take the first 40 bytes.
3. Split them into 8 blocks of 5 bytes. Each block, read as a big-endian integer, `mod 100000`,
   becomes a group of 5 digits.
4. Result: 8 groups of 5 digits, identical on both devices.

### 5.3 Conversation key

- **Direct conversation:** `k = HKDF-SHA256(ikm = X25519(my_priv, their_pub), salt = SHA-256(pubA || pubB), info = "carrier/v0/dm", L = 32)`,
  where `pubA` and `pubB` are the X25519 keys in lexicographic order.
- **Group:** a random 32-byte key, distributed through encrypted direct messages. The group
  address is the first 4 bytes of `SHA-256("carrier/v0/group" || group_key_id)`.

### 5.4 Cipher

- **AEAD:** ChaCha20-Poly1305 (IETF), with a 16-byte tag.
- **Nonce (12 bytes):** `src u32 || msg_id u32 || frag_idx u8 || type u8 || 0x00 0x00`.
  The app keeps `msg_id` as a **per-identity counter, persisted to disk**, that never repeats.
  All fragments of a message share the same `msg_id`.
- **`msg_id` ranges.** One identity may run on up to 8 devices (D-027), so each device owns a
  range, with its `device_index` (0–7) in the top 3 bits: `msg_id = device_index << 29 | counter`.
  - The counter starts at 1. Counter 0 is never used, and counter 2²⁹ − 1 marks the range as
    exhausted, so a device uses counters 1 to 2²⁹ − 2 (about 536 million values) and never hands
    out a `msg_id` outside its range. An exhausted range needs a free `device_index` or a new
    identity.
  - A new identity is device 0. An identity created before this rule keeps its stored counter, and
    its `device_index` is that counter's top 3 bits.
  - **Restoring a backup** moves the counter forward by **2²⁴** inside the same range, because the
    device may have sent ids after the backup was made. If that passes the end of the range, the
    restore needs a free `device_index` or a new identity.
  - Receivers must not assume that the `msg_id` values of one `src` increase: devices that share an
    identity send from different ranges.
- **AAD:** the header (§4.1), plus `frag_idx` and `frag_count` when present, **with the
  `ttl_hops` byte set to zero**, since relays change it.
- Body on air = `ciphertext || tag`.

Usable space per packet: 255 − 15 (header) − 16 (tag) = **224 bytes**, or **222 bytes** with fragmentation.

**Building the packets of a DATA message:** if the decrypted content (§5.5) fits in 224 bytes, it
goes in a single packet, with `flags = ACK_REQ | ENCRYPTED` and no fragment fields. Otherwise it is
cut into 222-byte pieces (the last one may be shorter), with `flags = ACK_REQ | FRAG | ENCRYPTED`
and `frag_count = ceil(length / 222)`.

STREAM packets (§5.7) also use `FRAG`, but with a different meaning: the `frag_idx`/`frag_count`
pair numbers the packets of a **burst**, and each burst has its own `msg_id`. This way the nonce
never repeats and the deduplication in §4.3 works without any firmware change.

### 5.5 Decrypted content of a DATA message

Fragments are decrypted one by one and concatenated in order. The result is:

| Field | Type |
|---|---|
| `content_type` | u8: `0x01` text, `0x02` image, `0x03` group invite, `0x04` read receipt, `0x05` voice |
| data | depends on the type |

- **Text:** UTF-8.
- **Image:** `mime u8` (1 = JPEG, 2 = WebP, 3 = AVIF), `width u16`, `height u16`, and the bytes of
  the image file, up to the end of the content.
  - `width` and `height` are the pixel dimensions of the image as sent, from 1 to 4096. The
    destination discards the message if they are 0 or greater than 4096, or if `mime` is unknown.
  - In v0 the sender **sends JPEG** (baseline). Every app must be able to display JPEG; WebP is
    optional on the receiving side.
  - The sender **shrinks the image before sending**: a target of at most 3 KB (about 14 packets)
    and a longest side of at most 192 px. The whole content fits in 255 fragments (56,610 bytes),
    but large images cost minutes of airtime; the app should show the cost before sending.
  - Photos larger than that are sent in layers over STREAM (§5.7), as **AVIF** (`mime = 3`).
    Anyone implementing §5.7 must be able to display AVIF.
  - The image is **re-encoded** from its pixels, with no metadata (EXIF, GPS, file name).
- **Voice:** `codec u8`, `mode u8`, `frame_count u16`, then `frame_count` codec frames of fixed
  size, back to back, up to the end of the content.
  - `codec = 1` is [Codec 2](https://github.com/drowe67/codec2) (LGPL-2.1): 8 kHz mono speech,
    the same codec used by digital voice radio (FreeDV, M17). `mode` is the Codec 2 mode number:

    | `mode` | Codec 2 mode | Bit rate | Frame | Bytes per frame |
    |---|---|---|---|---|
    | 5 | 1200 | 1200 bit/s | 40 ms (320 samples) | 6 |
    | 8 | 700C | 700 bit/s | 40 ms (320 samples) | 4 (28 bits, padded) |

    Each frame is the output of `codec2_encode` as is (`codec2_bytes_per_frame` bytes, unused
    low-order bits of the last byte set to zero). The duration is `frame_count × 40 ms`.
  - The destination discards the message if `codec` or `mode` is unknown, if `frame_count` is 0,
    or if the content length is not exactly `4 + frame_count × bytes_per_frame`.
  - Limits for v0: at most **30 s** (750 frames). The sender uses mode **1200** at SF7–SF10 and
    **700C** at SF11–SF12, where it also limits messages to **15 s**. 10 s of voice is a content of 1,505
    bytes (7 packets) in 1200 and 1,005 bytes (5 packets) in 700C. The app should show the length and the
    packet count while recording.
  - Voice is sent like any other content (§5.4, §5.6): fragments with ACK and retransmission of the
    missing ones. Every app must be able to decode both modes.

### 5.6 ACK

Decrypted content: `acked_msg_id u32`, `status u8` (0 = complete, 1 = fragments missing,
2 = request for STREAM symbols, §5.7), and, if `status = 1`, a bitmap of `ceil(frag_count / 8)`
bytes with the fragments received: fragment `i` is bit `1 << (i % 8)` of byte `i / 8`.

**ACK header:** type `ACK`, `flags = ENCRYPTED` (no `ACK_REQ` and no `FRAG`), `src` = the
acknowledger, `dst` = the sender of the DATA, and `msg_id` taken from the **acknowledger's
counter** (§5.4). It is encrypted with the same conversation key.

**When to acknowledge:**

- when the message is complete, one ACK with `status = 0`;
- if the message was already complete (the sender repeated it because the ACK was lost), another
  ACK with `status = 0`. The app receives every copy that arrives through the mesh (§4.3, rule 2),
  so it sends **at most one repeated ACK per message per airtime of a 255-byte packet + 1 s**;
- if only some of the fragments arrived and the channel has been silent for a while (Windows uses
  2 × the airtime of a 255-byte packet + 2 s), one ACK with `status = 1` and the bitmap.

The sender retransmits only the missing fragments. The ACK timeout is proportional to the
estimated airtime × (TTL + 1). For groups, no ACK is requested in v0.

An app that receives an unknown `status` ignores the ACK.

### 5.7 STREAM: layered image with error correction

For photos larger than the one in §5.5, the content is sent in **layers**: layer 0 is a small
preview that almost always arrives, and layer 1 is the high-resolution image. Each layer is
protected by an erasure code: the destination rebuilds the layer from **any** `K` symbols it
receives, regardless of which ones were lost. There is no per-packet ACK: the sender sends a
burst, and at the end the destination asks only for the **number** of symbols still missing.

**Layer data.** Each layer is a complete §5.5 content (`content_type = 0x02`, `mime`, `width`,
`height` and the file), of at most 54,570 bytes (255 × 214). The destination shows the largest
layer it managed to decode. Recommendation for v0:

| Layer | Content | Repair |
|---|---|---|
| 0 · preview | AVIF of up to ~2 KB, longest side 320 px | 50% of `K` |
| 1 · HD | AVIF at the size of the chosen mode (HD 720p ≈ 17 KB, Full HD ≈ 31 KB) | 25% of `K` |

The app may tune the repair ratio to the loss it measures on the link. HD modes should not be
offered at SF12, because of the airtime.

**Symbols.** `T = 214` bytes. The layer is split into `K = ceil(layer_len / 214)` source symbols,
and the last one is padded with zeros. The code is **systematic Reed-Solomon with a Cauchy matrix
over GF(2⁸)** (polynomial `x⁸ + x⁴ + x³ + x² + 1`, `0x11D`):

- the symbol with `esi < K` is the source symbol `S[esi]` itself;
- the repair symbol with `esi = e`, where `K ≤ e ≤ 255`, is `R[e] = Σ_{j<K} inv(e ⊕ j) · S[j]`,
  byte by byte, with sum = XOR and product and inverse in GF(2⁸).

Since `e ≥ K > j`, the term `e ⊕ j` is never zero. Any set of `K` distinct symbols forms an
invertible matrix (systematic Cauchy), so the destination decodes by solving the system with
Gaussian elimination. Limit: `K + repair ≤ 256` per layer.

**STREAM packet.** Header (§4.1) with type `STREAM`, `flags = FRAG | ENCRYPTED` (no `ACK_REQ`), a
new `msg_id` from the sender's counter for each burst, `frag_idx` = position in the burst and
`frag_count` = size of the burst (1–255). Nonce and AAD follow §5.4. Decrypted content, always
222 bytes:

| Field | Type |
|---|---|
| `stream_id` | u32: the `msg_id` of the first burst, which identifies the photo |
| `layer` | u8: low nibble = layer index; high nibble = number of layers − 1 |
| `esi` | u8: index of the symbol within the layer (0–255) |
| `layer_len` | u16: size in bytes of the layer data |
| symbol | 214 bytes |

Every packet is self-describing: the destination does not need to receive any particular packet
to get started.

**Sending.** The first burst carries, in order, all the symbols of layer 0 (`esi` from 0 to
`K₀ + R₀ − 1`) and then those of layer 1. A burst has at most 255 packets, but senders **should** use bursts of at most **16** packets
(see *Sharing the channel*); the photo continues in further bursts, each with another `msg_id`.
The airtime limit of §4.3 still applies to every node.

**Sharing the channel.** LoRa is half-duplex: a node that is transmitting hears nothing. A photo
takes minutes, so without pauses everything the other side sends in the meantime (a text, an ACK)
is lost and its retries run out. Two rules keep the channel shared:

1. **The sender listens between bursts.** After each burst it stays silent for a *listen window*
   of 2 × the airtime of a 255-byte packet + 1 s, extended while it keeps hearing packets, up to
   twice the window. The window is shorter than the silence of the `status = 1` rule, so the
   destination does not take it for the end of a round.
2. **Everyone else waits for the burst to end.** A node that hears a fragment (`FRAG`) with
   `frag_idx < frag_count − 1` holds its own transmissions (messages, ACKs) until the burst's last
   packet arrives, or until the time the rest of the burst should take
   (`(frag_count − 1 − frag_idx)` × the airtime of a 255-byte packet + 0.5 s), and then sends in
   the window. It never waits longer than 16 packet airtimes + one window.

A NACK that arrives in a listen window before the round is over is stale (more symbols are still
coming); the sender ignores it and waits for the one sent after the round's last burst. An ACK
with `status = 0` that arrives in a window ends the transfer right away.

**Symbol request (NACK).** When the channel has been silent for the same time as in the
`status = 1` rule (§5.6), the destination replies with an ACK with `status = 2`:

| Field | Type |
|---|---|
| `acked_msg_id` | u32: the `stream_id` |
| `status` | u8: `2` |
| `need` | `layers × u8`: how many symbols are still missing in each layer (0 = decoded) |

The sender answers with a new burst (new `msg_id`) carrying, for each layer with `need > 0`,
`need + 2` repair symbols it has not sent yet. If it runs out of free `esi` values, it starts over
from 0, and the destination ignores symbols it already has. When every layer is decoded, the
destination sends an ACK with `status = 0` and `acked_msg_id = stream_id`.

The destination only acknowledges or requests symbols **while the channel is clear**: right after
the last packet of a burst (`frag_idx = frag_count − 1`) or after the silence of the `status = 1`
rule. It usually decodes before the end of the burst, but the sender is still transmitting and
hears nothing in the meantime. Copies that arrive after the photo is complete are acknowledged
again in the same way, at most once per airtime of a 255-byte packet + 1 s.

If the sender receives neither a NACK nor an ACK within the §5.6 timeout, it sends a burst of 2
repair symbols of the last layer, to prompt a reply. It gives up after 4 consecutive attempts with
no reply. A preview that is already displayed remains valid even if the HD layer never completes.

## 6. Open questions

- No *forward secrecy* in v0: the conversation key is static. Consider a ratchet (such as the Double Ratchet) for v1.
- Cleartext addresses reveal **who talks to whom** to anyone listening to the radio. Consider rotating addresses.
- 4-byte address collisions: rare, but possible. The app should detect a collision and warn the user.
- The BEACON is not signed in v0 and reveals who is present in the area.
- The frequency and power allowed by Anatel in the 433 MHz band are still to be confirmed.

## 7. Device linking (app ⇄ app, local network)

One identity can run on up to 8 devices (D-027, [docs/MULTI-DEVICE.md](../docs/MULTI-DEVICE.md)).
Linking copies the identity from a device that has it (the **linked device**) to one that does not
(the **new device**), over the local network, while both are near each other. Nothing goes over
LoRa or the internet. This section does not touch the radio formats of §3–§5.

### 7.1 Link code

- The linked device creates a random 16-byte `link_secret`, valid for **5 minutes** and **one** successful
  link, and shows it as a QR code and as the text `carrier-link:v0:<base32(link_secret)>`
  (RFC 4648, uppercase, no padding: 26 characters). Readers accept lowercase and ignore spaces,
  dashes and line breaks, so the app may show the 26 characters in groups.
- The code carries **no** address, name, IP or key. Whoever knows it can take the identity, so the
  app shows it only on request and hides it when linking ends.

### 7.2 Discovery (UDP)

Values derived from `link_secret` with keyed BLAKE2b (`crypto_generichash`, key = `link_secret`):

- `disc_key = BLAKE2b(key, "carrier/v0/link-disc", out = 32)`
- `port = 49152 + (u16 BE of the first 2 bytes of BLAKE2b(key, "carrier/v0/link-port", out = 32)) mod 16384`

The linked device listens for TCP on `port` and, every 2 s while the code is valid, broadcasts a
32-byte UDP datagram to `port` on each local IPv4 network (limited and directed broadcast):

`announcement = nonce (16 random bytes) || BLAKE2b(key = disc_key, nonce, out = 16)`

The new device listens on UDP `port`, ignores every datagram whose tag does not match, and opens a
TCP connection to the source address of the first valid one, on `port`. The datagram has no
version, type or name: to anyone without the code it is 32 random bytes.

### 7.3 Session

The new device is the initiator, the linked device the responder.

1. Each side creates an ephemeral X25519 key pair. The initiator sends its 32-byte public key
   `e_i`; the responder replies with `e_r`.
2. `ikm = X25519(my_ephemeral_private, their_ephemeral_public)`; an all-zero result closes the
   connection.
3. `k_i2r || k_r2i = HKDF-SHA256(ikm, salt = link_secret, info = "carrier/v0/session" || e_i || e_r, L = 64)`.
4. Every message is a **frame**: `length u32 BE || ChaCha20-Poly1305(key, nonce, aad = length, plaintext)`,
   where `length` is the size of the ciphertext with its 16-byte tag, `key` is the key of the
   sender's direction and `nonce = 0x00000000 || n u64 BE`, with `n` counting the frames sent in
   that direction from 0. A plaintext is at most 4 MiB.
5. A frame that fails to decrypt, an unexpected message or 30 s without a frame closes the
   connection **silently**. A connection without the code learns nothing and sees no error text.
   The linked device keeps listening after a failed connection, until the code expires or one link
   succeeds.

Only someone who knows `link_secret` derives the keys, so the session authenticates both sides;
the ephemeral keys keep a recorded session unreadable even if the code leaks later.

### 7.4 Messages

Plaintext = `type u8 || body`. Strings are `u8 length || UTF-8`.

| Type | Name | Direction | Body |
|---|---|---|---|
| `0x01` | HELLO | both, first | `version u8` (0), `role u8` (0 = new device, 1 = linked device), `name` (≤ 64 bytes, e.g. "PC do escritório") |
| `0x02` | IDENTITY | linked → new | `ed25519_seed` (32), `x25519_private` (32), `sync_key` (32), `device_index u8` |
| `0x03` | SNAPSHOT | linked → new | UTF-8 JSON (§7.5) |
| `0x04` | MEDIA | linked → new | `name` (the file name used in SNAPSHOT), then the file's bytes |
| `0x05` | DONE | linked → new | — |
| `0x06` | LINKED | new → linked | — |
| `0x07` | REFUSED | both | `reason u8`: 1 = the new device already has an identity, 2 = no free `device_index`, 3 = wrong role or version |

Order: both send HELLO; the linked device sends IDENTITY, SNAPSHOT, every MEDIA and DONE; the new
device stores the identity and everything else, then sends LINKED; both close.

- The linked device picks the lowest `device_index` that it has not used itself and has not given
  to another device, and marks it as taken **before** it sends IDENTITY, so an index is never given
  twice (§5.4), even if the link then fails.
- `sync_key` is the 32-byte key the linked devices will use to find and authenticate each other
  for syncing ([docs/MULTI-DEVICE.md](../docs/MULTI-DEVICE.md)). The first device to link creates it.
- The new device starts its `msg_id` counter at `device_index << 29 | 1`.
- The new device discards a MEDIA file that SNAPSHOT does not name, and stores every file under a
  new random name, never the sender's (as for received photos).
- The device names travel only inside the session and are shown only on the user's own devices.

### 7.5 SNAPSHOT

```json
{
  "devices": [{ "index": 0, "name": "PC do escritório" }],
  "contacts": [{ "name": "Ana", "keys": "<hex of ed25519_pub || x25519_pub>", "verified": true, "added": 1765300000000 }],
  "messages": [{
    "contact": 305419896, "outgoing": true, "time": 1765300000000, "msg_id": 17,
    "status": "delivered", "text": "Oi",
    "image": { "file": "a1b2.jpg", "width": 320, "height": 240, "bytes": 2900 },
    "voice": { "file": "c3d4.c2", "ms": 7000 }
  }]
}
```

- `devices` lists every linked device the sender knows, itself included, with the index each one
  uses. The new device adds itself.
- `time` and `added` are Unix milliseconds; `contact` is the contact's address (§5.1).
- `status` is `received`, `delivered`, `not_confirmed` or `failed`. A message still being sent is
  written as `not_confirmed`, because only the sending device can finish it.
- `image` and `voice` are present only for those messages; `text` may be empty. Readers ignore
  unknown fields.

## History

| Version | Date | Change |
|---|---|---|
| v0-draft | 2026-12-08 | First version |
| v0-draft | 2026-12-08 | §3.3: 1st `SET_ADDRESSES` address = user (not relayed); the others = groups. §4.3: airtime limit as a build-time constant (10%); fields of the node's BEACON |
| v0-draft | 2026-12-08 | §5.2: RFC 4648 base32, uppercase and unpadded. §5.4: when to fragment. §5.6: bit order of the bitmap, ACK header and when to acknowledge. §6: deduplication vs. retransmission. Vectors `identity`, `dm-key`, `aead` and `fragmentation` |
| v0-draft | 2026-12-08 | §4.3: a duplicate for the user's address is delivered to the app (fixes retransmission after a lost ACK). §5.6: limit on repeated ACKs |
| v0-draft | 2026-12-08 | §5.5: image details (valid dimensions, mandatory JPEG, 3 KB and 192 px target, no metadata). Vector `content` |
| v0-draft | 2026-12-08 | §4.2, §5.7: STREAM type for layered photos (preview + HD), with Cauchy Reed-Solomon and symbol requests (ACK `status = 2`). §5.5: `mime = 3` (AVIF). Vector `stream` |
| v0-draft | 2026-12-08 | §5.7: the destination acknowledges a STREAM only while the channel is clear (end of burst or silence), because the sender cannot hear while transmitting |
| v0-draft | 2026-12-08 | Document translated to English. No change to the protocol |
| v0-draft | 2026-12-09 | §5.5: voice content (`content_type = 0x05`), Codec 2 in modes 1200 and 700C, 30 s limit. Vector `content` |
| v0-draft | 2026-12-09 | §5.7: STREAM bursts of at most 16 packets with a listen window between them, and nodes hold their transmissions until a burst they hear ends, so messages and ACKs get through while a photo is sent. No change to the packet format |
| v0-draft | 2026-12-09 | §5.4: `msg_id` ranges per device (top 3 bits = `device_index`), counter limits and a backup restore jump of 2²⁴ inside the range (D-027). §4.1: `msg_id` is no longer described as increasing per `src`. Vector `msg-id` |
| v0-draft | 2026-12-09 | §7: device linking over the local network: link code, UDP discovery, an encrypted session (ephemeral X25519 + HKDF + ChaCha20-Poly1305) and the messages that copy the identity, contacts and history (D-029). Vector `link` |
