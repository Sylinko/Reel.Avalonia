# Which FFmpeg path should Reel use?

The Windows experiment compares the [shipping MP4 output](../../ffmpeg/FFmpeg.cs) with [Sdcb](SdcbEncoder.cs) and [AutoGen](AutoGenEncoder.cs). It does not change the shipping packages. The native probes handle only this fixed-size, even, opaque fixture.

**Decision:** keep the CLI as the portable default. The optional [Native package](../../ffmpeg-native/README.md) uses AutoGen with a host-supplied runtime. The choice of RGB-to-YUV conversion mattered more than the choice of binding. Neither x264 binding consistently met a 16.67 ms write budget at 4K.

**[Hardware follow-up: NVENC](Nvenc.md).** On the RTX 3080, both native bindings reached about 94 fps at 4K with explicit BT.709 conversion. The direct RGBA path saved more CPU time but changed the output matrix.

## Can AutoGen use the Sdcb runtime?

Yes, for the tested paths. A separate .NET 11 process with **only** [FFmpeg.AutoGen 7.1.1](https://www.nuget.org/packages/FFmpeg.AutoGen/7.1.1) and [Sdcb.FFmpeg.runtime.windows-x64 7.1.0](https://www.nuget.org/packages/Sdcb.FFmpeg.runtime.windows-x64/7.1.0) encoded the full clip. No managed `Sdcb.FFmpeg.dll` was present. AutoGen used the NuGet output folder `runtimes/win-x64/native` for `ffmpeg.RootPath`. Both native paths reported `n7.1-58-g10aaf84f85-20241215`; the loaded modules included `avcodec-61.dll` and `swscale-8.dll`. This verifies the APIs exercised below, not arbitrary FFmpeg major versions. The shared payload was 53.6 MiB compressed, 139.6 MiB for eight DLLs. There is no CLI executable in that package.

The full comparison adds [Sdcb.FFmpeg 7.0.0](https://www.nuget.org/packages/Sdcb.FFmpeg/7.0.0). The matched CLI was the [Gyan 7.1 shared launcher](https://github.com/GyanD/codexffmpeg/releases/tag/7.1) with **only Sdcb DLLs** next to it. We checked the loaded paths and the runtime codec version (61.19.101 vs 61.19.100 at launcher build). The separate PATH control was the local Gyan 8.1 static build. The distinction matters: subtracting the PATH time from the native time would not isolate the pipe.

## Measurements

Ryzen 9 5950X (16 cores / 32 logical), Windows x64, .NET SDK 11.0.101, Release. The 1200 × 720 [Everywhere chat shot](../../samples/Everywhere/README.md) was decoded once per batch, scaled and pillarboxed before timing. Each encoder received the same 204 opaque RGBA8 frames at 60 fps (3.4 s). This is an encoder workload, not a 4K Avalonia render. H.264 libx264, default preset and encoder threads, CRF 16, limited-range BT.709 YUV420P, MP4 with faststart. Both native implementations scan alpha like the shipping CLI's opaque path, then pin the input only for the synchronous conversion.

Each batch rotates the four cases over four rounds after a 20-frame warm-up per backend. Medians are computed separately per metric. Wall time includes opening a new output, any CLI process startup, writes, flush, trailer and disposal. [Job accounting](ProcessMeter.cs) includes user and kernel time across the benchmark and its CLI child. The CPU column is aggregate core-seconds, not elapsed seconds. Managed allocation counts exclude native memory. P95 excludes the first write (includes startup) and final flush. A write above 16.67 ms measures backpressure, not a dropped frame.

### Eight-thread native conversion

| Size | Backend | Throughput (fps) | Wall (ms) | CPU (s) | Write P95 (ms) | Managed bytes/take |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 1080p | PATH CLI 8.1 | 159.38 | 1284 | 11.09 | 9.00 | 134912 |
| 1080p | Shared CLI 7.1 | 179.86 | 1141 | 10.63 | 8.17 | 135488 |
| 1080p | Sdcb | 194.81 | 1048 | 6.33 | 7.13 | 5488 |
| 1080p | AutoGen | 196.05 | 1041 | 6.98 | 6.77 | 8432 |
| 2160p | PATH CLI 8.1 | 47.92 | 4257 | 40.26 | 29.47 | 135596 |
| 2160p | Shared CLI 7.1 | 50.75 | 4027 | 38.61 | 28.16 | 134920 |
| 2160p | Sdcb | 60.33 | 3396 | 25.32 | 19.65 | 5488 |
| 2160p | AutoGen | 54.71 | 3729 | 25.64 | 23.92 | 8096 |

The two bindings were within 1% at 1080p. At 2160p the four Sdcb runs ranged from 54.0 to 65.7 fps and AutoGen from 53.9 to 62.7 fps. The ranges overlap; choose a binding for deployment and maintainability rather than treating the difference as a stable ranking. The CLI controls ran with their own normal filter scheduling throughout.

### Why the first result reversed

With plain `sws_scale` and the same x264 settings, the native probes initially **lost** to the CLI:

| Size | PATH CLI 8.1 | Shared CLI 7.1 | Sdcb | AutoGen |
| --- | ---: | ---: | ---: | ---: |
| 1080p, fps | 152.47 | 160.52 | 124.11 | 119.52 |
| 2160p, fps | 32.18 | 34.46 | 26.92 | 25.90 |

FFmpeg's [scale filter](https://github.com/FFmpeg/FFmpeg/blob/n7.1/libavfilter/vf_scale.c) uses [the frame API with slice workers](https://github.com/FFmpeg/FFmpeg/blob/n7.1/libswscale/swscale.c). The second batch used `sws_scale_frame` and eight scaler threads. Since even the CLI controls varied between batches, we isolated the thread count in the AutoGen-only process: same frame API, same 1080p input, alternating 1 and 8 threads over four pairs. Median throughput was **132.8 vs 220.4 fps**. All four pairs favored eight threads; decoded pixels matched. This comparison changes the scaler thread count, not x264 threads.

All 64 measured files passed stream, packet count and per-frame PTS checks. Each batch's first full run was decoded in full for each backend; even the PATH control had identical Y, U and V samples to AutoGen (infinite PSNR). Base vs threaded AutoGen was also identical. This compares outputs to one another, not a lossy encode to the original RGBA.

## Reproduce

Keep this project separate from normal tests. Use PowerShell 7, .NET 11, Windows x64 and `ffmpeg` (with libx264) and `ffprobe` on PATH. Run from the repository root. Set `$source` to the 2× chat MP4, and `$launcher` to the extracted **ffmpeg.exe only** from the Gyan 7.1 full_build-shared ZIP. Use an empty output directory. The 2160p batch holds about 6.3 GiB of raw frames plus encoder memory.

```powershell
$ErrorActionPreference = 'Stop'
dotnet build experiments/Encoding -c Release
if ($LASTEXITCODE) { throw 'Build failed' }
$bin = 'experiments/Encoding/bin/Release/net11.0'
$root = New-Item -ItemType Directory "artifacts/encoding/run-$(Get-Date -Format yyyyMMdd-HHmmss)"
$cli = New-Item -ItemType Directory (Join-Path $root 'cli')
Copy-Item -LiteralPath $launcher -Destination (Join-Path $cli 'ffmpeg.exe')
Copy-Item "$bin/runtimes/win-x64/native/*.dll" -Destination $cli
$shared = Join-Path $cli 'ffmpeg.exe'
& $shared -version
if ($LASTEXITCODE) { throw 'Shared CLI failed' }

foreach ($threads in 0, 8) {
    foreach ($width in 1920, 3840) {
        $out = Join-Path $root "$width-$threads"
        dotnet "$bin/Reel.Avalonia.Experiments.Encoding.dll" $source $shared $out $width 204 4 $threads
        if ($LASTEXITCODE) { throw 'Encode failed' }
        & ./experiments/Encoding/Check.ps1 -Directory $out
    }
}
```

In this CPU-only invocation the last argument selects the native scaler: 0 = legacy rows, 1–32 = frame API with that thread count. Each directory contains `results.json` with per-write timings and one MP4 per run. Round 0 is warm-up only. [Check.ps1](Check.ps1) reads the results, validates the timestamps, then compares pixels. The output files are experiments; the probes do not implement the production cancellation or atomic publication contract.
