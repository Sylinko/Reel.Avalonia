# Hardware H.264: what does NVENC buy Reel?

**For a BT.709 deliverable, convert to YUV420P explicitly, then use NVENC.** At 2160p, AutoGen went from 61.78 to 93.51 fps and used 72% less CPU time than its x264 control. Sdcb reached 93.65 fps. The two bindings have overlapping run ranges (87.8–95.8 and 87.2–94.3 fps respectively). Neither needs a different runtime.

Sending RGBA straight to NVENC saved a further 79% of AutoGen's CPU time for only 1.6% more throughput. The trade was about 288 MiB more sampled GPU memory and a different [color matrix](#why-rgba-is-not-interchangeable-with-yuv). The [Native output](../../ffmpeg-native/README.md) now exposes both paths as opt-ins. It copies borrowed frames into codec-owned storage, unlike this immutable fixture. These numbers describe the probes, not recorder throughput.

## Encoder workload

We used the [same Everywhere fixture and shared FFmpeg 7.1 runtime](README.md#measurements) on Windows x64, Ryzen 9 5950X, RTX 3080 10 GB, driver 621.47. The CLI, Sdcb and AutoGen all used the Sdcb runtime DLLs. The PATH CLI only prepared input and checked output. For each resolution, all cases shared 204 opaque RGBA frames at 60 fps, scaled and padded from a 1200 × 720 recording **before** timing. This tests encoder load, not native 4K detail, Avalonia rendering, GPU readback or live capture.

- **x264:** CRF 16. The shared CLI uses the shipping MP4 output. Both CPU controls ran in the same batch as NVENC.
- **NVENC YUV:** eight CPU scaler threads convert RGBA to limited BT.709 YUV420P, then `h264_nvenc` encodes. The native x264 control uses the same conversion.
- **NVENC RGBA:** no software conversion before encoding. The CLI uses `-pix_fmt +rgba` to prohibit automatic conversion. Both native probes pass RGBA in system memory, **not** a GPU texture. Input stays immutable. An FFmpeg buffer owns each pin until the last reference is released; a recorder that reuses pooled pixels would also need a lease or copy.
- Both [NVENC profiles](NvencPipe.cs) use `-preset p4 -tune hq -rc vbr -b:v 0 -cq 24`. A 1080p size sweep bracketed the x264 result (385,859 bytes) between CQ 22 (457,684) and CQ 26 (330,574). CQ 24 approximates its size on this clip; CRF and CQ are not interchangeable.

## Time and memory

After 20 warm-up frames per case, [the runner](Program.cs) rotated eight cases through four rounds per resolution. Rates include opening the encoder, the opacity scan, writes, flush, trailer and disposal. CPU is aggregate core-seconds per clip [including child processes](ProcessMeter.cs). FPS, CPU, write P95 and GPU columns are medians of four measurements each. **Slow** is a total across four runs: writes above 16.67 ms out of 812, excluding the first write and flush. A slow write means backpressure, not a lost frame.

| Size | Path | Profile | fps | CPU (s) | Write P95 (ms) | Slow / 812 | GPU Δ (MiB) |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: |
| 1080p | CLI | x264 | 214.10 | 9.30 | 6.07 | 0 | 0 |
| 1080p | AutoGen | x264 | 267.19 | 5.71 | 4.04 | 4 | 7 |
| 1080p | CLI | NVENC YUV | 273.31 | 2.60 | 3.11 | 4 | 298 |
| 1080p | Sdcb | NVENC YUV | 299.90 | 1.61 | 2.58 | 0 | 298 |
| 1080p | AutoGen | NVENC YUV | 313.66 | 1.37 | 2.38 | 0 | 298 |
| 1080p | CLI | NVENC RGBA | 251.42 | 1.72 | 3.72 | 4 | 362 |
| 1080p | Sdcb | NVENC RGBA | 312.44 | 0.45 | 2.39 | 0 | 362 |
| 1080p | AutoGen | NVENC RGBA | 312.31 | 0.48 | 2.39 | 0 | 365.5 |
| 2160p | CLI | x264 | 50.92 | 35.97 | 24.98 | 396 | 0 |
| 2160p | AutoGen | x264 | 61.78 | 23.81 | 18.08 | 95 | 0 |
| 2160p | CLI | NVENC YUV | 84.47 | 9.32 | 14.13 | 34 | 714 |
| 2160p | Sdcb | NVENC YUV | 93.65 | 6.13 | 10.51 | 0 | 714 |
| 2160p | AutoGen | NVENC YUV | 93.51 | 6.72 | 11.14 | 0 | 714 |
| 2160p | CLI | NVENC RGBA | 79.73 | 5.45 | 16.73 | 57 | 1011 |
| 2160p | Sdcb | NVENC RGBA | 94.55 | 1.45 | 9.13 | 0 | 1006.5 |
| 2160p | AutoGen | NVENC RGBA | 95.00 | 1.40 | 9.14 | 0 | 1002 |

[GPU Δ](GpuMeter.cs) is the maximum observed increase over the pre-take baseline on NVML device 0, sampled after the first write, every eight frames thereafter and at the last write. Other applications can move this number even during x264 runs. It is neither per-process allocation nor a guaranteed peak.

At 2160p the native YUV paths stayed within the write budget on all four runs; the CLI YUV path reached a median of 84.47 fps but had 34 slow writes. All paths ran unpaced with predecoded frames. For live recording the next measurement is capture-to-queue timing and queue pressure with the UI rendering concurrently.

## Quality at the measured file sizes

[CheckNvenc.ps1](CheckNvenc.ps1) checked H.264, dimensions, limited-range YUV420P, color matrix, packet count and every presentation timestamp on the 60 Hz grid in **all 64** measured files. It decoded every frame of each backend's first measured take at each size. The common reference is the same scaled RGBA input converted to limited BT.709 YUV420P. Direct RGBA outputs were matrix-converted from BT.470BG to BT.709 before comparing samples. Metrics include that conversion, not just compression loss.

| Size | Path | MP4 bytes | PSNR (dB) | SSIM |
| --- | --- | ---: | ---: | ---: |
| 1080p | x264 | 385,859 | 54.42 | 0.999285 |
| 1080p | NVENC YUV | 381,288 | 54.52 | 0.998912 |
| 1080p | NVENC RGBA | 383,981 | 53.94 | 0.998891 |
| 2160p | x264 | 1,027,837 | 56.76 | 0.999490 |
| 2160p | NVENC YUV | 908,702 | 56.67 | 0.999234 |
| 2160p | NVENC RGBA | 913,317 | 55.57 | 0.999191 |

For a given row the measured backends agreed at the precision shown. The 1080p text at 3 s remained legible across all three paths. This mostly static chat clip is not a proxy for fast motion or native-resolution chroma detail.

## Why RGBA is not interchangeable with YUV

A separate CLI test requested `-colorspace bt709 -color_range tv` on **both** paths (CQ 18). It repeated a 4 × 3 chart of solid 128 px squares for six frames, decoded to raw YUV420P and sampled the center of each square. The direct RGB path was tagged `bt470bg`, consistent with [FFmpeg 7.1's NVENC VUI handling](https://github.com/FFmpeg/FFmpeg/blob/n7.1/libavcodec/nvenc.c#L1123-L1129). All 72 center samples matched the rounded limited BT.601 matrix exactly; the largest discrepancy against BT.709 was 28 code values. With explicit YUV conversion the largest error against BT.709 was one.

For example, pure green became **145/54/34** (Y/Cb/Cr) on the direct path vs **173/42/26** with explicit BT.709 conversion. Both can display correctly with their actual matrix. Merely changing the tag changes the interpretation of the pixels. The timed RGBA profiles specify `bt470bg` to match the measured behavior.

## Reproduce

Follow the [shared launcher setup](README.md#reproduce) through the version check. Use an NVENC-capable NVIDIA GPU as device 0 with NVML available. Run from the repository root:

```powershell
foreach ($width in 1920, 3840) {
    $out = Join-Path $root "nvenc-$width"
    dotnet "$bin/Reel.Avalonia.Experiments.Encoding.dll" $source $shared $out $width 204 4 8 24
    if ($LASTEXITCODE) { throw 'NVENC batch failed' }
    & ./experiments/Encoding/CheckNvenc.ps1 -Directory $out -Source $source
}
```

The optional final CQ (1–51) selects the eight-case NVENC experiment; omit it for the original CPU comparison. Use a fresh output directory. Each batch writes MP4s, `results.json` with per-write timings and `quality.json` with first-round metrics. Round zero files are warm-ups.
