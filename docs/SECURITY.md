# Security

A summary of the Carrier v0 security model. The exact format is in
[`protocol/PROTOCOL.md`](../protocol/PROTOCOL.md) §5.

> **Beta software.** Carrier v0 has not been independently audited. Read the
> [known limitations](#known-limitations-of-v0) before relying on it.

## What is protected

| Item | Protected? | How |
|---|---|---|
| Content of messages and images | **Yes** | ChaCha20-Poly1305 with one key per conversation |
| Integrity (no one can alter it in transit) | **Yes** | AEAD tag, which also covers the header (except `ttl_hops`) |
| Who talks to whom (addresses) | **No** | The header is sent in cleartext so the mesh can route it |
| When and how much people talk | **No** | Anyone can listen to the radio |
| Presence in the area | **No** | The BEACON announces the addresses a node serves |

## Keys

- The **identity** is an Ed25519 + X25519 key pair, generated in the app when the account is created.
- The **private key** stays in the app only:
  - Windows: protected with DPAPI (user scope, with its own entropy) in the profile's
    `identity.json` file;
  - Android: Android Keystore (to wrap the key);
  - macOS: login Keychain, as a generic password available only on this device
    (`kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly`);
  - iOS: Keychain.
- **Direct conversation key:** X25519 + HKDF, derived locally. It is never transmitted.
- **Group key:** random, distributed through an encrypted direct message.
- **The LoRa device never receives any key.**
- **Linking another device (D-029):** the private keys leave the app only inside a link session
  ([PROTOCOL.md §7](../protocol/PROTOCOL.md)), over the local network, to a device that typed or
  scanned the one-time code shown on screen (16 random bytes, 5 minutes). The session is encrypted
  with keys derived from the code and ephemeral X25519, so someone on the same Wi-Fi without the
  code sees only random bytes. **Anyone who sees the code can take the identity:** show it only to
  your own device. A linked device cannot be revoked on its own (see
  [MULTI-DEVICE.md](MULTI-DEVICE.md)). On Windows the shared `sync_key` is kept in `devices.json`,
  protected with DPAPI like the identity; on macOS and iOS it is in the Keychain next to the
  identity, this device only (D-030).

## Verification

Contacts are added by QR code or text code. The app shows the **safety number**
(8 groups of 5 digits), and the two people compare it in person. Until it has been verified, the
conversation is shown as "não verificada" (*not verified*). On Windows, the conversation's
"Verificar chave" (*Verify key*) button shows the number and lets you mark the contact as verified
(or undo the mark). The state is saved with the contact and is also shown under Contatos
(*Contacts*).

## Photos

- The app **re-encodes** the photo from its pixels before sending. Only the reduced pixels leave
  the device: no EXIF, GPS, date, camera model or file name.
- A received photo is saved under a random name in the profile's `media` folder. The name never
  comes from the sender.
- HD photos arrive as AVIF and are decoded by Magick.NET (ImageMagick + libheif). The bytes come
  from someone else, so the app reads them only as AVIF (without letting ImageMagick guess the
  format) and rejects dimensions above 4096 px before decoding. Keeping that package up to date is
  part of the app's security.
- In v0, the history (`chats.json`) and the photos (`media`) are stored **unencrypted on disk**,
  protected only by the Windows account's permissions. Only the identity uses DPAPI.

## Nonces

The nonce is built from `src + msg_id + frag_idx + type`. `msg_id` is a **counter persisted to disk
that never repeats**. Reusing a nonce with the same key breaks ChaCha20-Poly1305, so:

- the counter is written **before** sending (Windows reserves blocks of 64 and writes the end of
  the block before using the first value; after a close or crash it resumes at the end of the
  block);
- each device owns a `msg_id` range: the top 3 bits are its device index and the low 29 bits its
  counter (PROTOCOL.md §5.4). The counter never leaves the range; when it runs out, the app stops
  sending instead of reusing an id;
- when restoring a backup, the counter jumps ahead by 2²⁴ inside the same range;
- a second device of the same identity gets its own device index when it is linked
  ([MULTI-DEVICE.md](MULTI-DEVICE.md), D-029). **Never copy an identity to a second device by
  hand**: it would use the same range and reuse nonces. Use **Vincular novo dispositivo**.

## Known limitations of v0

1. **No forward secrecy:** if the private key leaks, captured old messages can be decrypted.
   Plan: a ratchet in v1.
2. **Exposed metadata:** addresses are visible in cleartext.
3. **Unsigned BEACON:** a node can announce fake addresses. This only affects routing, not content.
4. **4-byte addresses:** collisions are rare but possible. The app rejects a contact whose address
   is already its own or another contact's, and asks for a new code.
5. **Denial of service:** anyone can transmit garbage and occupy the channel. There is no defence
   at the radio level.

## Reporting a vulnerability

Please **do not** open a public issue for security problems. Report them privately through
GitHub's private vulnerability reporting on this repository (the "Security" tab → "Report a
vulnerability"). <!-- TODO: confirm private vulnerability reporting is enabled on the repository, or add a security contact address. -->

## Rules for contributors (humans and agents)

- Do not implement cryptographic primitives by hand. Use libsodium/NSec, Lazysodium or CryptoKit.
- Do not log keys, plaintext or nonces.
- Every change to §5 of the protocol goes through review and gets new test vectors.
