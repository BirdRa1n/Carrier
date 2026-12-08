# image-lab — HD photo lab

An **offline** prototype that backs the proposal for HD/Full HD photos over the radio (D-015 in
[`docs/DECISIONS.md`](../../docs/DECISIONS.md)). Nothing here ships in the app. It answers two
questions:

1. **Which format gives the best image in very few bytes?** It compares JPEG, JPEG 2000, JPEG XL and
   AVIF at the budgets of each mode (Guaranteed ≈ 3 KB, HD 720p ≈ 17 KB, Full HD ≈ 31 KB) and
   measures perceived quality with SSIMULACRA2.
2. **How do we send it without depending on every single packet?** With the same airtime, it
   simulates three ways of transmitting under 10, 20 and 30% random loss:
   - **ARQ (today):** one file, bitmap acknowledgement and retransmission of the missing pieces;
   - **Single FEC:** one file plus 25% repair symbols, sent once (all or nothing);
   - **Layers (proposal):** a guaranteed preview (≈ 2 KB, 50% repair) plus the HD layer as a single
     block with a fountain code (25% repair). Whatever is missing from the HD layer is requested
     once at the end (NACK), and any new symbol will do.

## Running it

```powershell
python -m venv .venv
.venv\Scripts\python -m pip install -r requirements.txt
.venv\Scripts\python lab.py --out results
```

Without `--images`, the script uses four 4K wallpapers that ship with Windows
(`C:\Windows\Web\Wallpaper\...`), which are public images. To test with real camera photos, which
have noise and texture and compress worse, pass `--images photo1.jpg photo2.jpg ...`.
`--skip-sweep` skips the resolution sweep, which is the slowest part.

Outputs in `results/`:

- `results.json`: every measurement (`compare`, `sweep` and `loss`);
- `crop_<mode>_<codec>.png`: 1:1 crops of the first image, for side-by-side comparison;
- `layered_<mode>_<codec>_{preview,hd}.png`: the upscaled preview and the HD layer.

## Reading SSIMULACRA2 scores

| Score | Meaning |
|---|---|
| 90 | Indistinguishable from the original |
| 70 | High quality |
| 50 | Medium: visible artefacts, but a good photo |
| 30 | Low: blurry or blocky, but the scene is recognisable |
| < 10 | Very poor |

Negative scores exist and mean the image is very far from the original.

## Limits of the prototype

- Loss is random and independent. On the radio it tends to come in bursts, and interleaving the
  symbols is what brings one closer to the other.
- The fountain code is treated as ideal: it decodes from any `k` symbols. Real RaptorQ needs `k` + 1
  or 2 symbols most of the time.
- The libjxl in `imagecodecs` cannot decode a truncated file, so the "preview" is a separate image,
  not the progressive start of the HD file. This costs about 2 KB more per photo.
