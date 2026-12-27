# Reel.Avalonia.FFmpeg.Native

Record a video and read back its review frames **without an FFmpeg executable**. Use `NativeFFmpeg` for either operation, or both. The existing `FFmpeg` API still launches the CLI. Both accept the same immutable encoder and decoder profiles in `Reel.Avalonia`.

## Set up the host

Reference `Reel.Avalonia.FFmpeg.Native` (or [its project](https://github.com/Sylinko/Reel.Avalonia/blob/main/ffmpeg-native/Reel.Avalonia.FFmpeg.Native.csproj)) alongside your recorder. It brings in Reel's FFmpeg API and FFmpeg.AutoGen 7.1.1, not a set of native binaries. For the Windows x64 setup used here, add this to the **executable or test host**:

```sh
dotnet add package Sdcb.FFmpeg.runtime.windows-x64 --version 7.1.0
```

The [runtime package](https://www.nuget.org/packages/Sdcb.FFmpeg.runtime.windows-x64/7.1.0) declares GPL-3.0-only. It supplies the DLLs, not the managed Sdcb binding. Reel recognizes the NuGet `runtimes/win-x64/native` layout and the flat application directory. If your host already manages AutoGen, configure its FFmpeg 7.1 library directory before first use. Library loading is process-wide; codec settings are per call. Restart the host after correcting a failed library lookup.

## Record on the GPU, review on the CPU

With an attached recorder and a shown window:

```csharp
using Reel.Avalonia;

var path = "artifacts/chat.mp4";
var encoder = FFmpegEncoder.Nvenc(cq: 24).WithOption("preset", "p5");
var take = await recorder.RecordAsync(
    NativeFFmpeg.Mp4(path, encoder, scaleThreads: 8),
    fps: 60,
    play: shot => shot.CutAfterFrames(120));

var decoder = new FFmpegDecoder("h264").WithOption("threads", "2");
var sheet = await NativeFFmpeg.SaveContactSheetAsync(take, path, decoder);
```

Omit the decoder for selection from the stream. Only rendering a contact sheet requires an initialized Avalonia renderer. It reads the selected display indices from the completed local video, including delayed frames, and removes right/bottom padding. The result is a sibling `.review.png`. A codec that cannot return CPU-readable, correctly sized frames is unsuitable for this operation.

## Choose the tradeoff for each take

| Call | Use it for |
| --- | --- |
| `NativeFFmpeg.Mp4(path)` | CPU encoding with libx264 CRF 16. Use `FFmpegEncoder.X264(crf: 18)` to change quality. |
| `NativeFFmpeg.Mp4(path, FFmpegEncoder.Nvenc())` | NVIDIA H.264 with explicit limited BT.709 YUV420P conversion. Requires NVENC support in the build, driver and GPU. |
| `NativeFFmpeg.Mp4(path, FFmpegEncoder.Nvenc(directRgba: true))` | Skip CPU color conversion. The tested runtime uses a BT.601 matrix (`bt470bg`) and more GPU memory. This is a host memory upload, not texture sharing. |

NVENC starts at P4, HQ, VBR, zero target bitrate and CQ 24. CRF and CQ are different scales. `scaleThreads` controls the CPU converter (1–32), not encoder threads. Change codec settings with `.WithOption("threads", "4")`, for example. Each call returns a new profile; the original is reusable.

For another MP4-compatible encoder that accepts YUV420P, specify its FFmpeg name and codec AVOptions, e.g. `new FFmpegEncoder("libx265").WithOption("crf", "20")`. Decoder options are separate. Use options from trusted code, not command lines. Reel owns the file, frame layout, timing and review selection. Unavailable codecs and unconsumed native options fail instead of silently falling back. Codec availability and accepted parameters depend on your build.

Use a fresh path. In the MP4 preset, transparent pixels and odd-size padding use the opaque `background:` matte (black by default). Reel copies borrowed pixels into aligned FFmpeg-owned memory before releasing the writer slot. Cancellation is cooperative between native operations. A cancelled or failed encode leaves no published MP4; the recorder disposes the encoder and removes the temporary file. The video is published before the sibling timeline is written.

## Keep alpha for compositing

```csharp
var output = NativeFFmpeg.Video("artifacts/overlay.mov", video =>
{
    video.Encoder = new FFmpegEncoder("prores_ks")
        .WithOption("profile", "4")
        .WithOption("alpha_bits", "16");
    video.PixelFormat = "yuva444p10le";
    video.Alpha = VideoAlpha.Preserve;
    video.MuxerOptions["movflags"] = "+faststart";
});
```

Pass this output to `RecordAsync`. ProRes 4444 takes 10-bit YUVA input here; Reel's original RGBA8 pixels do not gain precision. Transparent padding stays transparent. Do not specify a matte with `Preserve`. Both the codec and its profile must support alpha. For 4:4:4 H.264, Matroska or a CLI filter, see [the video options](https://github.com/Sylinko/Reel.Avalonia/blob/main/ffmpeg/README.md#keep-fine-colored-ui-detail). Codec parameters, swscale conversion and muxer options are separate. Configure a single local file, not a segmented or live output.

## Configure AutoGen directly

Only callers using raw hooks need a compile-time reference to `FFmpeg.AutoGen` 7.1.1 and unsafe blocks. If also using the CLI, alias it as `using ReelCli = Reel.Avalonia.FFmpeg;`. For example:

```csharp
IFrameOutput output;
unsafe
{
    output = NativeFFmpeg.Video("artifacts/custom.mp4", video =>
    {
        video.ConfigureCodec = (context, codec) => context->thread_count = 2;
        video.ConfigureMuxer = format => format->max_interleave_delta = 500_000;
    });
}
var take = await recorder.RecordAsync(output, 60, shot => shot.CutAfterFrames(120));
```

`ConfigureCodec` runs before opening the codec; the explicit AVOptions are applied on open. `ConfigureMuxer` runs after adding the stream but before opening the file. The decoder equivalent is `new NativeDecoder("h264") { ConfigureCodec = ... }`. Hooks run synchronously on the worker. Pointers are borrowed only for the callback. Never free or retain them, replace IO or streams, or change frame layout, timing or ownership. A custom writer can instead derive from [VideoFileOutput](https://github.com/Sylinko/Reel.Avalonia/blob/main/ffmpeg/README.md#supply-your-own-writer).

## Reopen an existing take

```csharp
var plan = await ReviewPlan.LoadAsync("artifacts/chat.reel.json");
await NativeFFmpeg.ReadFramesAsync("artifacts/chat.mp4", [0, 18, 42],
    image => Console.WriteLine($"{image.Index}: {image.Size}"), plan);
```

This runs without an Avalonia renderer. Use distinct ascending indices within the clip. Read the borrowed RGBA8 bytes inside the callback or copy them. With a renderer, use `NativeFFmpeg.SaveContactSheetAsync(plan, path, outputPath: "recheck.png")` to render another sheet without recreating the original application.
