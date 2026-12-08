"""Generates the crypto test vectors of PROTOCOL.md §5 with a reference implementation.

Uses the `cryptography` package (OpenSSL), independent from the apps' libsodium-based code, so
the vectors catch mistakes in either side. Keys are fixed, so the output is deterministic.

    python -m venv .venv && .venv/Scripts/pip install cryptography
    .venv/Scripts/python protocol/test-vectors/tools/generate_crypto_vectors.py
"""

import base64
import hashlib
import json
import struct
from pathlib import Path

from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey
from cryptography.hazmat.primitives.asymmetric.x25519 import X25519PrivateKey, X25519PublicKey
from cryptography.hazmat.primitives.ciphers.aead import ChaCha20Poly1305
from cryptography.hazmat.primitives.kdf.hkdf import HKDF

OUT = Path(__file__).resolve().parent.parent

DATA, ACK = 0x1, 0x2
ACK_REQ, FRAG, ENCRYPTED = 0x01, 0x02, 0x04


def person(name, ed_seed, x_priv):
    ed_pub = Ed25519PrivateKey.from_private_bytes(ed_seed).public_key().public_bytes_raw()
    x_pub = X25519PrivateKey.from_private_bytes(x_priv).public_key().public_bytes_raw()
    digest = hashlib.sha256(b"carrier/v0/addr" + ed_pub + x_pub).digest()
    address = struct.unpack("<I", digest[:4])[0]
    code = "carrier:v0:" + base64.b32encode(ed_pub + x_pub).decode().rstrip("=")
    return {
        "name": name,
        "ed25519_seed": ed_seed,
        "x25519_private": x_priv,
        "ed25519_public": ed_pub,
        "x25519_public": x_pub,
        "address": address,
        "contact_code": code,
    }


def safety_number(a, b):
    first, second = sorted([a["ed25519_public"] + a["x25519_public"], b["ed25519_public"] + b["x25519_public"]])
    digest = hashlib.sha512(b"carrier/v0/safety" + first + second).digest()[:40]
    return " ".join(f"{int.from_bytes(digest[i * 5:i * 5 + 5], 'big') % 100000:05d}" for i in range(8))


def dm_key(me, other):
    shared = X25519PrivateKey.from_private_bytes(me["x25519_private"]).exchange(
        X25519PublicKey.from_public_bytes(other["x25519_public"]))
    salt = hashlib.sha256(b"".join(sorted([me["x25519_public"], other["x25519_public"]]))).digest()
    return HKDF(algorithm=hashes.SHA256(), length=32, salt=salt, info=b"carrier/v0/dm").derive(shared)


def header(ptype, flags, ttl, hops, src, dst, msg_id, frag=None):
    head = struct.pack("<BBBIII", ptype, flags, (ttl << 4) | hops, src, dst, msg_id)
    if frag is not None:
        head += bytes(frag)
    return head


def seal(key, ptype, flags, src, dst, msg_id, plaintext, frag=None, ttl=3, hops=0):
    frag_idx = frag[0] if frag else 0
    nonce = struct.pack("<IIBB", src, msg_id, frag_idx, ptype) + b"\x00\x00"
    aad = header(ptype, flags, 0, 0, src, dst, msg_id, frag)
    body = ChaCha20Poly1305(key).encrypt(nonce, plaintext, aad)
    return {
        "nonce": nonce,
        "aad": aad,
        "packet": header(ptype, flags, ttl, hops, src, dst, msg_id, frag) + body,
    }


def hexify(value):
    if isinstance(value, bytes):
        return value.hex()
    if isinstance(value, dict):
        return {k: hexify(v) for k, v in value.items()}
    if isinstance(value, list):
        return [hexify(v) for v in value]
    return value


def write(name, spec, cases):
    doc = {"spec": spec, "protocol_version": 0, "generator": "tools/generate_crypto_vectors.py (Python cryptography)", "cases": cases}
    (OUT / name).write_text(json.dumps(hexify(doc), indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def main():
    alice = person("alice", bytes(range(0, 32)), bytes(range(32, 64)))
    bob = person("bob", bytes(range(64, 96)), bytes(range(96, 128)))

    identity_cases = [
        {"name": p["name"], "input": {k: p[k] for k in ("ed25519_seed", "x25519_private")},
         "expected": {"ed25519_public": p["ed25519_public"], "x25519_public": p["x25519_public"],
                      "address": f"{p['address']:08X}", "contact_code": p["contact_code"]}}
        for p in (alice, bob)
    ]
    identity_cases.append({"name": "safety number alice/bob", "input": {"a": "alice", "b": "bob"},
                           "expected": {"safety_number": safety_number(alice, bob)}})
    write("identity.json", "PROTOCOL.md §5.1, §5.2", identity_cases)

    key = dm_key(alice, bob)
    assert key == dm_key(bob, alice)
    write("dm-key.json", "PROTOCOL.md §5.3", [
        {"name": "alice and bob", "input": {"me": "alice", "them": "bob"}, "expected": {"key": key}},
        {"name": "bob and alice", "input": {"me": "bob", "them": "alice"}, "expected": {"key": key}},
    ])

    a, b = alice["address"], bob["address"]
    text = "Olá, Bob! Teste pelo LoRa.".encode()
    long_text = ("Mensagem longa para testar a fragmentação. " * 12).encode()
    plain_long = b"\x01" + long_text
    chunks = [plain_long[i:i + 222] for i in range(0, len(plain_long), 222)]

    cases = [
        {"name": "single DATA text", "type": DATA, "flags": ACK_REQ | ENCRYPTED, "src": a, "dst": b, "msg_id": 1,
         "frag": None, "plaintext": b"\x01" + text},
        {"name": "ACK complete", "type": ACK, "flags": ENCRYPTED, "src": b, "dst": a, "msg_id": 7,
         "frag": None, "plaintext": struct.pack("<IB", 1, 0)},
        {"name": "ACK partial (fragments 0 and 2 of 3)", "type": ACK, "flags": ENCRYPTED, "src": b, "dst": a, "msg_id": 8,
         "frag": None, "plaintext": struct.pack("<IB", 2, 1) + bytes([0b101])},
    ]
    for i, chunk in enumerate(chunks):
        cases.append({"name": f"DATA fragment {i + 1} of {len(chunks)}", "type": DATA, "flags": ACK_REQ | FRAG | ENCRYPTED,
                      "src": a, "dst": b, "msg_id": 2, "frag": [i, len(chunks)], "plaintext": chunk})

    aead_cases = []
    for c in cases:
        sealed = seal(key, c["type"], c["flags"], c["src"], c["dst"], c["msg_id"], c["plaintext"], c["frag"])
        aead_cases.append({
            "name": c["name"],
            "input": {"key": key, "type": c["type"], "flags": c["flags"], "ttl": 3, "hops": 0,
                      "src": f"{c['src']:08X}", "dst": f"{c['dst']:08X}", "msg_id": c["msg_id"],
                      "frag_idx": c["frag"][0] if c["frag"] else None,
                      "frag_count": c["frag"][1] if c["frag"] else None,
                      "plaintext": c["plaintext"]},
            "expected": sealed,
        })
    write("aead.json", "PROTOCOL.md §4.1, §5.4, §5.5, §5.6", aead_cases)

    write("fragmentation.json", "PROTOCOL.md §5.5", [
        {"name": "text of 529 bytes", "input": {"plaintext": plain_long},
         "expected": {"fragment_count": len(chunks), "fragments": chunks}},
    ])

    # Decrypted DATA content (§5.5). The image bytes are a fixed pattern framed by JPEG
    # start/end markers: the vector covers the layout, not image decoding.
    image_bytes = bytes([0xFF, 0xD8, 0xFF, 0xE0]) + bytes((i * 37 + 11) % 256 for i in range(692)) + bytes([0xFF, 0xD9])
    image_plain = bytes([0x02]) + struct.pack("<BHH", 1, 160, 120) + image_bytes
    image_chunks = [image_plain[i:i + 222] for i in range(0, len(image_plain), 222)]
    write("content.json", "PROTOCOL.md §5.5", [
        {"name": "text", "input": {"type": "text", "text": "Olá, Bob!"},
         "expected": {"plaintext": bytes([0x01]) + "Olá, Bob!".encode()}},
        {"name": "JPEG image 160x120", "input": {"type": "image", "mime": 1, "width": 160, "height": 120, "data": image_bytes},
         "expected": {"plaintext": image_plain, "fragment_count": len(image_chunks), "fragments": image_chunks}},
    ])


if __name__ == "__main__":
    main()
