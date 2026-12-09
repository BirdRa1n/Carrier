# Multiple devices, one identity (proposal)

> **Status:** proposed (D-027). Implemented so far: the `msg_id` ranges (D-028, PROTOCOL.md §5.4,
> vector `msg-id`) and device linking on Windows, macOS and iOS (D-029, D-030, PROTOCOL.md §7,
> vector `link`). The rest
> is not: as each part is implemented, its wire formats move into
> [`protocol/PROTOCOL.md`](../protocol/PROTOCOL.md) together with test vectors and a protocol
> history entry (golden rule 1).

A person may own a phone, a laptop and a desktop and want them to be **one Carrier user**: the same
address, the same contacts and the same conversations on all of them. Carrier never touches the
internet, so the devices sync **only when they are near each other**, by themselves, over a local
link. The design puts privacy and anonymity first: nothing on the air or on the local network should
tell a stranger that a Carrier user is present, who they are, or how many devices they have.

## Summary

| Piece | Decision |
|---|---|
| Identity | **Shared.** The same Ed25519 + X25519 key pair on every linked device |
| Devices per identity | At most **8**, each with a fixed `device_index` (0–7) |
| `msg_id` | Top 3 bits = `device_index`, low 29 bits = the device's own counter |
| Linking | A one-time code (text or QR) with a 16-byte secret; the identity travels over the local network (implemented, D-029, D-030) |
| Sync transport 1 | **Same Wi-Fi network** (a router or a phone hotspot, no internet needed) |
| Sync transport 2 | **ESP-NOW** between the two LoRa modules, off the LoRa channel, off by default |
| LoRa | **No active sync.** Only passive listening to a sibling's own transmissions ("echo") |
| Discovery | Opaque, rotating, random-looking announcements. No mDNS, no names, no fixed port |
| Session | Ephemeral X25519 + HKDF salted with the shared secret, ChaCha20-Poly1305 frames (forward secrecy) |
| Data model | An append-only operation log per device, merged with version vectors |

## Why one shared identity

The alternative, a key pair per device (as Signal does), makes every sender encrypt and transmit
each message once per recipient device. On LoRa that multiplies airtime, and it shows a listener
how many devices each person has. With a shared identity:

- contacts see one address and one safety number, and cannot tell how many devices there are;
- the conversation key (X25519 + HKDF, PROTOCOL.md §5.3) is the same on every device, so any of
  them decrypts every message, including the ones its siblings sent.

**Cost:** a single lost or stolen device cannot be revoked on its own. Unlinking it stops future
syncs (the remaining devices rotate `sync_key`), but it still holds the identity and can read new
messages it hears. After a theft the user should create a new identity. The app says so when a
device is unlinked.

## `msg_id` ranges

Reusing a nonce breaks ChaCha20-Poly1305 (golden rule 4), and the nonce contains `src` and
`msg_id`, which are now shared. Each device therefore owns a range:

```
msg_id = device_index << 29 | counter      (counter: 0 … 2²⁹ − 1, about 536 million values)
```

- The counter is persisted before transmitting, exactly as today (blocks of 64 on Windows).
- `device_index` is assigned at linking and **never reused** while the identity lives. The highest
  counter a device ever announced travels with the sync log, so siblings always know it.
- **Restoring a backup** jumps the counter by **2²⁴** inside the same range, instead of the current
  2³⁰ jump that would land in another device's range.
- **Migration:** an existing single-device identity keeps its counter untouched, and its
  `device_index` is the top 3 bits of that counter (0, or 2 after a restore under the old rule).
  Linked devices take the lowest free index.
- DATA, ACK and STREAM all draw from the same range. Receivers already treat `msg_id` only as part
  of the deduplication key and the nonce, never as a strictly increasing value, so contacts need no
  change.

## Secrets kept by each linked device

| Secret | Size | Use | Stored like |
|---|---|---|---|
| Identity key pairs | 2 × 32 B | Messaging, as today | The identity today (DPAPI, Keychain, Keystore) |
| `sync_key` | 32 B | Discovery and sync sessions between siblings | The identity |
| `device_index` | 3 bits | `msg_id` range | Profile |
| Sibling list | — | `device_index`, a local name, last highest counter | Profile |

The local device names ("Celular", "PC do escritório") are only shown on the user's own devices
and never leave the sync session.

## Linking a device

Implemented on Windows (D-029), macOS and iOS (D-030; an iPhone needs Apple's multicast
entitlement to discover); the exact format is [PROTOCOL.md §7](../protocol/PROTOCOL.md).

1. On the device that has the identity, **Configurações → Conta e segurança → Dispositivos
   vinculados → Vincular novo dispositivo** (*Settings → Account and security → Linked devices →
   Link new device*) shows a one-time code: a random 16-byte `link_secret` as 26 base32
   characters, valid for 5 minutes and one successful link. It carries **no** address, IP, name
   or public key. A phone may also show it as a QR code.
2. On the new device, which has no identity yet, **Usar código de vínculo** (*Use link code*)
   takes the code, typed or scanned.
3. The device with the identity announces itself on the local network with 32 random-looking
   bytes derived from the code; the new device finds it and opens an encrypted session keyed by
   the code (ephemeral X25519 + HKDF + ChaCha20-Poly1305).
4. The device with the identity marks a free `device_index` as taken, then sends the identity,
   `sync_key`, that index, the list of linked devices, the contacts, the history and the media.
   The new device stores everything (the keys in protected storage) before it confirms.
5. Both devices discard `link_secret`.

Since only someone who saw the code knows `link_secret`, there is nothing more to compare.

## Discovery

Devices look for siblings only while the app is running, and only on the transports the user has
enabled. Everything a stranger can observe is random-looking.

- **Epoch:** `epoch = floor(unix_time / 600)`. Receivers also accept `epoch − 1` and `epoch + 1`
  for clock skew.
- **Derived values** (keyed BLAKE2b, `crypto_generichash`, with key `sync_key`):
  - `disc_key = BLAKE2b-256(key, "carrier/v0/disc" || epoch u64 BE)`
  - `port = 49152 + (u16 from the first 2 bytes of BLAKE2b(key, "carrier/v0/port" || epoch)) mod 16384`
- **Announcement:** a 32-byte datagram `nonce (16 random bytes) || tag`, where
  `tag = BLAKE2b-128(disc_key, nonce)`. It carries no version, type, name, address or counter.
  - Wi-Fi: UDP broadcast to the local subnet on `port`, every 30 s with random jitter, and
    immediately when the network changes. The app also listens on `port`.
  - ESP-NOW: the same 32 bytes as a broadcast frame (see below).
- A device that receives a valid announcement from someone else connects to the sender: TCP to the
  sender's address on `port` over Wi-Fi, or ESP-NOW frames. The lower `device_index` of the two
  stays the listener if both connect at once.

A replayed announcement only makes a sibling try a handshake that fails. The UDP port and the
announcement length are fingerprints only within one 10-minute epoch.

**mDNS/DNS-SD is not used:** it publishes a service type, an instance name and a host name, which
would mark the computer as a Carrier user on every network it joins.

## Session

The sync session reuses the linking session of [PROTOCOL.md §7.3](../protocol/PROTOCOL.md), keyed by
`sync_key` instead of `link_secret`:

1. Each side generates an ephemeral X25519 key pair and sends its 32-byte public key.
2. `ikm = X25519(my_eph_priv, their_eph_pub)`;
   `k_i2r ‖ k_r2i = HKDF-SHA256(ikm, salt = sync_key, info = "carrier/v0/session" || e_i || e_r, L = 64)`.
3. Frames are `length u32 BE || ChaCha20-Poly1305(key, 0⁴ || n u64 BE, aad = length, plaintext)`.
   If the first frame fails to decrypt, the peer does not know `sync_key`: close the connection
   silently, with no error message.

Without `sync_key` a stranger learns nothing; because the keys are ephemeral, a `sync_key` stolen
later does not decrypt a recorded session. The messages of a sync session are still to be
specified.

## What is synced

Each device keeps an **append-only log of operations** it originated, numbered by
`(device_index, op_seq)`. A sync is:

1. both sides send their **version vector** (`op_seq` seen per `device_index`, at most 8 entries);
2. each side sends the operations the other lacks, oldest first;
3. media blobs (photos, voice) referenced by those operations are sent last, by SHA-256, and only
   if missing. Over ESP-NOW the user can choose to skip media.

| Operation | Merge rule |
|---|---|
| Message received / sent | Union; the key is `(src, msg_id)`, so it never conflicts |
| Delivery state (ACK received) | Monotonic: sending → delivered, never back |
| Read up to | Maximum per conversation |
| Contact added / renamed / verified | Last writer wins on `(lamport, device_index)` |
| Contact or message deleted | Tombstone; it wins over an older add |
| Group created / key / members | Last writer wins, keys kept in a list (old messages stay readable) |
| Sibling linked / unlinked, `sync_key` rotated | Applied in order; an unlinked device's operations are kept |

Settings that belong to a device (radio port, theme, window) are **not** synced.

## Transport 2: ESP-NOW between the LoRa modules

When the two devices share no Wi-Fi network, their LoRa modules (ESP32 and ESP8266 both support
ESP-NOW) can carry the sync over 2.4 GHz, directly from module to module, without a router and
without the LoRa channel. Much faster than LoRa, range of tens of metres.

- **New host link commands** (§3.3, values to be assigned): `LINK_ENABLE` (on/off, Wi-Fi channel),
  `LINK_TX` (≤ 240 opaque bytes, broadcast), event `LINK_RX` (`rssi`, bytes).
- **The module stays a modem** (golden rule 2): it never sees `sync_key`, never decrypts, and only
  moves opaque bytes. The app does discovery, the handshake and a small reliable framing
  (sequence numbers, acknowledgements, retransmission) on top.
- **Privacy:** off by default and only while the app asks for it. The module transmits from a
  **random, locally administered MAC address** chosen at each `LINK_ENABLE`, never its factory MAC,
  and sends only broadcast frames. No ESP-NOW encryption or peer list is used (it would need keys
  in the module); the payload is already encrypted by the app.
- Firmware work belongs to the firmware session (see AGENTS.md).

## LoRa: passive only

The LoRa channel is slow, shared with the whole mesh and limited in airtime by Anatel. Every packet
on it is heard by anyone, and its cleartext header (§4.1) would show `src = dst = the user`,
announcing that this person owns several devices. So siblings **never transmit to each other over
LoRa**. They only listen:

- **Echo.** Rule 3 of PROTOCOL.md §4.3 (firmware) gains a case: also deliver to the app a packet whose `src` is the
  connected user's address. The app decrypts it with the conversation key (it is symmetric) and
  records a message a sibling sent, with zero extra airtime. The app ignores echoes of its own
  packets (same `device_index`).
- **ACK suppression.** Today every device that receives a message would acknowledge it, which costs
  airtime and shows a listener two ACKs from two places. With echo, a device waits a random delay
  of up to one 255-byte airtime + 0.5 s before acknowledging, and skips the ACK if it heard a
  sibling's ACK for the same message. This changes PROTOCOL.md §5.6.
- **Presence hint.** A BEACON (§4.2) from another node listing the user's own address suggests a
  sibling is near, and the app may start a Wi-Fi or ESP-NOW discovery round. The BEACON is unsigned,
  so this is only a hint.

## Privacy and anonymity review

| Observer | What they can learn | Mitigation |
|---|---|---|
| Someone on the same Wi-Fi | 32 random bytes every ~30 s to a random port that changes every 10 min | No mDNS, no names; announcements only while the app runs; a setting turns Wi-Fi sync off |
| Someone with a 2.4 GHz sniffer | Broadcast frames from a random MAC while ESP-NOW sync is on | Off by default; new MAC at each enable |
| Someone listening to LoRa | Nothing new from sync (no sync traffic). BEACONs from two nodes listing the same address | Inherent while both modules serve the address; already visible metadata class (SECURITY.md) |
| A contact | Nothing about the number of devices (one address, ACK suppression) | Different RSSI on two ACKs if suppression fails |
| A thief with one device | The identity and the synced history | Encrypt history at rest (recommended with this work); unlink + new identity |

**History at rest.** Today `chats.json` and `media` are unencrypted (SECURITY.md). Syncing copies
the history to more devices, so this work should also encrypt the history with a key stored like
the identity.

## Platform notes

- **Windows and macOS** sync in the background while Carrier runs (Windows keeps running in the
  notification area, D-023).
- **Android:** a foreground service while sync is enabled; otherwise only with the app open.
- **iOS:** only with the app open; iOS does not allow background UDP listening.

## Order of work

1. ~~`msg_id` ranges, migration and the new backup jump (protocol + vectors + both apps).~~ Done
   (D-028).
2. Operation log storage, history encrypted at rest.
3. ~~Linking over Wi-Fi~~ (D-029, D-030; Windows, macOS and iOS done). Then discovery and sync
   over Wi-Fi between linked devices.
4. Echo and ACK suppression (firmware + §4.3/§5.6).
5. ESP-NOW transport (firmware + host link commands).
