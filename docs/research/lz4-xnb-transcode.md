# LZ4 XNB transcode (`--lz4-xnb`) — why, cost, and hardware result

Status: **implemented (opt-in), verified on Switch V2 hardware 2026-12-23** (build
`1.00-lz4`, logs in `build-final/hw-logs5/`).

## Why LZ4

Stardew Valley's XNB content is compressed with the XNA/MonoGame default (LZX/LZMA-style
blocks). Decompressing that on the console CPU is relatively expensive during load, when
hundreds of assets are decoded in a burst (and again whenever a lazily-loaded asset is
first touched). LZ4 block compression decodes in a single fast pass over the bytes, at the
cost of a worse compression ratio: the files are larger, but the CPU work per byte is
much smaller. On a JIT-less device the decode path is native C# code, so trading package
size for decode speed is a reasonable option when storage is not the bottleneck.

The transcoder works offline in `stage_prepare`/`stage_nsp` (`--lz4-xnb` CLI flag,
"Transcode XNB LZX → LZ4" GUI checkbox, default **off**): every compressed XNB in the
staged Content is decoded and re-emitted as an LZ4-compressed XNB (same payload bytes,
`XNB` header flag switched to LZ4). Host verification showed the transcoded payload is
byte-identical to the original for all 3,541 compressed XNBs.

## Runtime decoder fix

The first on-device LZ4 build failed when loading the first asset (`Data\BigCraftables`)
with a `ContentLoadException` and a black screen. The transcoder output was verified
byte-exact on the host with both MonoGame's `Lz4DecoderStream` and our decoder, but
MonoGame's `Lz4DecoderStream` (a `goto`-based state machine) misbehaved under Mono LLVM
AOT on the Switch. Fix (`native/monogame-compat`, merged):

- a new bounded single-pass `Lz4BlockDecoder` replaces `Lz4DecoderStream` in
  `ContentManager.GetContentReaderFromXnb` and `XnbPrefetch`; it validates block size,
  output size and input bounds and throws a descriptive `ContentLoadException` (sizes +
  first bytes) on malformed data instead of returning a zeroed stream;
- the compat `MonoGame.Framework.dll` (785,920 bytes) carries the decoder; no other
  runtime dependency is added.

## Hardware measurements (Switch V2, same mod: NPC Map Locations 3.5.2, same save)

Both logs: `save-timing` load timings and `xnb-prefetch` totals from the launcher log.
Control: `1.00` (`launcher-20261223-023229.log`, MonoGame compat without LZ4 content).
Test: `1.00-lz4` (`launcher-20261223-124247.log`).

| Metric | Control (`1.00`, LZX) | LZ4 (`1.00-lz4`) | Difference |
|---|---|---|---|
| NSP size | 705,364,184 B (`d43bd917…`) | 855,385,304 B (`9e1ccb4b…`) | **+21.3%** |
| Content size (3,561 files) | 607,470,439 B | 757,173,477 B | +24.6% |
| xnb-prefetch compressed bytes read | 2,245,277 B | 9,686,158 B | 4.3× larger compressed input |
| xnb-prefetch decode time (223 XNBs, 39,754,197 B output) | 1,126 ms | **927 ms** | **−17.7%** |
| xnb-prefetch batch time | 1,152 ms | 953 ms | −17.3% |
| First load (`load.begin`→`load.done`) | 12,708 ms | **11,708 ms** | **−1,000 ms (−7.9%)** |
| Reload (return to title → load) | 9,508 ms | 9,436 ms | −72 ms (−0.8%, within noise) |
| FPS (fps-profile in-world) | avg ≈16.67 ms (60 fps) | avg ≈16.65–16.68 ms (60 fps) | unchanged |
| Errors / mods / save | clean | clean | — |

User hardware check: everything starts, loads, saves and plays normally, stable FPS, no
errors; load/save speed within noise (the measured first-load gain is the 1 s difference
above; reload is unchanged).

## Trade-off summary

- First load: about **8% faster** (≈1 s of the ~12.7 s first load), XNB decode itself
  about **18% faster**.
- Reload and gameplay: within noise.
- Cost: package about **21% larger** (content about 25% larger), because LZ4 compresses
  worse than LZX. The option stays opt-in (`--lz4-xnb`, default off) for that reason.
- The `xnb-prefetch` line in the launcher log shows `bytesIn` growing from ~2.2 MB to
  ~9.7 MB while `decodeMs`/`batchMs` drop; `bytesOut` is identical (39.75 MB).
