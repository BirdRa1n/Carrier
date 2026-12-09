"""Generates link.json: device linking of PROTOCOL.md §7.

Uses Python's `cryptography` package (OpenSSL) for X25519, HKDF and ChaCha20-Poly1305 and the
standard library's keyed BLAKE2b, independent from the apps' libsodium. Keys and nonces are fixed,
so the output is deterministic.

    .venv/Scripts/python protocol/test-vectors/tools/generate_link_vectors.py
"""

import base64
import hashlib
import json
import struct
from pathlib import Path

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric.x25519 import X25519PrivateKey
from cryptography.hazmat.primitives.ciphers.aead import ChaCha20Poly1305
from cryptography.hazmat.primitives.kdf.hkdf import HKDF

OUT = Path(__file__).resolve().parent.parent

LINK_SECRET = bytes(range(0xA0, 0xB0))
E_I_PRIVATE = bytes([0x11] * 32)
E_R_PRIVATE = bytes([0x22] * 32)
NONCE = bytes(range(16))


def blake(key: bytes, data: bytes, size: int) -> bytes:
    return hashlib.blake2b(data, key=key, digest_size=size).digest()


def link_code(secret: bytes) -> str:
    return "carrier-link:v0:" + base64.b32encode(secret).decode().rstrip("=")


def raw_public(private: X25519PrivateKey) -> bytes:
    return private.public_key().public_bytes(serialization.Encoding.Raw, serialization.PublicFormat.Raw)


def frame(key: bytes, n: int, plaintext: bytes) -> bytes:
    length = struct.pack(">I", len(plaintext) + 16)
    nonce = b"\x00\x00\x00\x00" + struct.pack(">Q", n)
    return length + ChaCha20Poly1305(key).encrypt(nonce, plaintext, length)


def string(text: str) -> bytes:
    data = text.encode("utf-8")
    return bytes([len(data)]) + data


def main():
    disc_key = blake(LINK_SECRET, b"carrier/v0/link-disc", 32)
    port_hash = blake(LINK_SECRET, b"carrier/v0/link-port", 32)
    port = 49152 + struct.unpack(">H", port_hash[:2])[0] % 16384
    announcement = NONCE + blake(disc_key, NONCE, 16)

    e_i = X25519PrivateKey.from_private_bytes(E_I_PRIVATE)
    e_r = X25519PrivateKey.from_private_bytes(E_R_PRIVATE)
    e_i_pub, e_r_pub = raw_public(e_i), raw_public(e_r)
    shared = e_i.exchange(X25519PrivateKey.from_private_bytes(E_R_PRIVATE).public_key())
    assert shared == e_r.exchange(e_i.public_key())
    okm = HKDF(algorithm=hashes.SHA256(), length=64, salt=LINK_SECRET,
               info=b"carrier/v0/session" + e_i_pub + e_r_pub).derive(shared)
    k_i2r, k_r2i = okm[:32], okm[32:]

    hello_new = b"\x01" + bytes([0, 0]) + string("Notebook")
    hello_linked = b"\x01" + bytes([0, 1]) + string("PC do escritório")
    identity = (b"\x02" + bytes(range(32)) + bytes(range(32, 64)) + bytes(range(64, 96)) + bytes([1]))
    done = b"\x05"

    cases = [
        {"name": "link code", "input": {"link_secret": LINK_SECRET.hex()},
         "expected": {"code": link_code(LINK_SECRET)}},
        {"name": "discovery", "input": {"link_secret": LINK_SECRET.hex(), "nonce": NONCE.hex()},
         "expected": {"disc_key": disc_key.hex(), "port": port, "announcement": announcement.hex()}},
        {"name": "session keys",
         "input": {"link_secret": LINK_SECRET.hex(), "e_i_private": E_I_PRIVATE.hex(), "e_r_private": E_R_PRIVATE.hex()},
         "expected": {"e_i": e_i_pub.hex(), "e_r": e_r_pub.hex(), "k_i2r": k_i2r.hex(), "k_r2i": k_r2i.hex()}},
        {"name": "HELLO from the new device", "input": {"key": k_i2r.hex(), "n": 0, "plaintext": hello_new.hex()},
         "expected": {"frame": frame(k_i2r, 0, hello_new).hex()}},
        {"name": "HELLO from the linked device", "input": {"key": k_r2i.hex(), "n": 0, "plaintext": hello_linked.hex()},
         "expected": {"frame": frame(k_r2i, 0, hello_linked).hex()}},
        {"name": "IDENTITY", "input": {"key": k_r2i.hex(), "n": 1, "plaintext": identity.hex()},
         "expected": {"frame": frame(k_r2i, 1, identity).hex()}},
        {"name": "DONE as the 300th frame", "input": {"key": k_r2i.hex(), "n": 299, "plaintext": done.hex()},
         "expected": {"frame": frame(k_r2i, 299, done).hex()}},
    ]
    doc = {
        "spec": "PROTOCOL.md §7",
        "protocol_version": 0,
        "generator": "tools/generate_link_vectors.py (Python cryptography, hashlib BLAKE2b)",
        "cases": cases,
    }
    (OUT / "link.json").write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
