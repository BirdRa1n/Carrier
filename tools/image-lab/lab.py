"""Offline image lab for the Carrier HD photo proposal.

Compares JPEG, JPEG 2000, JPEG XL and AVIF at the radio budgets of the photo
modes, scores them with SSIMULACRA2 and simulates the layered/erasure-coded
transfer under random packet loss. Nothing here ships in the app.

Usage:
    python lab.py --out results [--images a.jpg b.jpg ...] [--trials 4000]
"""

from __future__ import annotations

import argparse
import io
import json
import math
import random
import tempfile
from dataclasses import dataclass
from pathlib import Path

import imagecodecs as ic
import numpy as np
import ssimulacra2
from PIL import Image

DEFAULT_IMAGES = [
    r"C:\Windows\Web\Wallpaper\ThemeC\img29.jpg",
    r"C:\Windows\Web\Wallpaper\ThemeB\img24.jpg",
    r"C:\Windows\Web\Wallpaper\ThemeD\img33.jpg",
    r"C:\Windows\Web\Wallpaper\ThemeB\img27.jpg",
]

FRAGMENT_PAYLOAD = 222  # bytes of content per fragment today (PROTOCOL.md §5.3)
SYMBOL_SIZE = 216       # assumed STREAM symbol payload (6 bytes for layer/symbol ids)


@dataclass(frozen=True)
class Mode:
    key: str
    label: str
    budget: int            # bytes of encoded image (no FEC)
    size: tuple[int, int]  # target resolution (16:10 test images)

    @property
    def packets(self) -> int:
        return math.ceil(self.budget / FRAGMENT_PAYLOAD)


MODES = [
    Mode("garantida", "Garantida", 3 * 1024, (320, 200)),
    Mode("hd", "HD 720p", 17 * 1024, (1280, 800)),
    Mode("fullhd", "Full HD", 31 * 1024, (1920, 1200)),
]

LOSS_RATES = [0.10, 0.20, 0.30]
BASE_BYTES = 2 * 1024  # guaranteed preview inside the HD modes
BASE_REPAIR = 0.5      # repair symbols per source symbol, preview
REPAIR = 0.25          # repair symbols per source symbol, HD layer


# --------------------------------------------------------------------------- codecs

@dataclass(frozen=True)
class Codec:
    key: str
    label: str
    lo: float
    hi: float
    integer: bool
    bigger_is_larger: bool  # True if a higher parameter gives a larger file

    def encode(self, rgb: np.ndarray, p: float) -> bytes:
        if self.key == "jpeg":
            buf = io.BytesIO()
            Image.fromarray(rgb).save(buf, "JPEG", quality=int(p), optimize=True)
            return buf.getvalue()
        if self.key == "j2k":
            return ic.jpeg2k_encode(rgb, level=p, codecformat="j2k")
        if self.key == "jxl":
            return ic.jpegxl_encode(rgb, distance=p, effort=7)
        if self.key == "avif":
            return ic.avif_encode(rgb, level=int(p), speed=6)
        raise ValueError(self.key)

    def decode(self, data: bytes) -> np.ndarray:
        if self.key == "jpeg":
            return np.asarray(Image.open(io.BytesIO(data)).convert("RGB"))
        if self.key == "j2k":
            return ic.jpeg2k_decode(data)
        if self.key == "jxl":
            return ic.jpegxl_decode(data)
        if self.key == "avif":
            return ic.avif_decode(data)
        raise ValueError(self.key)


CODECS = [
    Codec("jpeg", "JPEG", 1, 95, True, True),
    Codec("j2k", "JPEG 2000", 15, 45, False, True),
    Codec("jxl", "JPEG XL", 0.5, 25, False, False),
    Codec("avif", "AVIF", 0, 100, True, True),
]
CODEC = {c.key: c for c in CODECS}


def fit(codec: Codec, rgb: np.ndarray, budget: int) -> bytes | None:
    """Best-quality encoding that fits the budget (bisection on the parameter)."""
    lo, hi = codec.lo, codec.hi
    best: bytes | None = None

    def fits(p: float) -> bytes | None:
        data = codec.encode(rgb, p)
        return data if len(data) <= budget else None

    for _ in range(18 if not codec.integer else 8):
        mid = (lo + hi) / 2
        if codec.integer:
            mid = round(mid)
        data = fits(mid)
        good = data is not None
        if good:
            best = data if best is None or len(data) > len(best) else best
        # move toward higher quality when it fits, lower quality when it doesn't
        if good == codec.bigger_is_larger:
            lo = mid
        else:
            hi = mid
        if codec.integer and abs(hi - lo) <= 1:
            break
    for p in (lo, hi):  # check the bracket ends
        data = fits(round(p) if codec.integer else p)
        if data is not None and (best is None or len(data) > len(best)):
            best = data
    if best is None:  # does not fit: return the lowest quality setting (over budget)
        best = codec.encode(rgb, codec.hi if not codec.bigger_is_larger else codec.lo)
    return best


# --------------------------------------------------------------------------- scoring

_tmp = Path(tempfile.mkdtemp(prefix="carrier-lab-"))


def score(ref: np.ndarray, dist: np.ndarray) -> float:
    """SSIMULACRA2 (100 = identical, 90 = visually lossless, 70 high, 50 medium, 30 low)."""
    a, b = _tmp / "ref.png", _tmp / "dist.png"
    Image.fromarray(ref).save(a)
    Image.fromarray(dist).save(b)
    return float(ssimulacra2.compute_ssimulacra2(str(a), str(b)))


def resize(rgb: np.ndarray, size: tuple[int, int]) -> np.ndarray:
    return np.asarray(Image.fromarray(rgb).resize(size, Image.LANCZOS))


def load(path: str, size: tuple[int, int]) -> np.ndarray:
    im = Image.open(path).convert("RGB")
    w, h = im.size
    tw, th = size
    # center-crop to the target aspect ratio, then downscale
    if w * th > h * tw:
        nw = h * tw // th
        im = im.crop(((w - nw) // 2, 0, (w - nw) // 2 + nw, h))
    else:
        nh = w * th // tw
        im = im.crop((0, (h - nh) // 2, w, (h - nh) // 2 + nh))
    return np.asarray(im.resize(size, Image.LANCZOS))


# --------------------------------------------------------------------------- experiments

def compare(images: list[str], out: Path, sample: str) -> list[dict]:
    rows = []
    for path in images:
        name = Path(path).stem
        for mode in MODES:
            ref = load(path, mode.size)
            for codec in CODECS:
                data = fit(codec, ref, mode.budget)
                dec = codec.decode(data)
                ok = len(data) <= mode.budget
                s = score(ref, dec)
                rows.append(dict(image=name, mode=mode.key, codec=codec.key,
                                 bytes=len(data), fits=ok, ssimulacra2=round(s, 1)))
                print(f"{name:6} {mode.key:9} {codec.key:5} {len(data):6} B  {s:6.1f}")
                if path == sample:
                    save_crop(dec, mode, out / f"crop_{mode.key}_{codec.key}.png")
            if path == sample:
                save_crop(ref, mode, out / f"crop_{mode.key}_ref.png")
    return rows


def save_crop(rgb: np.ndarray, mode: Mode, dest: Path) -> None:
    """Center crop shown at 1:1 on the canvas (whole image for the small mode)."""
    if mode.key == "garantida":
        Image.fromarray(rgb).save(dest, optimize=True)
        return
    w, h = mode.size
    cw, ch = 480, 300
    x, y = (w - cw) // 2, int(h * 0.45) - ch // 2
    Image.fromarray(rgb[y:y + ch, x:x + cw]).save(dest, optimize=True)


def resolution_sweep(images: list[str]) -> list[dict]:
    """At HD/Full HD budgets, is it better to send fewer pixels and upscale?"""
    rows = []
    for path in images:
        name = Path(path).stem
        for mode in MODES[1:]:
            ref = load(path, mode.size)
            w, _ = mode.size
            for width in sorted({640, 960, 1280, 1600, w}):
                if width > w:
                    continue
                small = load(path, (width, width * 10 // 16))
                for key in ("jpeg", "jxl", "avif"):
                    codec = CODEC[key]
                    data = fit(codec, small, mode.budget)
                    up = resize(codec.decode(data), mode.size)
                    s = score(ref, up)
                    rows.append(dict(image=name, mode=mode.key, codec=key, width=width,
                                     bytes=len(data), ssimulacra2=round(s, 1)))
                    print(f"sweep {name:6} {mode.key:6} {key:4} {width:5} {s:6.1f}")
    return rows


# --------------------------------------------------------------------------- loss simulation

def received(rng: random.Random, sent: int, p: float) -> int:
    return sum(rng.random() >= p for _ in range(sent))


def simulate(images: list[str], out: Path, trials: int, sample: str) -> list[dict]:
    rows = []
    for path in images:
        for key in ("jxl", "avif"):
            for mode in MODES[1:]:
                rows += simulate_one(path, CODEC[key], mode, out, trials, path == sample)
    return rows


def simulate_one(path: str, codec: Codec, mode: Mode, out: Path, trials: int,
                 save: bool) -> list[dict]:
    """Same airtime (n symbols) sent three ways under independent random loss.

    arq:      today's scheme: one file, ACK bitmap and resend of the missing
              fragments; counts rounds and packets until complete.
    fec:      one file plus REPAIR repair symbols, sent once; all or nothing.
    layered:  guaranteed preview (BASE_REPAIR) + HD layer as one fountain-coded
              block (REPAIR); after the burst the receiver asks once for the
              symbols it still needs (NACK), so the HD photo always completes.
    """
    rng = random.Random(1)
    name = Path(path).stem
    ref = load(path, mode.size)
    n = math.ceil(mode.budget / SYMBOL_SIZE)

    whole = fit(codec, ref, mode.budget)
    whole_q = score(ref, codec.decode(whole))
    whole_k = math.ceil(len(whole) / SYMBOL_SIZE)

    coded = fit(codec, ref, int(n / (1 + REPAIR)) * SYMBOL_SIZE)
    fec_k = math.ceil(len(coded) / SYMBOL_SIZE)
    fec_q = score(ref, codec.decode(coded))

    small_ref = load(path, MODES[0].size)
    base = fit(codec, small_ref, BASE_BYTES)
    base_k = math.ceil(len(base) / SYMBOL_SIZE)
    base_r = math.ceil(base_k * BASE_REPAIR)
    base_q = score(small_ref, codec.decode(base))  # judged as a preview, at its own size
    hd_n = n - base_k - base_r
    hd = fit(codec, ref, int(hd_n / (1 + REPAIR)) * SYMBOL_SIZE)
    hd_k = math.ceil(len(hd) / SYMBOL_SIZE)
    hd_q = score(ref, codec.decode(hd))

    if save:
        tag = f"{mode.key}_{codec.key}"
        save_crop(codec.decode(hd), mode, out / f"layered_{tag}_hd.png")
        save_crop(resize(codec.decode(base), mode.size), mode, out / f"layered_{tag}_preview.png")

    rows = []
    for p in LOSS_RATES:
        arq_rounds = arq_sent = 0
        fec_ok = base_ok = hd_ok = 0
        nack_extra = 0
        for _ in range(trials):
            missing, rounds, sent = whole_k, 0, 0
            while missing:
                rounds += 1
                sent += missing
                missing -= received(rng, missing, p)
            arq_rounds += rounds
            arq_sent += sent

            fec_ok += received(rng, n, p) >= fec_k

            base_ok += received(rng, base_k + base_r, p) >= base_k
            got = received(rng, hd_n, p)
            if got >= hd_k:
                hd_ok += 1
            else:  # one NACK: ask for the deficit plus a small margin, repeat if needed
                need = hd_k - got
                while need > 0:
                    ask = need + 2
                    nack_extra += ask
                    need -= received(rng, ask, p)
        rows.append(dict(
            image=name, codec=codec.key, mode=mode.key, loss=p, packets=n,
            single_quality=round(whole_q, 1),
            arq_rounds=round(arq_rounds / trials, 2), arq_packets=round(arq_sent / trials, 1),
            fec_quality=round(fec_q, 1), fec_complete=round(fec_ok / trials, 3),
            base_quality=round(base_q, 1), base_packets=base_k + base_r,
            base_complete=round(base_ok / trials, 3),
            hd_quality=round(hd_q, 1), hd_packets=hd_n, hd_k=hd_k,
            hd_first_burst=round(hd_ok / trials, 3),
            hd_extra_packets=round(nack_extra / trials, 1),
        ))
        print("loss", json.dumps(rows[-1]))
    return rows


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--images", nargs="+", default=DEFAULT_IMAGES)
    ap.add_argument("--out", type=Path, default=Path("results"))
    ap.add_argument("--trials", type=int, default=4000)
    ap.add_argument("--skip-sweep", action="store_true")
    args = ap.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)
    sample = args.images[0]

    result = {
        "modes": [dict(key=m.key, label=m.label, budget=m.budget, size=m.size,
                       packets=m.packets) for m in MODES],
        "compare": compare(args.images, args.out, sample),
        "sweep": [] if args.skip_sweep else resolution_sweep(args.images),
        "loss": simulate(args.images, args.out, args.trials, sample),
    }
    (args.out / "results.json").write_text(json.dumps(result, indent=1), encoding="utf-8")


if __name__ == "__main__":
    main()
